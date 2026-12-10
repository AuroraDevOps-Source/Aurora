using System.Text.Json.Nodes;
using Aurora.Contracts;
using Aurora.Infrastructure.Data;
using Aurora.Infrastructure.Tenancy;
using Aurora.Modules.Routing;
using Aurora.Modules.Routing.Optimization;
using Dapper;
using Npgsql;

int count=0;
void Check(bool ok,string name){if(!ok)throw new Exception(name);count++;Console.WriteLine("PASS "+name);}
async Task Reject(Func<Task> action,string fragment,string name)
{
    try{await action();throw new Exception("Unexpected acceptance: "+name);}
    catch(FormatException e)when(e.Message.Contains(fragment,StringComparison.OrdinalIgnoreCase)){Check(true,name);}
}
string Input()=>"""
{"orders":{"deliveries":[{"id":"HOT","properties":{"outsourcingCost":10}},{"id":"NORMAL"},{"id":"OPTIONAL","properties":{"insourcingRevenue":25}}]},"vehicles":[{"id":"TRUCK"}],"reporting":{"orders":{"HOT":{"hot":true},"NORMAL":{},"OPTIONAL":{}}}}
""";
OptimizationResultDto Result(string request,params (string Truck,string[] Orders)[] routes)
{
    var response=new JsonObject{["status"]="SUCCEEDED",["metrics"]=new JsonObject{["numberOfScheduledOrders"]=routes.Sum(r=>r.Orders.Length),["numberOfUnscheduledOrders"]=OrderWorkspace.OrderIds(request).Length-routes.Sum(r=>r.Orders.Length),["costs"]=new JsonObject{["grossTotal"]=125,["netTotal"]=-999875}},["routes"]=new JsonArray(routes.Select(r=>(JsonNode)new JsonObject{
        ["vehicleId"]=r.Truck,["stops"]=new JsonArray(r.Orders.Select(id=>(JsonNode)new JsonObject{["locationId"]=id,["appointments"]=new JsonArray(new JsonObject{["tasks"]=new JsonArray(new JsonObject{["orderId"]=id,["type"]="DELIVERY"})})}).ToArray())}).ToArray())};
    return OptimizationService.Describe("hot.json",request,new PtvRun("fixture","SUCCEEDED",new(200,"OK",response.ToJsonString()),TimeSpan.Zero));
}
var input=Input();
var wire=RoutingInput.Parse(ManifestReportExtractor.RemoveReportingSidecar(input));
var solverOrders=RoutingInput.Orders(wire).ToDictionary(o=>RoutingInput.Text(o["id"])!);
Check(solverOrders["HOT"]["properties"]?["outsourcingCost"] is null && solverOrders["HOT"]["properties"]?["insourcingRevenue"] is null,"Hot participates in PTV's first scheduling objective");
Check(solverOrders["NORMAL"]["properties"]?["insourcingRevenue"]?.GetValue<double>()==1_000_000,"ordinary freight receives a secondary incentive to ship");
Check(solverOrders["OPTIONAL"]["properties"]?["insourcingRevenue"]?.GetValue<double>()==25,"explicit optional-order economics are preserved");
Check(wire["reporting"] is null && Input()==input,"provider priority is applied only to a copy with the sidecar removed");
var noHot=RoutingInput.Parse(input);noHot["reporting"]!["orders"]!["HOT"]!["hot"]=false;
Check(RoutingInput.Orders(RoutingInput.Parse(ManifestReportExtractor.RemoveReportingSidecar(noHot.ToJsonString()))).ElementAt(1)["properties"] is null,"plans without Hot retain the normal provider objective");
await Reject(()=>Task.FromResult(PlanOrderDecisions.Set(input,"HOT",PlanOrderDecisions.Excluded)),"Hot order","manual removal of Hot is rejected");
foreach(var decision in new[]{PlanOrderDecisions.Excluded,PlanOrderDecisions.LeftOff})
{
    var bypass=RoutingInput.Parse(input);bypass["reporting"]!["orderDecisions"]=new JsonObject{["HOT"]=decision};
    await Reject(()=>Task.FromResult(PlanOrderDecisions.Prepare(bypass.ToJsonString())),"Hot order","prepared requests reject client-supplied "+decision+" for Hot");
}
var normalOnly=Result(input,("TRUCK",["NORMAL"]));
Check(OrderHot.Missing(input,normalOnly.Routes).SequenceEqual(["HOT"]),"missing Hot is detected from actual route tasks even without a dropped-order entry");
await Reject(()=>{OrderHot.RequireScheduled(input,normalOnly.Routes);return Task.CompletedTask;},"Hot orders must ship","an incomplete plan cannot be accepted");
var pinned=PlanOrderDecisions.Set(input,"NORMAL","truck:TRUCK");
var preserved=RoutingInput.Parse(PlanOrderDecisions.PreserveLeftOff(pinned,normalOnly));
Check(PlanOrderDecisions.Get(preserved,"HOT")=="" && PlanOrderDecisions.Get(preserved,"OPTIONAL")==PlanOrderDecisions.LeftOff,"manual route additions keep unscheduled Hot eligible while preserving ordinary left-off decisions");
var withHot=Result(input,("TRUCK",["HOT"]));OrderHot.RequireScheduled(input,withHot.Routes);
Check(withHot.Summary!.Cost==125,"solver incentive does not appear as estimated operating cost");
var best=PlanningCandidateSelection.LeastMiles([new("short-invalid",DateTimeOffset.UtcNow,normalOnly.Summary! with {Kilometers=1}){MissingHotOrders=["HOT"]},new("valid",DateTimeOffset.UtcNow,withHot.Summary! with {Kilometers=10})]);
Check(best?.Id=="valid","automatic selection cannot favor a shorter plan that omits Hot");

