using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Aurora.Contracts;

public sealed partial class PreviewHttp
{
    private static readonly Guid LargePlanId = Guid.Parse("eeeeeeee-eeee-eeee-eeee-eeeeeeeeee02");

    private async Task<HttpResponseMessage?> LargePlanPreview(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == "/api/v1/routing/road-route")
        {
            var road = (await request.Content!.ReadFromJsonAsync<RoadRouteRequestDto>(ct))!;
            var point = road.Points[1];
            var restricted = Math.Abs(point.Latitude - 39.1) < .000001 && Math.Abs(point.Longitude + 94.58) < .000001;
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new RoadRouteDto(road.Points,
                [new("Continue to the next stop", point.Latitude, point.Longitude)])
                { Violated = restricted, Restrictions = restricted ? [new("Road access prohibited for this vehicle", point.Latitude, point.Longitude, [point, road.Points[2]])] : [] }) };
        }
        if (request.Method != HttpMethod.Get || request.RequestUri!.AbsolutePath != $"/api/v1/aurora/drafts/{LargePlanId}") return null;
        var root = RoutingInput.Parse(await File.ReadAllTextAsync("../../src/Aurora.Client/wwwroot/samples/appointment-test.json", ct));
        root["orders"]!["deliveries"] = new JsonArray();
        root["locations"] = new JsonArray(root["locations"]![0]!.DeepClone());
        root["reporting"]!["orders"] = new JsonObject();
        for (var i = 0; i < 250; i++)
        {
            var id = $"LARGE-{i + 1:000}";
            var (lat, lon) = LargeCoordinates(i);
            root["locations"]!.AsArray().Add(new JsonObject { ["id"] = id, ["latitude"] = lat, ["longitude"] = lon });
            root["orders"]!["deliveries"]!.AsArray().Add(new JsonObject { ["id"] = id, ["delivery"] = new JsonObject { ["locationId"] = id, ["duration"] = 300 } });
            root["reporting"]!["orders"]![id] = new JsonObject { ["shipToName"] = $"Synthetic customer {i + 1}", ["weight"] = 100, ["cubes"] = 10, ["nativeOrderId"] = 90001 + i };
        }
        EquipmentTypeTemplate[] types = [new() { Code = "PICKUP", Description = "Pickup truck", Payload = 2500, Cubes = 100, PerMile = 1.25m, RoutingProfile = "USA_1_PICKUP" }, ..equipmentTypes];
        var json = TypeFleetPlanning.Build(root.ToJsonString(), new([], []) { PlanningTypes = types.Select(TypeFleetPlanning.FromTemplate).ToArray() });
        return new(HttpStatusCode.OK) { Content = JsonContent.Create(new OrderDraftDto(LargePlanId, SourceId, "Large review preview · 250 orders · 750 route slots", json, false)) };
    }

    private static (double Lat, double Lon) LargeCoordinates(int i) => (39.10 + (i / 25) * .005, -94.58 + (i % 25) * .003);

    private static RouteSummaryDto[] LargePlanRoutes(IEnumerable<string> orderIds, JsonObject root)
    {
        var vehicleIds = RoutingInput.Items(root["vehicles"]).Where(v => RoutingInput.Text(root["reporting"]?["vehicles"]?[RoutingInput.Text(v["id"])!]?["equipmentType"]) == "26 BOX")
            .Select(v => RoutingInput.Text(v["id"])!).Take(7).ToArray();
        var groups = orderIds.OrderBy(id => id).Select((id, i) => (id, i)).GroupBy(x => x.i % 7);
        var template = PreviewManifestRoute();
        return groups.Select(group =>
        {
            var pros = group.Select((x, stop) =>
            {
                var (lat, lon) = LargeCoordinates(x.i);
                return template.Pros[0] with { ProNumber = x.id, StopNumber = stop + 1, ShipToName = $"Synthetic customer {x.i + 1}", Latitude = lat, Longitude = lon };
            }).ToArray();
            return template with { Vehicle = vehicleIds[group.Key], LoadUtilization = .6, TimeUtilization = .5,
                Orders = pros.Length, Stops = pros.Length, ManifestStops = pros.Length, Pros = pros,
                Units = pros.Sum(p => p.Units), Weight = pros.Sum(p => p.Weight), Cubes = pros.Sum(p => p.Cubes),
                RouteStops = [template.RouteStops[0], ..pros.Select(p => new RouteStopDto(p.ProNumber, p.Latitude!.Value, p.Longitude!.Value, null, null, false, [p.ProNumber])), template.RouteStops[^1]] };
        }).ToArray();
    }
}
