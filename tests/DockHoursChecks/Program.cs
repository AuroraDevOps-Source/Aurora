using System.Text.Json;
using System.Text.Json.Nodes;
using Aurora.Contracts;
using Aurora.Modules.Routing.Optimization;

var count=0;
void Check(bool ok,string name){if(!ok)throw new Exception(name);count++;Console.WriteLine("PASS "+name);}
void Reject(Action action,string name){try{action();throw new Exception("Accepted: "+name);}catch(FormatException){Check(true,name);}}
DockHoursSchedule Week()=>new(){Week=Enumerable.Range(0,7).Select(d=>new DockDay{Day=(DayOfWeek)d,Windows=d is >=1 and <=5?[new(){Open="08:00",Close="12:00"},new(){Open="13:00",Close="16:00"}]:[]}).ToList()};
JsonObject Input(DockHoursSchedule? schedule,string day="2026-12-07",int duration=1800)
{
    var root=RoutingInput.Parse("""
        {"locations":[{"id":"DEPOT","latitude":40,"longitude":-80},{"id":"L1","latitude":40.1,"longitude":-80.1},{"id":"L2","latitude":40.1,"longitude":-80.1}],
        "depots":[{"id":"DEPOT","locationId":"DEPOT"}],"vehicles":[{"id":"T1","start":{"locationId":"DEPOT"},"end":{"locationId":"DEPOT"}}],
        "orders":{"deliveries":[{"id":"D1","delivery":{"locationId":"L1","duration":1800}},{"id":"D2","delivery":{"locationId":"L2","duration":1800}}]},
        "reporting":{"orders":{"D1":{"customerCode":"C1","shipToName":"Dock consignee","address1":"123 Main St","address2":"Suite 1","city":"Pittsburgh","state":"PA","postalCode":"15222","country":"US"},"D2":{"shipToName":"Unrestricted consignee"}}}}
        """);
    root["vehicles"]![0]!["start"]!["earliestStartTime"]=day+"T06:00:00-05:00";root["vehicles"]![0]!["end"]!["latestEndTime"]=day+"T18:00:00-05:00";
    root["orders"]!["deliveries"]![0]!["delivery"]!["duration"]=duration;
    if(schedule is not null)root["reporting"]!["orders"]!["D1"]![DockHoursPlanning.SnapshotKey]=JsonSerializer.SerializeToNode(new DockHoursSnapshot("C1",DockHoursPlanning.Address(RoutingInput.ReportOrder(root,"D1")!).Key,1,schedule));
    return root;
}
JsonObject Prepare(JsonObject root)=>RoutingInput.Parse(RoutingInput.Prepare(root.ToJsonString()));
JsonObject[] Slots(JsonObject root,string id="D1")
{
    var task=RoutingInput.CustomerTask(RoutingInput.Orders(root).Single(o=>RoutingInput.Text(o["id"])==id))!;
    return RoutingInput.Items(RoutingInput.Items(root["locations"]).Single(l=>RoutingInput.Text(l["id"])==RoutingInput.Text(task["locationId"]))["stopProperties"]?["timeSlots"]).ToArray();
}
var withSetup=Input(Week());
withSetup["locations"]![1]!["stopProperties"]=new JsonObject{["preparationDuration"]=1200};
Check(RoutingInput.Time(Slots(Prepare(withSetup))[0]["latestStart"])!.Value.TimeOfDay==new TimeSpan(11,10,0),"shared setup counts toward dock closing time");
var unrestricted=Prepare(Input(null));
Check(Slots(unrestricted).Length==0,"missing schedules leave deliveries unrestricted");
var monday=Prepare(Input(Week()));var slots=Slots(monday);
Check(slots.Length==2,"split receiving hours preserve the lunch closure");
Check(RoutingInput.Time(slots[0]["earliestStart"])!.Value.Hour==8 && RoutingInput.Time(slots[0]["latestStart"])!.Value.TimeOfDay==new TimeSpan(11,30,0),"30-minute unloading must start by 11:30 before noon closing");
Check(RoutingInput.Time(slots[1]["latestEnd"])!.Value.Hour==16,"closing time is enforced as latest completion");
Check(Slots(monday,"D2").Length==0,"orders at the same coordinates do not inherit another order's hours");
Check(RoutingInput.Describe(monday,"D1")!.DockHours is {Windows.Count:2,Issue:null},"applicable dock hours are available to preview and result displays");
Check(JsonNode.DeepEquals(monday,Prepare(monday)),"preparing twice is idempotent");