var connection=Environment.GetEnvironmentVariable("ORDER_HOT_TEST_CONNECTION")??throw new Exception("Set ORDER_HOT_TEST_CONNECTION to a migrated disposable local database.");
var builder=new NpgsqlConnectionStringBuilder(connection);
if(builder.Host is not ("127.0.0.1" or "localhost") || builder.Database?.StartsWith("aurora_hold_check_")!=true)throw new Exception("Use a disposable local database.");
var tenant=Guid.NewGuid();var other=Guid.NewGuid();
await using(var setup=new NpgsqlConnection(connection))
{
    await setup.OpenAsync();await setup.ExecuteAsync("INSERT INTO tenant(id,name,slug) VALUES(@tenant,'Hot checks',@slug),(@other,'Other Hot tenant',@otherSlug)",new{tenant,other,slug=tenant.ToString(),otherSlug=other.ToString()});
}
builder.Options="-c role=aurora_app";
await using var pool=NpgsqlDataSource.Create(builder.ConnectionString);
var who=new Context(tenant);var factory=new NpgsqlConnectionFactory(pool,who);
await using var db=await factory.OpenConnectionAsync();
Check(await db.ExecuteScalarAsync<bool>("SELECT current_user='aurora_app'"),"database checks use the tenant-scoped application role");
var terminals=new TerminalStore(factory,who);var equipment=new EquipmentStore(factory,who);var drivers=new DriverStore(factory,who);
var source=new LocalPlanningDataSource(factory,who,terminals,equipment,drivers);var store=new TmsStore(factory,who,source);var workspace=new OrderWorkspace(factory,who,source);var hotStore=new OrderRoutingFlagsStore(factory,who);
var terminal=new TerminalDto{Code="HOT",Name="Hot checks",Latitude=40,Longitude=-80};await terminals.Save(terminal,true,default);
await equipment.Save(new EquipmentTypeDto{Code="HOT",Description="Hot truck",Weight=10000,Cubes=1000,PerHour=25,PerKilometer=1},default);
foreach(var id in new[]{"HOT-TRUCK","NORMAL-TRUCK"})await equipment.Save(new EquipmentUnitDto{Id=id,TypeCode="HOT",Terminal="HOT",Available=true,UseForRouting=true,UtcOffset="-05:00"},default);
foreach(var id in new[]{"HOT","NORMAL"})await store.SaveOrder(new(){Id=id,Customer=id+" customer",TerminalId=terminal.Id,UseConsigneeAddress=true,Latitude=40.1,Longitude=-80.1,Weight=100,Cube=10,Pieces=1,Hot=id=="HOT"},true,default);
var orders=(await store.Orders(null,null,null,null,null,default)).Where(o=>o.TerminalCode=="HOT").ToArray();
var sourceId=orders[0].SourceId;
Check(orders.Single(o=>o.Id=="HOT").Hot && !orders.Single(o=>o.Id=="NORMAL").Hot,"saving and reopening round-trips Hot with false as default");
Check(!await db.ExecuteScalarAsync<bool>("SELECT details ? 'Hot' FROM aurora_order WHERE tenant_id=@tenant AND source_id=@sourceId AND id='HOT'",new{tenant,sourceId}),"Hot is outside synchronized business details");
await db.ExecuteAsync("UPDATE aurora_order SET details=details || '{\"Notes\":\"Sync refresh\",\"Hot\":false}'::jsonb WHERE tenant_id=@tenant AND source_id=@sourceId AND id='HOT'",new{tenant,sourceId});
Check((await store.OrdersById(sourceId,["HOT"],default)).Single().Hot,"business-data synchronization cannot clear the routing flag");
var day=new DateOnly(2040,6,4);var plan=await workspace.CreateDraft(new(sourceId,["HOT","NORMAL"],day),"hot-check",default);
Check(OrderHot.IsHot(RoutingInput.Parse(plan.RequestJson),"HOT"),"new planning drafts load current Hot flags");
var forged=RoutingInput.Parse(plan.RequestJson);forged["reporting"]!["orders"]!["HOT"]!["hot"]=false;forged["reporting"]!["orders"]!["NORMAL"]!["hot"]=true;
var validated=await workspace.ValidateDraft(plan.Id,"hot-check",forged.ToJsonString(),default);
Check(OrderHot.IsHot(RoutingInput.Parse(validated),"HOT") && !OrderHot.IsHot(RoutingInput.Parse(validated),"NORMAL"),"server restores flags from saved identities on every run");
var hotTruck=TypeFleetPlanning.Slot("HOT",1);var normalTruck=TypeFleetPlanning.Slot("HOT",2);
var omitted=Result(validated,(normalTruck,["NORMAL"]));
await Reject(()=>workspace.ValidateRoutingResult(plan.Id,"hot-check",omitted,default),"Hot orders must ship","acceptance checks current mandatory freight");
await Reject(()=>workspace.Finish(plan.Id,Guid.NewGuid(),"hot-check",omitted,default,acceptedRequest:validated),"Hot orders must ship","Finish rejects missing Hot even if candidate acceptance is bypassed");
var complete=Result(validated,(hotTruck,["HOT"]),(normalTruck,["NORMAL"]));
await Reject(()=>workspace.Finish(plan.Id,Guid.NewGuid(),"hot-check",complete,default,[normalTruck],validated),"Hot orders must ship","partial route acceptance cannot omit the Hot truck");
var normal=(await store.OrdersById(sourceId,["NORMAL"],default)).Single();normal.Hot=true;await store.SaveOrder(normal,false,default);
var hotOnly=Result(validated,(hotTruck,["HOT"]));
await Reject(()=>workspace.ValidateRoutingResult(plan.Id,"hot-check",hotOnly,default),"NORMAL","Hot marked after optimization blocks stale acceptance");
await Reject(()=>workspace.Finish(plan.Id,Guid.NewGuid(),"hot-check",hotOnly,default,acceptedRequest:validated),"NORMAL","Hot marked after optimization blocks stale manifest creation");
Check(OrderHot.IsHot(RoutingInput.Parse((await workspace.Draft(plan.Id,"hot-check",default)).RequestJson),"NORMAL"),"reopening a draft refreshes the current Hot flags");
Check((await workspace.Manifests(default)).Count==0,"all rejected results leave no partial manifests");
await workspace.CancelDraft(plan.Id,"hot-check",default);
normal=(await store.OrdersById(sourceId,["NORMAL"],default)).Single();normal.Hold=true;await store.SaveOrder(normal,false,default);
await Reject(()=>workspace.CreateDraft(new(sourceId,["NORMAL"],day),"hot-check",default),"on hold","Hot never overrides Hold");
normal=(await store.OrdersById(sourceId,["NORMAL"],default)).Single();normal.Hold=false;normal.Hot=false;await store.SaveOrder(normal,false,default);
plan=await workspace.CreateDraft(new(sourceId,["HOT","NORMAL"],day),"hot-check",default);
validated=await workspace.ValidateDraft(plan.Id,"hot-check",plan.RequestJson,default);
hotOnly=Result(validated,(hotTruck,["HOT"]));
await workspace.ValidateRoutingResult(plan.Id,"hot-check",hotOnly,default);
var session=Guid.NewGuid();var manifests=await workspace.Finish(plan.Id,session,"hot-check",hotOnly,default,acceptedRequest:validated);
Check(manifests.Count==1 && manifests.Single().Route.Pros.Single().ProNumber=="HOT","a feasible plan ships Hot while ordinary freight may remain unrouted");
Check((await workspace.Finish(plan.Id,session,"hot-check",hotOnly,default,acceptedRequest:validated)).Single().Id==manifests.Single().Id,"successful manifest creation remains idempotent");

