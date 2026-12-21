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

// Run against a disposable local database with all Aurora migrations applied.
var connection=Environment.GetEnvironmentVariable("ORDER_HOLD_TEST_CONNECTION")??throw new Exception("Set ORDER_HOLD_TEST_CONNECTION to a migrated local aurora_hold_check_* database.");
var builder=new NpgsqlConnectionStringBuilder(connection);
if(builder.Host is not ("127.0.0.1" or "localhost") || builder.Database?.StartsWith("aurora_hold_check_")!=true)
    throw new Exception("A disposable local hold-check database is required.");
int count=0;
void Check(bool ok,string name){if(!ok)throw new Exception(name);count++;Console.WriteLine("PASS "+name);}
async Task RejectHold(Func<Task> action,string name)
{
    try{await action();throw new Exception("Held order accepted: "+name);}
    catch(FormatException ex)when(ex.Message.Contains("on hold",StringComparison.OrdinalIgnoreCase)){Check(true,name);}
}
var tenant=Guid.NewGuid();var other=Guid.NewGuid();
await using(var setup=new NpgsqlConnection(connection))
{
    await setup.OpenAsync();
    await setup.ExecuteAsync("INSERT INTO tenant(id,name,slug) VALUES(@tenant,'Hold checks',@slug),(@other,'Other hold tenant',@otherSlug)",new{tenant,other,slug=tenant.ToString(),otherSlug=other.ToString()});
}
builder.Options="-c role=aurora_app";
await using var dataSource=NpgsqlDataSource.Create(builder.ConnectionString);
var context=new Context(tenant);var factory=new NpgsqlConnectionFactory(dataSource,context);
await using var db=await factory.OpenConnectionAsync();
Check(await db.ExecuteScalarAsync<bool>("SELECT current_user='aurora_app'"),"checks use the tenant-scoped runtime role");
var terminals=new TerminalStore(factory,context);var equipment=new EquipmentStore(factory,context);var drivers=new DriverStore(factory,context);
var source=new LocalPlanningDataSource(factory,context,terminals,equipment,drivers);
var store=new TmsStore(factory,context,source);var workspace=new OrderWorkspace(factory,context,source);
var terminal=new TerminalDto{Code="HLD",Name="Hold checks",Latitude=40,Longitude=-80};
await terminals.Save(terminal,true,default);
await equipment.Save(new EquipmentTypeDto{Code="HLD",Description="Hold truck",Weight=10000,Cubes=1000,PerHour=25,PerKilometer=1},default);
await equipment.Save(new EquipmentUnitDto{Id="HLD-TRUCK",TypeCode="HLD",Terminal="HLD",Available=true,UseForRouting=true,UtcOffset="-04:00"},default);
var order=new TmsOrder{Id="HOLD-1",Customer="Hold consignee",TerminalId=terminal.Id,UseConsigneeAddress=true,Latitude=40.1,Longitude=-80.1,Weight=100,Cube=10,Pieces=1,Hold=true};
await store.SaveOrder(order,true,default);
async Task<TmsOrder> Read()=>(await store.OrdersById(order.SourceId,[order.Id],default)).Single();
order=await Read();
Check(order.Hold && order.Status==WorkspaceOrderStatus.Ready,"saving and reopening preserves Hold without changing execution status");
Check(!await db.ExecuteScalarAsync<bool>("SELECT details ? 'Hold' FROM aurora_order WHERE tenant_id=@tenant AND source_id=@source AND id=@id",new{tenant,source=order.SourceId,id=order.Id}),"Hold is kept out of synchronized business details");
await db.ExecuteAsync("UPDATE aurora_order SET details=details || '{\"Notes\":\"Sync refresh\"}'::jsonb WHERE tenant_id=@tenant AND source_id=@source AND id=@id",new{tenant,source=order.SourceId,id=order.Id});
Check((await Read()).Hold,"a business-detail refresh preserves Hold");
var day=new DateOnly(2040,6,1);
await RejectHold(()=>source.Snapshot(order.SourceId,[order.Id],default),"held orders cannot enter a local optimization snapshot");
await RejectHold(()=>workspace.CreateDraft(new(order.SourceId,[order.Id],day),"hold-check",default),"held orders cannot start a plan");
var manual=new TmsManifest{Number="Hold assignment check"};await store.SaveManifest(manual,true,default);
await RejectHold(()=>store.ChangeOrders(manual.Id,new([new(order.SourceId,order.Id)],manual.Revision),false,false,default),"held orders cannot be assigned to a manual manifest");
order=await Read();order.Hold=false;await store.SaveOrder(order,false,default);
Check(!(await Read()).Hold,"clearing Hold persists");
var plan=await workspace.CreateDraft(new(order.SourceId,[order.Id],day),"hold-check",default);
var request=await workspace.ValidateDraft(plan.Id,"hold-check",plan.RequestJson,default);
Check(OrderWorkspace.OrderIds(request).Contains(order.Id),"released orders can be optimized");
order=await Read();order.Hold=true;await store.SaveOrder(order,false,default);
await RejectHold(()=>workspace.ValidateDraft(plan.Id,"hold-check",request,default),"Hold set after opening a plan blocks another optimization run");
var raw=new JsonObject{["status"]="SUCCEEDED",["metrics"]=new JsonObject{["numberOfScheduledOrders"]=1,["numberOfUnscheduledOrders"]=0},["routes"]=new JsonArray(new JsonObject{
    ["vehicleId"]="HLD-TRUCK",["stops"]=new JsonArray(new JsonObject{["locationId"]=order.Id,["appointments"]=new JsonArray(new JsonObject{["tasks"]=new JsonArray(new JsonObject{["orderId"]=order.Id,["type"]="DELIVERY"})})})})};
