using System.Text.Json;
using System.Text.Json.Nodes;
using Aurora.Contracts;

var input = RoutingInput.Parse("""
{"locations":[{"id":"DEPOT","latitude":40,"longitude":-80},{"id":"L1","latitude":40.1,"longitude":-80.1},{"id":"L2","latitude":40.1,"longitude":-80.1}],
"depots":[{"id":"DEPOT","locationId":"DEPOT"}],
"vehicles":[{"id":"T1","start":{"locationId":"DEPOT","earliestStartTime":"2026-12-07T06:00:00-05:00"},"end":{"locationId":"DEPOT","latestEndTime":"2026-12-07T18:00:00-05:00"}}],
"orders":{"deliveries":[{"id":"D1","delivery":{"locationId":"L1","duration":1800}},{"id":"D2","delivery":{"locationId":"L2","duration":3600}}]},
"reporting":{"orders":{"D1":{"customerCode":"C1","destinationKey":"SAME-DOCK","keepTogether":true},"D2":{"customerCode":"C1","destinationKey":"SAME-DOCK","keepTogether":true}}}}
""");
string[] LocationIds(string json) => RoutingInput.Orders(RoutingInput.Parse(CustomerPlanningRequest.GroupLocations(RoutingInput.Prepare(json)))).Select(o => RoutingInput.Text(RoutingInput.CustomerTask(o)!["locationId"])!).ToArray();
var withoutDock = LocationIds(input.ToJsonString());
var schedule = new DockHoursSchedule();
schedule.Week.Single(d => d.Day == DayOfWeek.Monday).Windows.Add(new() { Open = "08:00", Close = "17:00" });
foreach (var id in new[] { "D1", "D2" })
    RoutingInput.ReportOrder(input, id)![DockHoursPlanning.SnapshotKey] = JsonSerializer.SerializeToNode(new DockHoursSnapshot("C1", "same-address", 1, schedule));
var withDock = LocationIds(input.ToJsonString());
Console.WriteLine($"Without dock hours: {withoutDock.Distinct().Count()} customer location(s), IDs={string.Join(",", withoutDock)}");
Console.WriteLine($"With identical dock hours: {withDock.Distinct().Count()} customer location(s), IDs={string.Join(",", withDock)}");
if (withoutDock.Distinct().Count() != 1 || withDock.Distinct().Count() != 2) throw new Exception("Unexpected grouping result");
Console.WriteLine("REPRODUCED: different unloading durations split a Keep Deliveries Together group when dock hours are added.");
