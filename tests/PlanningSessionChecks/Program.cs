using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json.Nodes;
using Aurora.Api.Features.Routing;
using Aurora.Contracts;
using Aurora.Modules.Routing.Optimization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;

var count = 0;
void Check(bool ok, string name) { if (!ok) throw new Exception(name); count++; }
int Status(IResult r) => ((IStatusCodeHttpResult)r).StatusCode ?? 200;
PlanningSessionDto Value(IResult r) => (PlanningSessionDto)((IValueHttpResult)r).Value!;
var json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "sample.json"));
var input = RoutingInput.Parse(json);
var firstOrder = RoutingInput.Text(input["orders"]!["deliveries"]![0]!["id"])!;
var truck = RoutingInput.Text(input["vehicles"]![0]!["id"])!;
var location = RoutingInput.Text(input["orders"]!["deliveries"]![0]!["delivery"]!["locationId"])!;
var previous = new JsonObject { ["status"] = "SUCCEEDED", ["routes"] = new JsonArray(new JsonObject {
    ["vehicleId"] = truck, ["stops"] = new JsonArray(new JsonObject { ["locationId"] = location,
        ["appointments"] = new JsonArray(new JsonObject { ["tasks"] = new JsonArray(new JsonObject { ["orderId"] = firstOrder, ["type"] = "DELIVERY" }) }) }) }) };
var draftId = Guid.NewGuid();
var dto = new StartPlanningDto(Guid.NewGuid(), "sample.json", json, previous.ToJsonString(), 120, true, draftId);
var newCosts = (JsonObject)previous.DeepClone();
newCosts["metrics"] = JsonNode.Parse("{\"costs\":{\"grossTotal\":123},\"numberOfScheduledOrders\":1}");
newCosts["routes"]![0]!["metrics"] = JsonNode.Parse("{\"costs\":{\"total\":99}}");
var costSummary = RunSummary.Parse(newCosts.ToJsonString(), json, 1, "test");
Check(costSummary.Record.Cost == 123 && costSummary.Routes.Single().Cost == 99, "final costs match current progress schema");
var prepared = RoutingInput.Parse(PlanningRequest.Prepare(dto));
Check(prepared["settings"]!["duration"]!.GetValue<int>() == 120, "seeded replanning respects chosen budget, not hardcoded 5s");
Check(prepared["routes"]!.AsArray().Count == 1, "previous routes seed the new job");
var pin = prepared["constraints"]!["combinations"]!["orderVehicle"]![0]!;
var category = pin["orderCategory"]!.GetValue<string>();
Check(pin["type"]!.GetValue<string>() == "ORDER_REQUIRES_VEHICLE" && pin["violationCost"] is null, "assignment constraint is hard");
Check(prepared["vehicles"]![0]!["categories"]!.AsArray().Any(v => v!.GetValue<string>() == category), "pin belongs to designated vehicle");
Check(prepared["orders"]!["deliveries"]![0]!["properties"]!["categories"]!.AsArray().Any(v => v!.GetValue<string>() == category), "order requires pinned category");
var removed = RoutingInput.Parse(json); removed["vehicles"]!.AsArray().RemoveAt(0);
try { PlanningRequest.Prepare(dto with { RequestJson = removed.ToJsonString() }); throw new Exception("missing truck accepted"); }
catch (FormatException) { count++; }
Check(RoutingInput.Parse(json)["vehicles"]![0]!["categories"]?.ToJsonString().Contains("AURORA_PIN_") != true, "source remains immutable");