var result=OptimizationService.Describe("hold.json",request,new PtvRun("fixture","SUCCEEDED",new PtvResponse(200,"OK",raw.ToJsonString()),TimeSpan.FromSeconds(1)));
await RejectHold(()=>workspace.Finish(plan.Id,Guid.NewGuid(),"hold-check",result,default,acceptedRequest:request),"Hold set after optimization blocks route creation");
Check((await workspace.Manifests(default)).Count==0,"rejected routing creates no partial optimized manifest");
await workspace.CancelDraft(plan.Id,"hold-check",default);
order=await Read();order.Hold=false;await store.SaveOrder(order,false,default);
var released=await workspace.CreateDraft(new(order.SourceId,[order.Id],day),"hold-check",default);
Check(OrderWorkspace.OrderIds(released.RequestJson).Contains(order.Id),"clearing a late Hold permits a fresh plan");
await workspace.CancelDraft(released.Id,"hold-check",default);

// A hold on previously manifested freight must not prevent planning other orders.
manual=(await store.Manifests(default)).Single(m=>m.Id==manual.Id);
manual.ManifestDate=day;manual.Vehicle="HLD-TRUCK";manual.Details.OriginTerminal=terminal.Code;
await store.SaveManifest(manual,false,default);
manual=(await store.Manifests(default)).Single(m=>m.Id==manual.Id);
await store.ChangeOrders(manual.Id,new([new(order.SourceId,order.Id)],manual.Revision),false,false,default);
var unrelated=new TmsOrder{Id="UNRELATED",Customer="Other consignee",TerminalId=terminal.Id,UseConsigneeAddress=true,Latitude=40.2,Longitude=-80.2,Weight=100,Cube=10,Pieces=1};
await store.SaveOrder(unrelated,true,default);
order=await Read();order.Hold=true;await store.SaveOrder(order,false,default);
var independent=await workspace.CreateDraft(new(order.SourceId,[unrelated.Id],day),"hold-check",default);
Check(OrderWorkspace.OrderIds(independent.RequestJson).SequenceEqual([unrelated.Id]) && ManifestReplanning.Included(independent.RequestJson).Length==0,"a held existing manifest does not block an unrelated new plan");
Check((await Read()).ManifestId==manual.Id && (await store.Manifests(default)).Single(m=>m.Id==manual.Id).Vehicle=="HLD-TRUCK","skipping a held manifest preserves its membership and truck");
await workspace.CancelDraft(independent.Id,"hold-check",default);
var physical=RoutingInput.Parse(independent.RequestJson);physical["reporting"]!.AsObject().Remove("fleetMode");
physical["vehicles"]=new JsonArray(new JsonObject{["id"]="HLD-TRUCK",["start"]=new JsonObject{["earliestStartTime"]="2040-06-01T06:00:00-04:00"},["end"]=new JsonObject{["latestEndTime"]="2040-06-01T18:00:00-04:00"}},new JsonObject{["id"]="FREE"});
Check(!RoutingInput.Items(RoutingInput.Parse(await source.ExcludeBookedTrucks(physical.ToJsonString(),day,default))["vehicles"]).Any(v=>RoutingInput.Text(v["id"])=="HLD-TRUCK"),"the skipped held manifest still reserves its physical truck");
order=await Read();order.Hold=false;await store.SaveOrder(order,false,default);
var combined=await workspace.CreateDraft(new(order.SourceId,[unrelated.Id],day),"hold-check",default);
Check(OrderWorkspace.OrderIds(combined.RequestJson).ToHashSet().SetEquals([unrelated.Id,order.Id]) && ManifestReplanning.Included(combined.RequestJson).Single().LocalId==manual.Id,"clearing Hold restores automatic inclusion of the existing manifest");
await workspace.CancelDraft(combined.Id,"hold-check",default);

