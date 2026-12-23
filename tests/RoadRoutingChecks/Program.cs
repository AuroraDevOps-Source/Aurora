using Aurora.Api.Features.Routing;
using Aurora.Contracts;
using Aurora.Modules.Routing.Optimization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using System.Net;
using System.Text.Json;

var settings = Options.Create(new PtvSettings { ApiKey = "test-key" });
var handler = new FakeRouting();
var factory = new FakeFactory(handler);
var request = new RoadRouteRequestDto([new(39, -94), new(40, -95)], "USA_5_DELIVERY");
var checks = 0;
void Check(bool pass, string name) { if (!pass) throw new Exception(name); checks++; }
async Task<IResult> Run(RoadRouteRequestDto value) => await RoadRoutingEndpoint.Calculate(value, settings, factory, default);
var result = await Run(request);
Check(((IStatusCodeHttpResult)result).StatusCode == 200, "success");
var road = (RoadRouteDto)((IValueHttpResult)result).Value!;
Check(road.Points[0] == new RoadPointDto(39, -94), "GeoJSON longitude/latitude conversion");
Check(road.Directions.Single().Description == "Turn right", "maneuver instruction");
Check(handler.Urls[0].Contains("profile=USA_5_DELIVERY") && handler.Urls[0].Contains("MANEUVER_EVENTS"), "profile and instructions requested");
Check(handler.Urls[0].Contains("VIOLATION_EVENTS_POLYLINE") && handler.Urls[0].Contains("options[polylineFormat]=GEO_JSON"), "restrictions and their geometry requested");
Check(handler.Urls[0].Contains("WAYPOINT_EVENTS"), "waypoints requested for identifying affected legs");
Check(!road.Violated && road.Restrictions.Count == 0, "unrestricted route has no warnings");
Check(handler.Urls[0].IndexOf("39%2C-94", StringComparison.Ordinal) < handler.Urls[0].IndexOf("40%2C-95", StringComparison.Ordinal), "stop order retained");
result = await Run(request with { Points = [new(91, 0), new(40, -95)] });
Check(((IStatusCodeHttpResult)result).StatusCode == 400 && handler.Urls.Count == 1, "invalid coordinates rejected before provider call");
handler.Violated = true;
result = await Run(request);
Check(((IStatusCodeHttpResult)result).StatusCode == 200, "restricted route remains available for review");
road = (RoadRouteDto)((IValueHttpResult)result).Value!;
Check(road.Violated && road.Points.Count == 2 && road.Directions.Count == 1, "violation flag preserved with route geometry and maneuvers");
Check(road.Restrictions.Count == 0, "flag without locations still reaches the client");
handler.ExtraEvents = """
,{"latitude":39.2,"longitude":-94.2,"violation":{"type":"PROHIBITED","accessType":"ENTER","polyline":"{\"type\":\"LineString\",\"coordinates\":[[-94.2,39.2],[-94.3,39.3]]}"}}
,{"latitude":39.3,"longitude":-94.3,"violation":{"type":"PROHIBITED","accessType":"EXIT"}}
,{"latitude":39.4,"longitude":-94.4,"violation":{"type":"RESTRICTED_ACCESS","accessType":"PASS"}}
""";
result = await Run(request);
road = (RoadRouteDto)((IValueHttpResult)result).Value!;
Check(road.Restrictions.Count == 2, "entry and barrier warnings retained without repeating exit");
Check(road.Restrictions[0].Points.SequenceEqual(new[] {new RoadPointDto(39.2,-94.2),new RoadPointDto(39.3,-94.3)}), "restricted segment geometry uses latitude longitude");
Check(road.Restrictions[0].Description.Contains("prohibited") && road.Restrictions[1].Description.Contains("gate"), "actionable restriction descriptions");
Check(road.Restrictions[1].Points.Count == 0 && road.Restrictions[1].Latitude == 39.4, "point restriction retains its location");
handler.Urls.Clear();
result = await Run(request with { Points = Enumerable.Range(0, 41).Select(i => new RoadPointDto(39 + i * .01, -94)).ToList() });
road = (RoadRouteDto)((IValueHttpResult)result).Value!;
Check(handler.Urls.Count == 3 && road.Points.Count == 6 && road.Directions.Count == 3, "a restriction does not discard the remaining chunks");
Check(road.Violated && road.Restrictions.Count == 2, "warnings survive and deduplicate across chunks");
Check(handler.Urls.All(url=>url.Contains("profile=USA_5_DELIVERY") && !url.Contains("ignore")), "restrictions never change the equipment type profile or bypass access limits");
Check(road.Restrictions.All(r=>r.FromWaypointIndex is null), "no leg is guessed when waypoint events are absent");
handler.ExtraEvents = """
,{"waypoint":{"index":0}}
,{"latitude":39.2,"longitude":-94.2,"violation":{"type":"VEHICLE_PROPERTY","temporary":true,"timeDomain":"test","violatedVehicleProperties":[{"property":"HEIGHT","limit":340},{"property":"WEIGHT","limit":4500},{"property":"TRAILER","value":"FULL_TRAILER"}]}}
,{"waypoint":{"index":1}}
,{"latitude":39.3,"longitude":-94.3,"violation":{"type":"SCHEDULE","scheduleViolationTypes":["MAX_DRIVING_TIME"]}}
""";
result = await Run(request with { Points = Enumerable.Range(0, 22).Select(i => new RoadPointDto(39 + i * .01, -94)).ToList() });
road = (RoadRouteDto)((IValueHttpResult)result).Value!;
Check(road.Restrictions.Select(r=>r.FromWaypointIndex).SequenceEqual(new int?[]{0,1,19,20}),"restriction legs retain their absolute position across chunks and repeat visits");
var details=road.Restrictions[0].Description;
Check(details.Contains("340 cm") && details.Contains("4500 kg") && details.Contains("FULL_TRAILER"),"vehicle restrictions retain property limits, units and values");
Check(details.Contains("Temporary") && details.Contains("access hours"),"temporary and time-dependent restrictions are identified");
Check(road.Restrictions[1].Description.Contains("max driving time"),"schedule reason is visible");
handler.Violated = false;
handler.ExtraEvents = ",{\"latitude\":39.4,\"longitude\":-94.4,\"violation\":{\"type\":\"FUTURE_TYPE\"}}";
result = await Run(request);
road = (RoadRouteDto)((IValueHttpResult)result).Value!;
Check(road.Violated && road.Restrictions.Single().Description == "Road restriction reported by PTV", "unknown violation types still produce a warning");
handler.ExtraEvents = "";
handler.Fail = true;
result = await Run(request);
Check(((IStatusCodeHttpResult)result).StatusCode == 502, "provider failure is actionable");
handler.Fail = false;
handler.Urls.Clear();
result = await Run(request with { Points = Enumerable.Range(0, 21).Select(i => new RoadPointDto(39 + i * .01, -94)).ToList() });
Check(((IStatusCodeHttpResult)result).StatusCode == 200 && handler.Urls.Count == 2, "long routes split into bounded chunks");
Check(handler.Urls.All(url => url.Contains("39.19%2C-94")), "chunk boundary overlaps without losing a leg");
handler.Fail=false;
await Run(request with {GvwrLb=26000});
Check(handler.Urls.Last().Contains("vehicle[totalPermittedWeight]=11794"),"GVWR passed to road directions");
var mixed=System.Text.Json.Nodes.JsonNode.Parse("""
{"vehicles":[{"id":"light"},{"id":"heavy"}],"orders":{"deliveries":[{"id":"one","properties":{"categories":["existing"]}}]},"reporting":{"roadAccessAllowed":{"one":["light"]}}}
""")!.AsObject();
RoadAccess.ApplyVehicleRestrictions(mixed);
Check(mixed["vehicles"]![0]!["categories"]![0]!.ToString()==mixed["orders"]!["deliveries"]![0]!["properties"]!["categories"]![1]!.ToString()
    && mixed["vehicles"]![1]!["categories"] is null && mixed["constraints"]!["combinations"]!["orderVehicle"]!.AsArray().Count==1,"mixed fleet retains accessible vehicle only");
Console.WriteLine($"{checks} road routing checks passed.");

sealed class FakeFactory(FakeRouting handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
}
sealed class FakeRouting : HttpMessageHandler
{
    public List<string> Urls { get; } = [];
    public bool Violated { get; set; }
    public bool Fail { get; set; }
    public string ExtraEvents { get; set; } = "";
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Urls.Add(request.RequestUri!.AbsoluteUri);
        return Task.FromResult(new HttpResponseMessage(Fail ? HttpStatusCode.Forbidden : HttpStatusCode.OK)
        {
            Content = new StringContent("{\"violated\":" + JsonSerializer.Serialize(Violated) + """
            ,"polyline":"{\"type\":\"LineString\",\"coordinates\":[[-94,39],[-95,40]]}","events":[{"latitude":39,"longitude":-94,"maneuver":{"description":"Turn right"}}
            """ + ExtraEvents + "]}")
        });
    }
}
