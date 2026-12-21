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
JsonObject Appointment(string? start="2040-06-04T09:00:00-05:00",string? end="2040-06-04T10:00:00-05:00",bool confirmed=true)=>new(){["blockBegin"]=start,["blockEnd"]=end,["confirmed"]=confirmed};
OptimizationResultDto Result(string request,string truck,params string[] ids)
{
    var root=RoutingInput.Parse(request);var orders=RoutingInput.Orders(root).ToDictionary(o=>RoutingInput.Text(o["id"])!);
    var response=new JsonObject{["status"]="SUCCEEDED",["metrics"]=new JsonObject{["numberOfScheduledOrders"]=ids.Length,["numberOfUnscheduledOrders"]=0},["routes"]=new JsonArray(new JsonObject{
        ["vehicleId"]=truck,["stops"]=new JsonArray(ids.Select(id=>(JsonNode)new JsonObject{["locationId"]=RoutingInput.CustomerTask(orders[id])!["locationId"]!.DeepClone(),["appointments"]=new JsonArray(new JsonObject{["tasks"]=new JsonArray(new JsonObject{["orderId"]=id,["type"]=RoutingInput.IsPickup(orders[id])?"PICKUP":"DELIVERY"})})}).ToArray())})};
    return OptimizationService.Describe("appointment.json",request,new PtvRun("fixture","SUCCEEDED",new(200,"OK",response.ToJsonString()),TimeSpan.Zero));
}
var original=RoutingInput.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"sample.json")));
var orderIds=RoutingInput.Orders(original).Select(o=>RoutingInput.Text(o["id"])!).ToArray();var required=orderIds[0];var ordinary=orderIds[1];var truck=RoutingInput.Text(RoutingInput.Items(original["vehicles"]).First()["id"])!;
foreach(var id in orderIds){var r=RoutingInput.ReportOrder(original,id)!;r.Remove("appointment");r.Remove("appointmentDetail");}
RoutingInput.ReportOrder(original,required)!["appointmentRequired"]=true;
Check(OrderAppointment.Issue(original,required) is not null && OrderAppointment.Issue(original,ordinary) is null,"only flagged orders require appointments");
foreach(var (name,appointment) in new (string,JsonObject)[]{("unconfirmed",Appointment(confirmed:false)),("missing end",Appointment(end:null)),("reversed",Appointment(end:"2040-06-04T08:00:00-05:00")),("missing offset",Appointment(start:"2040-06-04T09:00:00")),("empty",new())})
{
    var root=(JsonObject)original.DeepClone();RoutingInput.ReportOrder(root,required)!["appointment"]=appointment;
    Check(OrderAppointment.Issue(root,required) is not null,name+" cannot satisfy a required appointment");
    Check(!OrderWorkspace.OrderIds(ManifestReportExtractor.RemoveReportingSidecar(RoutingInput.Prepare(root.ToJsonString()))).Contains(required),name+" is excluded before provider submission");
}
var released=(JsonObject)original.DeepClone();RoutingInput.ReportOrder(released,required)!["appointment"]=Appointment();
Check(OrderAppointment.Issue(released,required) is null,"a confirmed dated appointment makes the order eligible");
var cleared=(JsonObject)original.DeepClone();RoutingInput.ReportOrder(cleared,required)!["appointmentRequired"]=false;
Check(OrderWorkspace.OrderIds(ManifestReportExtractor.RemoveReportingSidecar(RoutingInput.Prepare(cleared.ToJsonString()))).Contains(required),"clearing Appointment Required restores ordinary eligibility without an appointment");
var prepared=RoutingInput.Prepare(original.ToJsonString());var wire=ManifestReportExtractor.RemoveReportingSidecar(prepared);
Check(!OrderWorkspace.OrderIds(wire).Contains(required) && OrderWorkspace.OrderIds(wire).Contains(ordinary),"missing required appointments are filtered without dropping eligible freight");
Check(OrderWorkspace.OrderIds(prepared).Contains(required),"blocked freight remains available for planner review");
var described=RoutingInput.Describe(RoutingInput.Parse(prepared),required);
Check(described is {Required:true,RoutingIssue:not null},"appointment displays explain the routing block");
var result=Result(prepared,truck,ordinary);
Check(result.DroppedOrders.Single(o=>o.OrderId==required).Reason.Contains("requires an appointment"),"left-off results name the missing appointment");
Check(result.Summary!.Scheduled==1 && result.Summary.Unscheduled==1,"excluded appointment freight is included in unscheduled totals");
var bad=Result(prepared,truck,required);
await Reject(()=>{OrderAppointment.RequireRoutable(prepared,bad.Routes);return Task.CompletedTask;},"requires an appointment","a provider route cannot bypass the appointment check");
var pinned=PlanningRequest.Prepare(new(Guid.NewGuid(),"appointment.json",PlanOrderDecisions.Set(original.ToJsonString(),required,"truck:"+truck),null,10));
Check(!OrderWorkspace.OrderIds(ManifestReportExtractor.RemoveReportingSidecar(pinned)).Contains(required),"manual truck pins cannot force missing-appointment freight onto a route");
var seeded=QuickUpdate.Prepare(prepared,bad.RawResponse);
Check(!RoutingInput.Items(RoutingInput.Parse(seeded)["routes"]).SelectMany(r=>RoutingInput.Items(r["stops"])).SelectMany(s=>RoutingInput.Items(s["appointments"])).SelectMany(a=>RoutingInput.Items(a["tasks"])).Any(t=>RoutingInput.Text(t["orderId"])==required),"quick updates discard the blocked prior assignment");
var imported=RoutingInput.Parse(prepared);imported["routes"]=RoutingInput.Parse(bad.RawResponse)["routes"]!.DeepClone();
Check(!RoutingInput.Items(RoutingInput.Parse(ManifestReportExtractor.RemoveReportingSidecar(imported.ToJsonString()))["routes"]).Any(),"preassigned imported routes cannot reintroduce blocked freight");
var all=(JsonObject)original.DeepClone();foreach(var id in orderIds)RoutingInput.ReportOrder(all,id)!["appointmentRequired"]=true;
Check(PlanningEligibility.AllBlocked(all.ToJsonString()),"all-required missing appointments are detected without an empty paid request");
RoutingInput.ReportOrder(all,required)!["hot"]=true;
await Reject(()=>{OrderHot.RequireScheduled(all.ToJsonString(),[]);return Task.CompletedTask;},"Hot orders","Hot does not override an absent required appointment");
var pickup=(JsonObject)original.DeepClone();var delivery=pickup["orders"]!["deliveries"]![0]!.AsObject();delivery["pickup"]=delivery["delivery"]!.DeepClone();delivery.Remove("delivery");
Check(OrderAppointment.Issue(pickup,required) is not null,"pickup work also respects the order requirement");
Check(PlanningCandidateSelection.LeastMiles([new("invalid",DateTimeOffset.UtcNow,bad.Summary! with {Kilometers=1}){MissingAppointments=[required]},new("valid",DateTimeOffset.UtcNow,result.Summary! with {Kilometers=10})])?.Id=="valid","automatic selection skips invalid scheduled appointments");