var portProbe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); portProbe.Start();
var port = ((IPEndPoint)portProbe.LocalEndpoint).Port; portProbe.Stop();
using var listener = new HttpListener(); listener.Prefixes.Add($"http://localhost:{port}/"); listener.Start();
var malformedSubmit = false;
var roadMode = "clear";
var providerCost = 88;
var submits = 0; var stops = 0; var done = false; var rejectStop = false; var rejectPoll = false;
JsonObject? providerRequest = null;
var loop = Task.Run(async () =>
{
    while (listener.IsListening)
    {
        HttpListenerContext context;
        try { context = await listener.GetContextAsync(); } catch { break; }
        var path = context.Request.Url!.AbsolutePath;
        var body = "{}";
        if (path == "/roads")
        {
            if (roadMode == "fail") context.Response.StatusCode = 403;
            var waypoints = context.Request.QueryString.GetValues("waypoints")!;
            var restricted = roadMode == "all" || (roadMode == "north" && waypoints.Any(w => w.StartsWith("39.15,")))
                || (roadMode == "connector" && waypoints.Length > 3);
            body = restricted ? """{"violated":true,"events":[{"violation":{"type":"PROHIBITED"}}]}""" : """{"violated":false}""";
        }
        else if (path.EndsWith("/stop"))
        {
            stops++;
            if (rejectStop) context.Response.StatusCode = 503;
            else { done = true; context.Response.StatusCode = 202; }
        }
        else if (context.Request.HttpMethod == "POST")
        {
            submits++; using var reader = new StreamReader(context.Request.InputStream);
            providerRequest = RoutingInput.Parse(await reader.ReadToEndAsync());
            context.Response.StatusCode = 202; body = malformedSubmit ? "invalid-json" : "{\"id\":\"provider-job\"}";
        }
        else if (path.EndsWith("/progress"))
            body = "{\"samples\":[{\"time\":\"2026-09-23T12:00:00Z\",\"metrics\":{\"numberOfScheduledOrders\":1,\"numberOfUnscheduledOrders\":2,\"numberOfRoutes\":1,\"costs\":{\"grossTotal\":88}}}]}";
        else
        {
            if (rejectPoll) context.Response.StatusCode = 503;
            var result = (JsonObject)previous.DeepClone(); result["id"] = "provider-job"; result["status"] = done ? "SUCCEEDED" : "RUNNING";
            result["metrics"] = JsonNode.Parse("{\"numberOfScheduledOrders\":1,\"numberOfUnscheduledOrders\":2,\"numberOfRoutes\":1,\"totalCost\":88}");
            result["metrics"]!["totalCost"]=providerCost;
            body = result.ToJsonString();
        }
        var bytes = Encoding.UTF8.GetBytes(body); context.Response.ContentType = "application/json";
        await context.Response.OutputStream.WriteAsync(bytes); context.Response.Close();
    }
});
var directory = Path.Combine(Path.GetTempPath(), "aurora-session-checks-" + Guid.NewGuid().ToString("N"));
var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> { ["Routing:SessionPath"] = directory }).Build();
var protection = new EphemeralDataProtectionProvider();
var options = Options.Create(new PtvSettings { ApiKey = "test-only", RoutingUrl = $"http://localhost:{port}/roads", BaseUrl = $"http://localhost:{port}" });
var store = new PlanningSessions(config, new EnvironmentStub(), protection, options);
ClaimsPrincipal User(string tenant, string subject) => new(new ClaimsIdentity([new Claim("tenant_id", tenant), new Claim("sub", subject)], "test"));
var owner = User("tenant-a", "user-a");
var response = await store.Start(dto, owner);
Check(Status(response) == 200 && Value(response).Status == "QUEUING", "submit returns immediately with a session");
Check(providerRequest!["reporting"] is null, "provider receives no reporting sidecar");
response = await store.Start(dto, owner);
Check(submits == 1 && Status(response) == 200, "duplicate start does not issue another paid job");
Check(Status(await store.Start(dto with { DurationSeconds = 90 }, owner)) == 409, "same session cannot be repurposed");
Check(Status(await store.Poll(dto.Id, User("tenant-b", "user-a"), false, default)) == 404, "other tenant cannot read session");
Check(Status(await store.Poll(dto.Id, User("tenant-a", "user-b"), true, default)) == 404 && stops == 0, "other user cannot stop session");
response = await store.Poll(dto.Id, owner, false, default);
Check(Value(response).Status == "RUNNING" && Value(response).Result is null, "interim state does not become a final result");
Check(Value(response).Samples.Single().Cost == 88, "progress parses current costs.grossTotal");
Check(Value(response).Candidates.Count==1,"complete running result offered as a candidate");
var firstCandidate=Value(response).Candidates[0];
response=await store.Poll(dto.Id,owner,false,default);
Check(Value(response).Candidates.Count==1,"identical polls do not duplicate results");
providerCost=99;
response=await store.Poll(dto.Id,owner,false,default);
Check(Value(response).Candidates.Count==2,"changed result appended without losing earlier choice");
Check(Status(await store.Accept(dto.Id,firstCandidate.Id,User("tenant-b","user-a"),default))==404,"other tenant cannot accept a result");
Check(Status(await store.Accept(dto.Id,"unknown",owner,default))==404,"unknown result cannot be accepted");