string Native(string key)=>new JsonObject{["orders"]=new JsonObject{["deliveries"]=new JsonArray(new JsonObject{["id"]="FB-42"}),["pickups"]=new JsonArray(new JsonObject{["id"]="FB-P-42"})},["reporting"]=new JsonObject{["firebirdSource"]=key,["orders"]=new JsonObject{["FB-42"]=new JsonObject{["nativeOrderId"]=42L},["FB-P-42"]=new JsonObject{["nativeOrderId"]=42L}}}}.ToJsonString();
await db.ExecuteAsync("INSERT INTO aurora_order_routing(tenant_id,source_key,order_id,hot) VALUES(@tenant,'hot-native',42,true)",new{tenant});
var native=Native("hot-native");var mapped=RoutingInput.Parse(await hotStore.Apply(native,native,Guid.NewGuid(),default));
Check(OrderHot.IsHot(mapped,"FB-42") && OrderHot.IsHot(mapped,"FB-P-42"),"native Hot applies to both pickup and delivery work");
var tampered=RoutingInput.Parse(native);tampered["reporting"]!["firebirdSource"]="other";tampered["reporting"]!["orders"]!["FB-42"]!["nativeOrderId"]=999;
Check(OrderHot.IsHot(RoutingInput.Parse(await hotStore.Apply(tampered.ToJsonString(),native,Guid.NewGuid(),default)),"FB-42"),"client changes cannot replace the saved Nova identity used for Hot");
var otherWho=new Context(other);var otherStore=new OrderRoutingFlagsStore(new(pool,otherWho),otherWho);
Check(!OrderHot.IsHot(RoutingInput.Parse(await otherStore.Apply(native,native,Guid.NewGuid(),default)),"FB-42"),"Hot cannot leak across tenants");
var otherDb=Native("another-native");Check(!OrderHot.IsHot(RoutingInput.Parse(await hotStore.Apply(otherDb,otherDb,Guid.NewGuid(),default)),"FB-42"),"Hot cannot leak across Nova databases");
var nativeSource=Guid.NewGuid();await db.ExecuteAsync("INSERT INTO aurora_order_source(tenant_id,id,name,request) VALUES(@tenant,@nativeSource,'Hot native snapshot',CAST(@native AS jsonb))",new{tenant,nativeSource,native});
foreach(var id in new[]{"FB-42","FB-P-42"})await db.ExecuteAsync("INSERT INTO aurora_order(tenant_id,source_id,id,scheduled_at,customer,city,details) VALUES(@tenant,@nativeSource,@id,now(),'Hot native','','{}')",new{tenant,nativeSource,id});
Check((await store.OrdersById(nativeSource,["FB-42","FB-P-42"],default)).All(o=>o.Hot),"cached native grid rows read the live Hot setting");
await db.ExecuteAsync("UPDATE aurora_order_routing SET hot=false WHERE tenant_id=@tenant AND source_key='hot-native' AND order_id=42",new{tenant});
Check((await store.OrdersById(nativeSource,["FB-42","FB-P-42"],default)).All(o=>!o.Hot),"clearing native Hot immediately restores normal grid rows");
Console.WriteLine($"{count} Hot order checks passed.");
sealed class Context(Guid id):ITenantContext{public Guid? TenantIdOrNull=>id;public Guid? UserIdOrNull=>null;}