var connection=Environment.GetEnvironmentVariable("APPOINTMENT_REQUIRED_TEST_CONNECTION")??throw new Exception("Set APPOINTMENT_REQUIRED_TEST_CONNECTION to a migrated disposable local database.");
var builder=new NpgsqlConnectionStringBuilder(connection);
if(builder.Host is not ("127.0.0.1" or "localhost") || builder.Database?.StartsWith("aurora_hold_check_")!=true)throw new Exception("Use a disposable local database.");
var tenant=Guid.NewGuid();var other=Guid.NewGuid();
await using(var setup=new NpgsqlConnection(connection))
{
    await setup.OpenAsync();await setup.ExecuteAsync("INSERT INTO tenant(id,name,slug) VALUES(@tenant,'Appointment checks',@slug),(@other,'Other appointment tenant',@otherSlug)",new{tenant,other,slug=tenant.ToString(),otherSlug=other.ToString()});
}
builder.Options="-c role=aurora_app";await using var pool=NpgsqlDataSource.Create(builder.ConnectionString);
var who=new Context(tenant);var factory=new NpgsqlConnectionFactory(pool,who);await using var db=await factory.OpenConnectionAsync();
Check(await db.ExecuteScalarAsync<bool>("SELECT current_user='aurora_app'"),"persistence checks use the scoped application role");
var terminals=new TerminalStore(factory,who);var equipment=new EquipmentStore(factory,who);var drivers=new DriverStore(factory,who);
var source=new LocalPlanningDataSource(factory,who,terminals,equipment,drivers);var store=new TmsStore(factory,who,source);var workspace=new OrderWorkspace(factory,who,source);var flags=new OrderRoutingFlagsStore(factory,who);
var terminal=new TerminalDto{Code="APPT",Name="Appointment checks",Latitude=40,Longitude=-80};await terminals.Save(terminal,true,default);
await equipment.Save(new EquipmentTypeDto{Code="APPT",Description="Appointment truck",Weight=10000,Cubes=1000,PerHour=25,PerKilometer=1},default);
foreach(var id in new[]{"REQUIRED","NORMAL"})await store.SaveOrder(new(){Id=id,Customer=id+" consignee",TerminalId=terminal.Id,UseConsigneeAddress=true,Latitude=40.1,Longitude=-80.1,Weight=100,Cube=10,Pieces=1,AppointmentRequired=id=="REQUIRED"},true,default);
var orders=await store.Orders(null,null,null,null,null,default);var sourceId=orders[0].SourceId;
Check(orders.Single(o=>o.Id=="REQUIRED").AppointmentRequired && !orders.Single(o=>o.Id=="NORMAL").AppointmentRequired,"Appointment Required saves and defaults to false");
Check(!await db.ExecuteScalarAsync<bool>("SELECT details ? 'AppointmentRequired' FROM aurora_order WHERE tenant_id=@tenant AND source_id=@sourceId AND id='REQUIRED'",new{tenant,sourceId}),"requirements stay outside synchronized business details");
await db.ExecuteAsync("UPDATE aurora_order SET details=details || '{\"AppointmentRequired\":false}'::jsonb WHERE tenant_id=@tenant AND source_id=@sourceId AND id='REQUIRED'",new{tenant,sourceId});
Check((await store.OrdersById(sourceId,["REQUIRED"],default)).Single().AppointmentRequired,"refreshes cannot overwrite the requirement");
var manual=new TmsManifest{Number="Appointment assignment check"};await store.SaveManifest(manual,true,default);
await Reject(()=>store.ChangeOrders(manual.Id,new([new(sourceId,"REQUIRED")],manual.Revision),false,false,default),"requires an appointment","manual manifest assignment cannot bypass missing appointments");
var plan=await workspace.CreateDraft(new(sourceId,["REQUIRED","NORMAL"],new(2040,6,4)),"appt-check",default);
Check(OrderAppointment.Required(RoutingInput.Parse(plan.RequestJson),"REQUIRED"),"new plans load saved requirements");
var forged=RoutingInput.Parse(plan.RequestJson);RoutingInput.ReportOrder(forged,"REQUIRED")!["appointmentRequired"]=false;
var validated=await workspace.ValidateDraft(plan.Id,"appt-check",forged.ToJsonString(),default);
Check(OrderAppointment.Required(RoutingInput.Parse(validated),"REQUIRED"),"each run restores flags instead of trusting client metadata");
var routeTruck=TypeFleetPlanning.Slot("APPT",1);var blockedResult=Result(validated,routeTruck,"REQUIRED");
await Reject(()=>workspace.ValidateRoutingResult(plan.Id,"appt-check",blockedResult,default,validated),"requires an appointment","candidate acceptance rejects missing required appointments");
await Reject(()=>workspace.Finish(plan.Id,Guid.NewGuid(),"appt-check",blockedResult,default,acceptedRequest:validated),"requires an appointment","Finish rejects a bypassed candidate with a missing required appointment");
var normalOrder=(await store.OrdersById(sourceId,["NORMAL"],default)).Single();normalOrder.AppointmentRequired=true;await store.SaveOrder(normalOrder,false,default);
var stale=Result(validated,routeTruck,"NORMAL");
await Reject(()=>workspace.ValidateRoutingResult(plan.Id,"appt-check",stale,default,validated),"requires an appointment","a requirement set after optimization blocks stale acceptance");
await Reject(()=>workspace.Finish(plan.Id,Guid.NewGuid(),"appt-check",stale,default,acceptedRequest:validated),"requires an appointment","a requirement set after optimization blocks stale Finish");
Check(OrderAppointment.Required(RoutingInput.Parse((await workspace.Draft(plan.Id,"appt-check",default)).RequestJson),"NORMAL"),"reopening a draft refreshes the flag");
Check((await workspace.Manifests(default)).Count==0,"blocked routes create no partial manifests");
var withAppointment=RoutingInput.Parse(validated);RoutingInput.ReportOrder(withAppointment,"REQUIRED")!["appointment"]=Appointment();
var releasedRequest=await workspace.ValidateDraft(plan.Id,"appt-check",withAppointment.ToJsonString(),default);
var releasedResult=Result(releasedRequest,routeTruck,"REQUIRED");
await workspace.ValidateRoutingResult(plan.Id,"appt-check",releasedResult,default,releasedRequest);
var session=Guid.NewGuid();var manifests=await workspace.Finish(plan.Id,session,"appt-check",releasedResult,default,acceptedRequest:releasedRequest);
Check(manifests.Count==1 && manifests.Single().Route.Pros.Single().ProNumber=="REQUIRED","a confirmed plan appointment permits routing while missing appointments stay off");
Check((await workspace.Finish(plan.Id,session,"appt-check",releasedResult,default,acceptedRequest:releasedRequest)).Single().Id==manifests.Single().Id,"retrying a completed manifest remains idempotent");
normalOrder=(await store.OrdersById(sourceId,["NORMAL"],default)).Single();normalOrder.AppointmentFrom=DateTimeOffset.Parse("2040-06-04T09:00:00-05:00");normalOrder.AppointmentTo=normalOrder.AppointmentFrom.Value.AddHours(1);await store.SaveOrder(normalOrder,false,default);
await store.ChangeOrders(manual.Id,new([new(sourceId,"NORMAL")],manual.Revision),false,false,default);
Check((await store.OrdersById(sourceId,["NORMAL"],default)).Single().ManifestId==manual.Id,"a saved order appointment permits manual assignment");