var together=Input(Week());
together["reporting"]!["orders"]!["D2"]=together["reporting"]!["orders"]!["D1"]!.DeepClone();
foreach(var id in new[]{"D1","D2"})
{
    RoutingInput.ReportOrder(together,id)!["destinationKey"]="C1-SAME-DOCK";
    RoutingInput.ReportOrder(together,id)!["keepTogether"]=true;
}
together["orders"]!["deliveries"]![1]!["delivery"]!["duration"]=3600;
var grouped=RoutingInput.Parse(PlanningRequest.Prepare(new(Guid.NewGuid(),"together.json",together.ToJsonString(),null,10)));
var groupedIds=RoutingInput.Orders(grouped).Select(o=>RoutingInput.Text(RoutingInput.CustomerTask(o)!["locationId"])!).Distinct().ToArray();
Check(groupedIds.Length==1 && RoutingInput.Items(grouped["locations"]).Single(l=>RoutingInput.Text(l["id"])==groupedIds[0])["stopProperties"]?["taskAggregation"]?.GetValue<string>()=="REQUIRED","different unloading times preserve Keep Deliveries Together with dock hours");
Check(RoutingInput.Time(Slots(grouped)[0]["latestStart"])!.Value.TimeOfDay==new TimeSpan(10,30,0),"a shared dock visit reserves the combined 90-minute unloading time");
Check(JsonNode.DeepEquals(grouped,RoutingInput.Parse(CustomerPlanningRequest.GroupLocations(RoutingInput.Prepare(grouped.ToJsonString())))),"grouped dock requests remain stable when prepared again");
var narrow=(JsonObject)together.DeepClone();
foreach(var id in new[]{"D1","D2"})
{
    var hours=Week();hours.Week.Single(d=>d.Day==DayOfWeek.Monday).Windows=[new(){Open="08:00",Close="09:00"}];
    RoutingInput.ReportOrder(narrow,id)![DockHoursPlanning.SnapshotKey]=JsonSerializer.SerializeToNode(new DockHoursSnapshot("C1","same-address",1,hours));
}
var blockedGroup=Prepare(narrow);
Check(RoutingInput.Orders(blockedGroup).All(o=>DockHoursPlanning.Issue(blockedGroup,RoutingInput.Text(o["id"])!) is not null),"a window too short for the combined visit blocks the whole mandatory group");
var separate=(JsonObject)together.DeepClone();RoutingInput.ReportOrder(separate,"D2")!["destinationKey"]="OTHER-DOCK";
Check(RoutingInput.Time(Slots(Prepare(separate))[0]["latestStart"])!.Value.TimeOfDay==new TimeSpan(11,30,0),"different destinations do not share unloading duration");
var requiredGroup=(JsonObject)together.DeepClone();RoutingInput.ReportOrder(requiredGroup,"D2")!["appointmentRequired"]=true;
Check(RoutingInput.Time(Slots(Prepare(requiredGroup))[0]["latestStart"])!.Value.TimeOfDay==new TimeSpan(11,30,0),"orders blocked by missing appointments do not consume another delivery's receiving window");

var saturday=Prepare(Input(Week(),"2026-12-12"));
Check(DockHoursPlanning.Issue(saturday,"D1")!.Contains("closed"),"closed days leave a clear scheduling reason");
var sent=RoutingInput.Parse(ManifestReportExtractor.RemoveReportingSidecar(saturday.ToJsonString()));
Check(RoutingInput.Orders(sent).Select(o=>RoutingInput.Text(o["id"])).SequenceEqual(["D2"]) && sent["reporting"] is null,"closed deliveries are excluded from the provider request while other orders remain");
var raw="""{"status":"SUCCEEDED","routes":[],"metrics":{"numberOfScheduledOrders":0,"numberOfUnscheduledOrders":1},"unscheduledOrders":[{"id":"D2","schedulability":"UNSCHEDULED"}]}""";
var summary=OptimizationService.Describe("dock.json",saturday.ToJsonString(),new("fixture","SUCCEEDED",new(200,"OK",raw),TimeSpan.Zero));
Check(summary.SummaryError is null && summary.Summary is {Orders:2,Unscheduled:2} && summary.DroppedOrders.Count==2,"closed orders are restored to complete result totals and unassigned rows");
Check(summary.DroppedOrders.Single(p=>p.OrderId=="D1").Reason.Contains("Dock closed") && summary.RawResponse==raw,"dock reasons stay readable and raw provider responses stay unchanged");
saturday["orders"]!["deliveries"]!.AsArray().RemoveAt(1);
Check(DockHoursPlanning.AllBlocked(saturday.ToJsonString()),"all-closed selections are recognized without a provider request");
var empty=OptimizationService.Describe("dock.json",saturday.ToJsonString(),DockHoursResult.EmptyRun());
Check(empty.SummaryError is null && empty.Summary is {Scheduled:0,Unscheduled:1} && empty.DroppedOrders.Count==1,"all-closed selections produce a valid zero-route result");