FirebirdRoutingSource Native(ITenantContext who,string key)=>new(new NpgsqlConnectionFactory(dataSource,who),who,Options.Create(new FirebirdRoutingOptions{Enabled=true,TenantId=who.TenantId,SourceKey=key,ConnectionString="unused: PostgreSQL-only hold checks"}));
string NativeRequest(string kind,string sourceKey="hold-nova")
{
    var id=kind=="P"?"FB-P-42":"FB-42";
    return new JsonObject{["orders"]=new JsonObject{[kind=="P"?"pickups":"deliveries"]=new JsonArray(new JsonObject{["id"]=id})},["reporting"]=new JsonObject{
        ["firebirdSource"]=sourceKey,["orders"]=new JsonObject{[id]=new JsonObject{["nativeOrderId"]=42L,["nativeStopId"]=43L,["nativeStopKind"]=kind}}}}.ToJsonString();
}
await db.ExecuteAsync("INSERT INTO aurora_order_routing(tenant_id,source_key,order_id,hold) VALUES(@tenant,'hold-nova',42,true)",new{tenant});
var native=Native(context,"hold-nova");
foreach(var kind in new[]{"D","P"})await RejectHold(()=>native.RejectHeldOrders(NativeRequest(kind),default),"native Hold blocks "+kind+" work for the same order");
await Native(new Context(other),"hold-nova").RejectHeldOrders(NativeRequest("D"),default);
Check(true,"native Hold does not leak between tenants");
await Native(context,"other-source").RejectHeldOrders(NativeRequest("D","other-source"),default);
Check(true,"native Hold does not leak between Nova databases");
var nativeSource=Guid.NewGuid();
await db.ExecuteAsync("INSERT INTO aurora_order_source(tenant_id,id,name,request) VALUES(@tenant,@nativeSource,'Hold native snapshot',CAST(@request AS jsonb))",new{tenant,nativeSource,request=NativeRequest("D")});
foreach(var id in new[]{"FB-42","FB-P-42"})await db.ExecuteAsync("INSERT INTO aurora_order(tenant_id,source_id,id,scheduled_at,customer,city,details) VALUES(@tenant,@nativeSource,@id,now(),'Native held order','','{}')",new{tenant,nativeSource,id});
Check((await store.OrdersById(nativeSource,["FB-42","FB-P-42"],default)).All(o=>o.Hold),"native cached pickup and delivery rows read the live Hold setting");
await db.ExecuteAsync("UPDATE aurora_order_routing SET hold=false,revision=revision+1 WHERE tenant_id=@tenant AND source_key='hold-nova' AND order_id=42",new{tenant});
await native.RejectHeldOrders(NativeRequest("D"),default);
Check((await store.OrdersById(nativeSource,["FB-42","FB-P-42"],default)).All(o=>!o.Hold),"clearing native Hold restores both work types without replacing cached orders");
Console.WriteLine($"{count} database-backed order Hold checks passed.");
sealed class Context(Guid id):ITenantContext{public Guid? TenantIdOrNull=>id;public Guid? UserIdOrNull=>null;}