rejectPoll = true;
Check(Status(await store.Poll(dto.Id, owner, false, default)) == 502 && submits == 1, "transient poll failure never resubmits");
rejectPoll = false; rejectStop = true;
Check(Status(await store.Poll(dto.Id, owner, true, default)) == 502, "stop rejection stays actionable");
rejectStop = false;
response = await store.Poll(dto.Id, owner, true, default);
Check(Value(response).Status == "STOPPING", "stop is distinct from completed result");
await store.Poll(dto.Id, owner, true, default);
Check(stops == 2, "accepted stop is not sent again");
response = await store.Poll(dto.Id, owner, false, default);
Check(Value(response).Status == "SUCCEEDED" && Value(response).Result is not null, "final result retrieved after stop");
Check((await store.Completed(dto.Id, draftId, owner, default)).Status == "SUCCEEDED", "finish reads the server-stored completed result");
Check(await store.CompletedRequest(dto.Id,draftId,owner,default)==dto.RequestJson,"manifest inputs come from completed session snapshot");
try { await store.CompletedRequest(dto.Id,Guid.NewGuid(),owner,default);throw new Exception("wrong request draft accepted"); } catch(FormatException){count++;}
try { await store.CompletedRequest(dto.Id,draftId,User("tenant-b","user-a"),default);throw new Exception("other tenant request accepted"); } catch(FormatException){count++;}
try { await store.Completed(dto.Id, Guid.NewGuid(), owner, default); throw new Exception("wrong draft accepted"); } catch (FormatException) { count++; }
try { await store.Completed(dto.Id, draftId, User("tenant-b", "user-a"), default); throw new Exception("other tenant accepted"); } catch (FormatException) { count++; }
response=await store.Accept(dto.Id,firstCandidate.Id,owner,default);
Check(Value(response).AcceptedCandidateId==firstCandidate.Id && Value(response).Result!.Summary!.Cost==88,"accepting earlier result uses its exact stored routes and metrics");
Check((await store.Completed(dto.Id,draftId,owner,default)).Summary!.Cost==88,"manifest creation uses selected result");
Check(Status(await store.Accept(dto.Id,firstCandidate.Id,owner,default))==200,"accept is idempotent");
Check(Status(await store.Accept(dto.Id,"other",owner,default))==409,"later selection cannot replace accepted plan");
var recovered = new PlanningSessions(config, new EnvironmentStub(), protection, options);
response = await recovered.Poll(dto.Id, owner, false, default);
Check(Value(response).Result is not null && submits == 1, "restart recovers final session without resubmission");
Check(!File.ReadAllText(Directory.GetFiles(directory, "*.json").Single()).Contains(firstOrder), "stored shipment data is encrypted");
Check(Value(response).RequestJson == "", "routine polls omit large inputs");
response = await recovered.Poll(dto.Id, owner, false, default, includeInputs: true);
Check(Value(response).RequestJson == json, "refresh restores original inputs on demand");
malformedSubmit = true;
var uncertain = dto with { Id = Guid.NewGuid() };
Check(Status(await store.Start(uncertain, owner)) == 502, "malformed accepted response remains uncertain, not invalid input");
response = await store.Poll(uncertain.Id, owner, false, default, includeInputs: true);
Check(Value(response).Status == "SUBMITTING" && Value(response).RequestJson == json, "uncertain submission retains recoverable inputs");
await store.Start(uncertain, owner);
Check(submits == 2, "uncertain submission is not repeated");
malformedSubmit=false;done=false;
var live=dto with {Id=Guid.NewGuid()};
await store.Start(live,owner);
var liveCandidate=Value(await store.Poll(live.Id,owner,false,default)).Candidates.Single();
rejectStop=true;
Check(Status(await store.Accept(live.Id,liveCandidate.Id,owner,default))==502,"failed stop retains pending selection");
rejectStop=false;
response=await store.Accept(live.Id,liveCandidate.Id,owner,default);
Check(Value(response).Result!.Status=="SUCCEEDED" && Value(response).AcceptedCandidateId==liveCandidate.Id,"running plan can be accepted and stopped");
providerCost=999;
response=await store.Poll(live.Id,owner,false,default);
Check(Value(response).Result!.Summary!.Cost==99,"poll cannot replace accepted snapshot with newer provider result");
// A provider may leave a pinned order unscheduled; it must never silently reach manifests.
var explicitPin = dto with { Id = Guid.NewGuid(), RequestJson = PlanOrderDecisions.Set(json, firstOrder, "truck:TEST_TRUCK_2"), KeepAssignments = true };
var explicitPrepared = RoutingInput.Parse(PlanningRequest.Prepare(explicitPin));
Check(RoutingInput.Items(explicitPrepared["constraints"]?["combinations"]?["orderVehicle"]).Count() == 1, "explicit pin overrides previous KeepAssignments truck");
await store.Start(explicitPin, owner);
done = true;
var pinnedSession = Value(await store.Poll(explicitPin.Id, owner, false, default));
Check(PlanOrderDecisions.UnscheduledPins(explicitPin.RequestJson, pinnedSession.Result!).Contains(firstOrder), "wrong-truck result reports unsatisfied pin");
try { await store.Completed(explicitPin.Id, draftId, owner, default); throw new Exception("unsatisfied pin reached manifests"); }
catch (FormatException) { count++; }
var restoredPin = Value(await recovered.Poll(explicitPin.Id, owner, false, default, includeInputs: true));
Check(PlanOrderDecisions.Get(RoutingInput.Parse(restoredPin.RequestJson), firstOrder) == "truck:TEST_TRUCK_2", "session recovery retains explicit decisions");
Check(PlanOrderDecisions.UnscheduledPins(PlanOrderDecisions.Set(json, firstOrder, "truck:" + truck), pinnedSession.Result!).Count == 0, "satisfied pin permits manifest creation");
var unrelated = dto with { Id = Guid.NewGuid(), WorkspaceDraftId = Guid.NewGuid() };
await store.Start(unrelated, owner);
await store.ResetWorkspace(() => Task.FromResult((new WorkspaceResetResult(1, 1, 1), new[] { draftId })));
Check(Status(await store.Poll(explicitPin.Id, owner, false, default)) == 404, "reset removes sessions belonging to cleared drafts");
Check(Status(await store.Poll(unrelated.Id, owner, false, default)) == 200, "reset preserves sessions for other drafts");
var hotInput=RoutingInput.Parse(json);
var missingHot=RoutingInput.Text(RoutingInput.Orders(hotInput).First(o=>RoutingInput.Text(o["id"])!=firstOrder)["id"])!;
RoutingInput.ReportOrder(hotInput,missingHot)!["hot"]=true;
var hotDto=dto with {Id=Guid.NewGuid(),RequestJson=hotInput.ToJsonString(),KeepAssignments=false,PreviousResult=null};
await store.Start(hotDto,owner);
Check(RoutingInput.Orders(providerRequest!).Single(o=>RoutingInput.Text(o["id"])==missingHot)["properties"]?["insourcingRevenue"] is null,"Hot reaches the provider as a first-objective order");
Check(RoutingInput.Orders(providerRequest!).Single(o=>RoutingInput.Text(o["id"])==firstOrder)["properties"]?["insourcingRevenue"] is not null,"ordinary orders reach the provider with secondary priority when Hot exists");
var hotSession=Value(await store.Poll(hotDto.Id,owner,false,default));
Check(hotSession.Candidates.Single().MissingHotOrders.SequenceEqual([missingHot]),"session candidates expose infeasible or omitted Hot orders");
Check(Status(await store.Accept(hotDto.Id,hotSession.Candidates.Single().Id,owner,default))==409,"candidate acceptance rejects an omitted Hot order");
try{await store.Completed(hotDto.Id,draftId,owner,default);throw new Exception("Hot omission reached manifests");}catch(FormatException e)when(e.Message.Contains("Hot orders")){count++;}
var hotRecovery=Value(await recovered.Poll(hotDto.Id,owner,false,default,includeInputs:true));
Check(hotRecovery.Candidates.Single().MissingHotOrders.SequenceEqual([missingHot]),"Hot requirements survive session restart and reconnect");
hotInput["reporting"]!["orders"]![missingHot]!["hot"]=false;hotInput["reporting"]!["orders"]![firstOrder]!["hot"]=true;
var feasibleHot=hotDto with {Id=Guid.NewGuid(),RequestJson=hotInput.ToJsonString()};
await store.Start(feasibleHot,owner);var feasibleSession=Value(await store.Poll(feasibleHot.Id,owner,false,default));
Check(Status(await store.Accept(feasibleHot.Id,feasibleSession.Candidates.Single().Id,owner,default,(_,_,_)=>throw new FormatException("Hot changed after optimization")))==409,"acceptance invokes the current database flag check before accepting");
Check(Status(await store.Accept(feasibleHot.Id,feasibleSession.Candidates.Single().Id,owner,default))==200,"all Hot scheduled permits acceptance even with ordinary orders left off");
var appointmentInput=RoutingInput.Parse(json);
foreach(var order in RoutingInput.Orders(appointmentInput))
{
    var report=RoutingInput.ReportOrder(appointmentInput,RoutingInput.Text(order["id"])!)!;
    report.Remove("appointment");report.Remove("appointmentDetail");
}
RoutingInput.ReportOrder(appointmentInput,firstOrder)!["appointmentRequired"]=true;
var appointmentDto=dto with {Id=Guid.NewGuid(),RequestJson=appointmentInput.ToJsonString(),KeepAssignments=false,PreviousResult=null};
await store.Start(appointmentDto,owner);
Check(!RoutingInput.Orders(providerRequest!).Any(o=>RoutingInput.Text(o["id"])==firstOrder),"the real submit path excludes missing required appointments");
// This simulated provider deliberately returns that excluded order anyway.
var appointmentSession=Value(await store.Poll(appointmentDto.Id,owner,false,default));
Check(appointmentSession.Candidates.Single().MissingAppointments.Contains(firstOrder),"invalid provider schedules are marked as missing required appointments");
Check(Status(await store.Accept(appointmentDto.Id,appointmentSession.Candidates.Single().Id,owner,default))==409,"candidate acceptance rejects a provider bypass of appointment eligibility");
try{await store.Completed(appointmentDto.Id,draftId,owner,default);throw new Exception("Missing appointment reached manifests");}catch(FormatException e)when(e.Message.Contains("requires an appointment")){count++;}
var appointmentRecovery=Value(await recovered.Poll(appointmentDto.Id,owner,false,default,includeInputs:true));
Check(appointmentRecovery.Candidates.Single().MissingAppointments.Contains(firstOrder),"required appointment protection survives session recovery");