var holiday=Week();holiday.Exceptions.Add(new(){Date=new(2026,12,7)});
Check(DockHoursPlanning.Issue(Prepare(Input(holiday)),"D1") is not null,"holiday closures override weekly receiving hours");
holiday.Exceptions[0].Windows=[new(){Open="10:00",Close="11:00"}];
Check(Slots(Prepare(Input(holiday))).Single()["earliestStart"]!.GetValue<string>().Contains("T10:00"),"special-date hours replace the regular day");
var appt=Input(Week());appt["reporting"]!["orders"]!["D1"]!["appointment"]=new JsonObject{["blockBegin"]="2026-12-07T09:00:00-05:00",["blockEnd"]="2026-12-07T10:00:00-05:00",["confirmed"]=true};
Check(Slots(Prepare(appt)).Single()["latestStart"]!.GetValue<string>().Contains("T10:00"),"confirmed appointments intersect dock hours");
appt["reporting"]!["orders"]!["D1"]!["appointment"]!["blockBegin"]="2026-12-07T12:00:00-05:00";appt["reporting"]!["orders"]!["D1"]!["appointment"]!["blockEnd"]="2026-12-07T12:30:00-05:00";
Check(DockHoursPlanning.Issue(Prepare(appt),"D1")!.Contains("appointment"),"appointment conflicts leave the order unassigned instead of blocking other orders");
appt["reporting"]!["orders"]!["D1"]!["appointment"]!["confirmed"]=false;
Check(Slots(Prepare(appt)).Length==2,"unconfirmed appointments do not override dock hours");
Check(DockHoursPlanning.Issue(Prepare(Input(Week(),duration:5*3600)),"D1")!.Contains("unloading"),"service too long for any window is left unassigned");

var restricted=Input(Week());restricted["locations"]![1]!["stopProperties"]=new JsonObject{["timeSlots"]=new JsonArray(new JsonObject{["id"]="ORIGINAL",["earliestStart"]="2026-12-07T09:00:00-05:00",["latestStart"]="2026-12-07T11:00:00-05:00",["latestEnd"]="2026-12-07T11:45:00-05:00",["preparationDuration"]=900})};
var intersection=Slots(Prepare(restricted)).Single();
Check(RoutingInput.Time(intersection["earliestStart"])!.Value.Hour==9 && RoutingInput.Time(intersection["latestEnd"])!.Value.TimeOfDay==new TimeSpan(11,45,0) && intersection["preparationDuration"]!.GetValue<int>()==900,"existing location restrictions and setup duration survive intersection");
var changed=Prepare(Input(Week(),"2026-12-12"));changed["vehicles"]![0]!["start"]!["earliestStartTime"]="2026-12-07T06:00:00-05:00";changed["vehicles"]![0]!["end"]!["latestEndTime"]="2026-12-07T18:00:00-05:00";
Check(Slots(Prepare(changed)).Length==2 && DockHoursPlanning.Issue(Prepare(changed),"D1") is null,"changing route dates rebuilds availability without retaining a stale closed-day exclusion");
var overnight=new DockHoursSchedule();overnight.Week.Single(d=>d.Day==DayOfWeek.Monday).Windows=[new(){Open="22:00",Close="24:00"}];overnight.Week.Single(d=>d.Day==DayOfWeek.Tuesday).Windows=[new(){Open="00:00",Close="06:00"}];
Check(overnight.Expand(DateTimeOffset.Parse("2026-12-07T20:00:00-05:00"),DateTimeOffset.Parse("2026-12-08T08:00:00-05:00")).Single() is {} night && night.LatestEnd-night.EarliestStart==TimeSpan.FromHours(8),"adjacent midnight windows allow continuous overnight unloading");
var daylight=Week();daylight.Week.Single(d=>d.Day==DayOfWeek.Sunday).Windows=[new(){Open="01:00",Close="04:00"}];
var spring=daylight.Expand(DateTimeOffset.Parse("2026-03-08T00:00:00-05:00"),DateTimeOffset.Parse("2026-03-08T23:00:00-04:00")).Single();
Check(spring.LatestEnd-spring.EarliestStart==TimeSpan.FromHours(2) && spring.LatestEnd!.Value.Offset==TimeSpan.FromHours(-4),"spring daylight-saving change uses real elapsed unloading time");
var fall=daylight.Expand(DateTimeOffset.Parse("2026-11-01T00:00:00-04:00"),DateTimeOffset.Parse("2026-11-01T23:00:00-05:00")).Single();
Check(fall.EarliestStart!.Value.Offset==TimeSpan.FromHours(-5),"repeated opening times use the conservative later occurrence");
daylight.TimeZoneId="America/Los_Angeles";
Check(Slots(Prepare(Input(daylight)))[0]["earliestStart"]!.GetValue<string>().EndsWith("-08:00"),"dock time zone is independent of the route's departure zone");

