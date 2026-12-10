using System.Text.Json;
using System.Text.Json.Nodes;
using Aurora.Contracts;
using Aurora.Infrastructure.Data;
using Aurora.Infrastructure.Tenancy;
using Aurora.Integrations.Nova;
using Aurora.Modules.Routing;
using Aurora.Modules.Routing.Optimization;
using Dapper;
using Microsoft.Extensions.Options;
using Npgsql;

static class DatabaseChecks
{
    public static async Task Run(Action<bool,string> check,Func<DockHoursSchedule?,string,int,JsonObject> input,Func<DockHoursSchedule> week)
    {
        var connection=Environment.GetEnvironmentVariable("DOCK_HOURS_TEST_CONNECTION");
        if(connection is null){Console.WriteLine("Database checks skipped: set DOCK_HOURS_TEST_CONNECTION to a migrated disposable local database.");return;}
        var builder=new NpgsqlConnectionStringBuilder(connection);
        if(builder.Host is not ("127.0.0.1" or "localhost") || builder.Database?.StartsWith("aurora_hold_check_")!=true && builder.Database?.StartsWith("aurora_dock_check_")!=true)throw new Exception("Use a disposable local dock-check database.");
        var tenant=Guid.NewGuid();var other=Guid.NewGuid();var user=Guid.NewGuid();var outsider=Guid.NewGuid();
        await using(var setup=new NpgsqlConnection(connection))
        {
            await setup.OpenAsync();
            await setup.ExecuteAsync("INSERT INTO tenant(id,name,slug) VALUES(@tenant,'Dock hours checks',@slug),(@other,'Other dock tenant',@otherSlug)",new{tenant,other,slug=tenant.ToString(),otherSlug=other.ToString()});
            foreach(var id in new[]{user,outsider})await setup.ExecuteAsync("""
                INSERT INTO "AspNetUsers"("Id","UserName","NormalizedUserName","EmailConfirmed","PhoneNumberConfirmed","TwoFactorEnabled","LockoutEnabled","AccessFailedCount")
                VALUES(@id,@name,@name,false,false,false,false,0)
                """,new{id,name=id.ToString()});
            await setup.ExecuteAsync("INSERT INTO user_tenant(tenant_id,user_id) VALUES(@tenant,@user),(@other,@user)",new{tenant,other,user});
        }
        builder.Options="-c role=aurora_app";
        await using var pool=NpgsqlDataSource.Create(builder.ConnectionString);
        var who=new Context(tenant,user);var factory=new NpgsqlConnectionFactory(pool,who);var store=new DockHoursStore(factory,who);
        var terminals=new TerminalStore(factory,who);var equipment=new EquipmentStore(factory,who);var drivers=new DriverStore(factory,who);
        var source=new LocalPlanningDataSource(factory,who,terminals,equipment,drivers);
        var request=input(null,"2026-12-07",1800);var address=DockHoursPlanning.Address(RoutingInput.ReportOrder(request,"D1")!);
        var settings=await store.Save(source,"c1",new(){Locations=[new(){Address=address,Schedule=week()}]},default);
        check(settings.Revision==1 && (await store.Read("local","C1",default)).Locations.Single().Schedule.Week[1].Windows.Count==2,"saved schedules round-trip through tenant-scoped PostgreSQL");
        try{await store.Save(source,"C1",new(){Locations=settings.Locations},default);throw new Exception("Stale dock revision accepted.");}catch(FormatException){check(true,"concurrent dock changes require a reload instead of overwriting");}
        var attached=await store.Apply(request.ToJsonString(),request.ToJsonString(),source,default);
        check(RoutingInput.ReportOrder(RoutingInput.Parse(attached),"D1")?[DockHoursPlanning.SnapshotKey] is not null,"current location schedule attaches to the delivery");
        var legacy=(JsonObject)request.DeepClone();legacy["reporting"]!["orders"]!["D1"]!.AsObject().Remove("address2");
        try{await store.Apply(legacy.ToJsonString(),legacy.ToJsonString(),source,default);throw new Exception("Incomplete address accepted.");}catch(FormatException){check(true,"older snapshots require refreshed address identity before matching dock hours");}
        var tampered=RoutingInput.Parse(attached);tampered["reporting"]!["orders"]!["D1"]!["customerCode"]="OTHER";tampered["reporting"]!["orders"]!["D1"]!.AsObject().Remove(DockHoursPlanning.SnapshotKey);
        var protectedRequest=await store.Apply(tampered.ToJsonString(),attached,source,default);
        check(RoutingInput.ReportOrder(RoutingInput.Parse(protectedRequest),"D1")?[DockHoursPlanning.SnapshotKey] is not null,"client metadata cannot remove the saved draft's dock restriction");
        var otherAddress=(JsonObject)request.DeepClone();otherAddress["reporting"]!["orders"]!["D1"]!["address2"]="Suite 2";
        check(RoutingInput.ReportOrder(RoutingInput.Parse(await store.Apply(otherAddress.ToJsonString(),otherAddress.ToJsonString(),source,default)),"D1")?[DockHoursPlanning.SnapshotKey] is null,"another address under the same customer remains independent");
        var transfer=(JsonObject)request.DeepClone();transfer["reporting"]!["orders"]!["D1"]!["deliverToNode"]="TERMINAL";
        check(RoutingInput.ReportOrder(RoutingInput.Parse(await store.Apply(transfer.ToJsonString(),transfer.ToJsonString(),source,default)),"D1")?[DockHoursPlanning.SnapshotKey] is null,"terminal-transfer legs do not inherit the consignee's receiving hours");
        var pickup=(JsonObject)request.DeepClone();var first=pickup["orders"]!["deliveries"]![0]!.AsObject();first["pickup"]=first["delivery"]!.DeepClone();first.Remove("delivery");
        check(RoutingInput.ReportOrder(RoutingInput.Parse(await store.Apply(pickup.ToJsonString(),pickup.ToJsonString(),source,default)),"D1")?[DockHoursPlanning.SnapshotKey] is null,"pickup work does not inherit delivery receiving hours");
        var otherWho=new Context(other,user);var otherStore=new DockHoursStore(new(pool,otherWho),otherWho);
        check((await otherStore.Read("local","C1",default)).Locations.Count==0,"dock schedules cannot leak to another tenant");
        var outsiderWho=new Context(tenant,outsider);var outsiderStore=new DockHoursStore(new(pool,outsiderWho),outsiderWho);
        check((await outsiderStore.Read("local","C1",default)).Locations.Count==0,"row-level security requires tenant membership");
        var native=new FirebirdRoutingSource(factory,who,Options.Create(new FirebirdRoutingOptions{Enabled=true,TenantId=tenant,SourceKey="dock-native"}));
        check((await store.Read(native.DockHoursSourceKey,"C1",default)).Locations.Count==0,"native database schedules are isolated from local customer codes");
        await store.Save(native,"C1",new(){Locations=[new(){Address=address,Schedule=week()}]},default);
        check((await store.Read("nova:another-database","C1",default)).Locations.Count==0,"schedules are isolated between Nova databases");

        var prepared=RoutingInput.Prepare(attached);
        var order=RoutingInput.Parse(prepared)["orders"]!["deliveries"]![0]!;
        var response=new JsonObject{["status"]="SUCCEEDED",["metrics"]=new JsonObject{["numberOfScheduledOrders"]=1},["routes"]=new JsonArray(new JsonObject{
            ["vehicleId"]="T1",["stops"]=new JsonArray(new JsonObject{["locationId"]=order["delivery"]!["locationId"]!.DeepClone(),["arrival"]="2026-12-07T09:00:00-05:00",["departure"]="2026-12-07T09:30:00-05:00",["appointments"]=new JsonArray(new JsonObject{["tasks"]=new JsonArray(new JsonObject{["orderId"]="D1",["type"]="DELIVERY"})})})})};
        var result=OptimizationService.Describe("dock.json",prepared,new("test","SUCCEEDED",new(200,"OK",response.ToJsonString()),TimeSpan.Zero));
        await using(var db=await factory.OpenConnectionAsync())
        {
            await store.ValidateCommit(attached,attached,result.Routes,"local",db,null,default);check(true,"valid unloading inside dock hours passes the manifest guard");
            var outside=result.Routes.Select(r=>r with {Pros=r.Pros.Select(p=>p with {Arrival=DateTimeOffset.Parse("2026-12-07T15:50:00-05:00"),Departure=DateTimeOffset.Parse("2026-12-07T16:20:00-05:00")}).ToArray()}).ToArray();
            try{await store.ValidateCommit(attached,attached,outside,"local",db,null,default);throw new Exception("Late unloading accepted.");}catch(FormatException){check(true,"manifest creation rejects unloading after the dock closes");}
            settings.Locations[0].Schedule.Exceptions.Add(new(){Date=new(2026,12,7)});settings=await store.Save(source,"C1",settings,default);
            try{await store.ValidateCommit(attached,attached,result.Routes,"local",db,null,default);throw new Exception("Changed dock hours accepted.");}catch(FormatException){check(true,"changed dock hours invalidate an already optimized result");}
            var latest=await store.Apply(attached,attached,source,default);
            check(DockHoursPlanning.Issue(RoutingInput.Parse(RoutingInput.Prepare(latest)),"D1") is not null,"re-optimization loads newly saved closures");
            settings.Locations.Clear();await store.Save(source,"C1",settings,default);
            var removed=await store.Apply(prepared,attached,source,default);
            var clean=RoutingInput.Parse(RoutingInput.Prepare(removed));
            check(RoutingInput.ReportOrder(clean,"D1")?[DockHoursPlanning.SnapshotKey] is null && RoutingInput.Text(RoutingInput.Orders(clean).First()["delivery"]?["locationId"])=="L1","removing a schedule restores the original location without stale slot restrictions");
        }
        settings.Locations=[new(){Address=address,Schedule=week()}];await store.Save(source,"C1",settings,default);
        var node=new TerminalDto{Code="DOCK",Name="Dock checks",Latitude=40,Longitude=-80};await terminals.Save(node,true,default);
        await equipment.Save(new EquipmentTypeDto{Code="DOCK",Description="Dock truck",Weight=10000,Cubes=1000,PerHour=25,PerKilometer=1},default);
        await equipment.Save(new EquipmentUnitDto{Id="DOCK-TRUCK",TypeCode="DOCK",Terminal="DOCK",Available=true,UseForRouting=true,UtcOffset="-05:00"},default);
        var customers=new CustomerStore(factory,who);var customer=new CustomerDto{Code="C1",Name="Dock customer"};await customers.Save(customer,true,default);
        var orders=new TmsStore(factory,who,source);var workspace=new OrderWorkspace(factory,who,source);
        var freight=new TmsOrder{Id="DOCK-FREIGHT",CustomerId=customer.Id,CustomerCode="C1",Customer="Dock customer",Address=address.Address,Address2=address.Address2,City=address.City,State=address.State,PostalCode=address.PostalCode,Country=address.Country,TerminalId=node.Id,TerminalCode=node.Code,UseConsigneeAddress=true,Latitude=40.1,Longitude=-80.1,Weight=100,Cube=10,Pieces=1,ServiceSeconds=1800};
        await orders.SaveOrder(freight,true,default);
        var day=new DateOnly(2040,6,4);var plan=await workspace.CreateDraft(new(freight.SourceId,[freight.Id],day),"dock-check",default);
        var validated=await workspace.ValidateDraft(plan.Id,"dock-check",plan.RequestJson,default);
        check(RoutingInput.ReportOrder(RoutingInput.Parse(validated),freight.Id)?[DockHoursPlanning.SnapshotKey] is not null,"the real workspace draft/run path loads current customer dock hours");
        var wire=PlanningRequest.Prepare(new(Guid.NewGuid(),"dock.json",validated,null,10,false,plan.Id));
        var delivered=(JsonObject)response.DeepClone();var stop=delivered["routes"]![0]!["stops"]![0]!;
        delivered["routes"]![0]!["vehicleId"]="DOCK-TRUCK";
        stop["locationId"]=RoutingInput.CustomerTask(RoutingInput.Orders(RoutingInput.Parse(wire)).Single())!["locationId"]!.DeepClone();
        stop["arrival"]="2040-06-04T09:00:00-05:00";stop["departure"]="2040-06-04T09:30:00-05:00";stop["appointments"]![0]!["tasks"]![0]!["orderId"]=freight.Id;
        var routed=OptimizationService.Describe("dock.json",wire,new("test","SUCCEEDED",new(200,"OK",delivered.ToJsonString()),TimeSpan.Zero));
        settings.Locations[0].Schedule.Exceptions.Add(new(){Date=day});await store.Save(source,"C1",settings,default);
        try{await workspace.Finish(plan.Id,Guid.NewGuid(),"dock-check",routed,default,acceptedRequest:validated);throw new Exception("Late closure reached a manifest.");}catch(FormatException e)when(e.Message.Contains("Dock hours")){check(true,"the real Finish path blocks a late dock closure");}
        check((await workspace.Manifests(default)).Count==0,"rejected dock changes create no partial manifests");
        await workspace.CancelDraft(plan.Id,"dock-check",default);
        freight=(await orders.OrdersById(freight.SourceId,[freight.Id],default)).Single();freight.Hold=true;await orders.SaveOrder(freight,false,default);
        try{await workspace.CreateDraft(new(freight.SourceId,[freight.Id],day),"dock-check",default);throw new Exception("Held freight accepted.");}catch(FormatException e)when(e.Message.Contains("on hold")){check(true,"Hold remains authoritative when dock hours are configured");}
        Console.WriteLine("Dock-hours database checks passed.");
    }
    sealed class Context(Guid tenant,Guid user):ITenantContext{public Guid? TenantIdOrNull=>tenant;public Guid? UserIdOrNull=>user;}
}