var closed=RoutingInput.Parse(json);
foreach(var order in RoutingInput.Orders(closed))
{
    var id=RoutingInput.Text(order["id"])!;
    RoutingInput.ReportOrder(closed,id)![DockHoursPlanning.SnapshotKey]=System.Text.Json.JsonSerializer.SerializeToNode(new DockHoursSnapshot("TEST","TEST",1,new DockHoursSchedule()));
}
var closedInput=dto with {Id=Guid.NewGuid(),RequestJson=closed.ToJsonString(),PreviousResult=null,KeepAssignments=false};
var beforeClosed=submits;
var closedSession=Value(await store.Start(closedInput,owner));
Check(closedSession.Status=="SUCCEEDED" && closedSession.Result!.Summary!.Scheduled==0 && closedSession.Result.DroppedOrders.Count==RoutingInput.Orders(closed).Count(),"all-closed dock selection completes locally with every order unassigned");
Check(submits==beforeClosed,"closed docks never submit an empty optimization job");
var closedRecovery=Value(await recovered.Poll(closedInput.Id,owner,false,default,includeInputs:true));
Check(closedRecovery.Warning is null && closedRecovery.Result!.DroppedOrders.Count==closedSession.Result!.DroppedOrders.Count,"closed-dock results survive reconnect without an unconfirmed-submission warning");
Check(Status(await store.Accept(closedInput.Id,closedSession.Candidates.Single().Id,owner,default))==200,"a local dock-hours result supports normal candidate acceptance");
RoutingInput.ReportOrder(closed,firstOrder)!["hot"]=true;
var hotClosedInput=closedInput with {Id=Guid.NewGuid(),RequestJson=closed.ToJsonString()};
var hotClosedSession=Value(await store.Start(hotClosedInput,owner));
Check(hotClosedSession.Candidates.Single().MissingHotOrders.Contains(firstOrder),"closed docks keep Hot visible as a blocking conflict");
Check(Status(await store.Accept(hotClosedInput.Id,hotClosedSession.Candidates.Single().Id,owner,default))==409,"Hot cannot bypass closed docks or be accepted as left off");
foreach(var order in RoutingInput.Orders(appointmentInput))RoutingInput.ReportOrder(appointmentInput,RoutingInput.Text(order["id"])!)!["appointmentRequired"]=true;
var allAppointmentDto=appointmentDto with {Id=Guid.NewGuid(),RequestJson=appointmentInput.ToJsonString()};var beforeAppointments=submits;
var allAppointmentSession=Value(await store.Start(allAppointmentDto,owner));
Check(allAppointmentSession.Status=="SUCCEEDED" && allAppointmentSession.Result!.Summary!.Scheduled==0 && allAppointmentSession.Result.DroppedOrders.All(o=>o.Reason.Contains("requires an appointment")),"all missing appointments finish locally with explicit left-off reasons");
Check(submits==beforeAppointments,"all missing appointments never submit an empty provider request");
Check(Status(await store.Accept(allAppointmentDto.Id,allAppointmentSession.Candidates.Single().Id,owner,default))==200,"ordinary orders awaiting appointments may remain unscheduled");
RoutingInput.ReportOrder(appointmentInput,firstOrder)!["hot"]=true;
var hotAppointmentDto=allAppointmentDto with {Id=Guid.NewGuid(),RequestJson=appointmentInput.ToJsonString()};var hotAppointmentSession=Value(await store.Start(hotAppointmentDto,owner));
Check(Status(await store.Accept(hotAppointmentDto.Id,hotAppointmentSession.Candidates.Single().Id,owner,default))==409,"Hot without its required appointment blocks plan acceptance");
roadMode = "north";
var northInput = dto with { Id = Guid.NewGuid() };
Check(Status(await store.Start(northInput,owner)) == 200, "mixed access plan submitted");
Check(RoutingInput.Orders(providerRequest!).Count() == 2 && !providerRequest!.ToJsonString().Contains(firstOrder),
    "restricted order omitted from solver, including quick update seed");