var invalid=Week();invalid.TimeZoneId="bad zone";Reject(invalid.Validate,"unknown time zone is rejected");
invalid=Week();invalid.Week[1].Windows[0].Close="08:00";Reject(invalid.Validate,"zero-length windows are rejected");
invalid=Week();invalid.Week[1].Windows[1].Open="11:00";Reject(invalid.Validate,"overlapping windows are rejected");
invalid=Week();invalid.Week[1].Windows[0].Open="25:00";Reject(invalid.Validate,"invalid clock values are rejected");
invalid=Week();invalid.Exceptions=[new(){Date=new(2026,12,7)},new(){Date=new(2026,12,7)}];Reject(invalid.Validate,"duplicate special dates are rejected");
invalid=Week();invalid.Week[0].Day=DayOfWeek.Monday;Reject(invalid.Validate,"duplicate weekdays are rejected");
var address=DockHoursPlanning.Address(RoutingInput.ReportOrder(Input(null),"D1")!);
var upper=JsonSerializer.Deserialize<DockAddress>(JsonSerializer.Serialize(address))!;upper.Address="  123   MAIN ST ";
Check(address.Key==upper.Key,"address matching ignores case and repeated whitespace");upper.Address2="Suite 2";
Check(address.Key!=upper.Key,"different delivery suites retain separate schedules");
var duplicate=new CustomerDockHours{Locations=[new(){Address=address,Schedule=Week()},new(){Address=address,Schedule=Week()}]};Reject(duplicate.Validate,"duplicate delivery-location schedules are rejected");
var multi=Input(Week(),"2026-12-11");multi["vehicles"]![0]!["end"]!["latestEndTime"]="2026-12-14T18:00:00-05:00";
Check(Slots(Prepare(multi)).Length==4,"multi-day plans include Friday and Monday windows while skipping a closed weekend");
var pinInput=Input(Week(),"2026-12-12");var pinned=PlanningRequest.Prepare(new(Guid.NewGuid(),"dock.json",PlanOrderDecisions.Set(pinInput.ToJsonString(),"D1","truck:T1"),null,10,false));
var pinSent=RoutingInput.Parse(ManifestReportExtractor.RemoveReportingSidecar(pinned));
Check(RoutingInput.Orders(pinSent).Count()==1 && !RoutingInput.Items(pinSent["constraints"]?["combinations"]?["orderVehicle"]).Any(),"manual pinning cannot route a closed-dock order or leave a dangling provider constraint");
var previous="""{"status":"SUCCEEDED","routes":[{"vehicleId":"T1","stops":[{"locationId":"L1","appointments":[{"tasks":[{"orderId":"D1","type":"DELIVERY"}]}]}]}]}""";
var quick=RoutingInput.Parse(QuickUpdate.Prepare(RoutingInput.Prepare(pinInput.ToJsonString()),previous));
Check(!RoutingInput.Items(quick["routes"]).Any(),"quick updates do not seed an old visit to a now-closed dock");
Console.WriteLine($"{count} dock-hour rule checks passed.");
await DatabaseChecks.Run(Check,Input,Week);
Console.WriteLine($"{count} total dock-hour checks passed.");