string Native(string key)=>new JsonObject{["orders"]=new JsonObject{["deliveries"]=new JsonArray(new JsonObject{["id"]="FB-42"}),["pickups"]=new JsonArray(new JsonObject{["id"]="FB-P-42"})},["reporting"]=new JsonObject{["firebirdSource"]=key,["orders"]=new JsonObject{["FB-42"]=new JsonObject{["nativeOrderId"]=42L},["FB-P-42"]=new JsonObject{["nativeOrderId"]=42L}}}}.ToJsonString();
await db.ExecuteAsync("INSERT INTO aurora_order_routing(tenant_id,source_key,order_id,appointment_required) VALUES(@tenant,'appt-native',42,true)",new{tenant});
var native=Native("appt-native");var mapped=RoutingInput.Parse(await flags.Apply(native,native,Guid.NewGuid(),default));
Check(OrderAppointment.Required(mapped,"FB-42") && OrderAppointment.Required(mapped,"FB-P-42"),"native requirements cover both pickup and delivery work");
var otherWho=new Context(other);var otherFlags=new OrderRoutingFlagsStore(new(pool,otherWho),otherWho);
Check(!OrderAppointment.Required(RoutingInput.Parse(await otherFlags.Apply(native,native,Guid.NewGuid(),default)),"FB-42"),"requirements are isolated by tenant");
var elsewhere=Native("another-database");Check(!OrderAppointment.Required(RoutingInput.Parse(await flags.Apply(elsewhere,elsewhere,Guid.NewGuid(),default)),"FB-42"),"requirements are isolated by Nova database");
var nativeSource=Guid.NewGuid();await db.ExecuteAsync("INSERT INTO aurora_order_source(tenant_id,id,name,request) VALUES(@tenant,@nativeSource,'Appointment native snapshot',CAST(@native AS jsonb))",new{tenant,nativeSource,native});
foreach(var id in new[]{"FB-42","FB-P-42"})await db.ExecuteAsync("INSERT INTO aurora_order(tenant_id,source_id,id,scheduled_at,customer,city,details) VALUES(@tenant,@nativeSource,@id,now(),'Appointment native','','{}')",new{tenant,nativeSource,id});
Check((await store.OrdersById(nativeSource,["FB-42","FB-P-42"],default)).All(o=>o.AppointmentRequired),"cached native grids read the live requirement");
await db.ExecuteAsync("UPDATE aurora_order_routing SET appointment_required=false WHERE tenant_id=@tenant AND source_key='appt-native' AND order_id=42",new{tenant});
Check((await store.OrdersById(nativeSource,["FB-42","FB-P-42"],default)).All(o=>!o.AppointmentRequired),"clearing the native requirement immediately updates cached grids");
Console.WriteLine($"{count} appointment-required checks passed.");
sealed class Context(Guid id):ITenantContext{public Guid? TenantIdOrNull=>id;public Guid? UserIdOrNull=>null;}