Check(providerRequest!["routes"]!.AsArray().Count == 0, "no empty route after removing a restricted seed");
roadMode = "connector";
Check(Status(await store.Start(dto with { Id = Guid.NewGuid() },owner)) == 200 &&
    RoutingInput.Orders(providerRequest!).Count() == 3, "an intermediate restriction alone does not block accessible orders");
roadMode = "all";
var beforeRoads = submits;
var roadsInput = dto with { Id = Guid.NewGuid() };
var roadsSession = Value(await store.Start(roadsInput,owner));
Check(roadsSession.Status == "SUCCEEDED" && roadsSession.Result!.Summary!.Unscheduled == 3 && submits == beforeRoads,
    "entirely restricted batch completes without submitting to OptiFlow");
Check(PlannerLeftOff.Read(json,roadsSession.Result!).All(o=>o.Reason.Contains("prohibited motor vehicle access") && o.Reason.Contains("USA_5_DELIVERY"))
    && roadsSession.Result!.RouteDetailWarning!.Contains("3 orders"), "road warning and profile survive the planner display");
roadMode = "fail";
var failedCheck = dto with { Id = Guid.NewGuid() };
Check(Status(await store.Start(failedCheck,owner)) == 502 && submits == beforeRoads, "failed road checks prevent submission");
roadMode = "clear";
Check(Status(await store.Start(failedCheck,owner)) == 200 && submits == beforeRoads+1, "retry after access failure is safe");
listener.Stop(); await loop;
Directory.Delete(directory, true);
Console.WriteLine($"{count} planning session checks passed.");

sealed class EnvironmentStub : IWebHostEnvironment
{
    public string ApplicationName { get; set; } = "checks";
    public string EnvironmentName { get; set; } = "Testing";
    public string ContentRootPath { get; set; } = Path.GetTempPath();
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    public string WebRootPath { get; set; } = "";
    public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
}
