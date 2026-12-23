using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aurora.Contracts;

namespace Aurora.Modules.Routing.Optimization;

/// <summary>Screen customer access before submitting to OptiFlow. Preview still checks the actual route sequence.</summary>
public static class RoadAccess
{
    private readonly record struct Point(double Latitude, double Longitude)
    {
        public string Waypoint => Uri.EscapeDataString(FormattableString.Invariant($"{Latitude},{Longitude};includeLastMeters"));
    }

    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5), MaxConnectionsPerServer = 8
    });

    public static async Task<string> CheckAsync(string json, PtvSettings settings, CancellationToken ct)
    {
        var root = RoutingInput.Parse(json);
        root["reporting"] ??= new JsonObject();
        var report = root["reporting"]!.AsObject();
        report.Remove("roadAccessIssues");
        report.Remove("roadAccessAllowed");
        var locations = RoutingInput.Items(root["locations"]).ToDictionary(l => RoutingInput.Text(l["id"])!);
        Point Resolve(JsonNode? id)
        {
            if (!locations.TryGetValue(RoutingInput.Text(id) ?? "", out var location)
                || location["latitude"]?.GetValue<double>() is not double lat || Math.Abs(lat) > 90
                || location["longitude"]?.GetValue<double>() is not double lon || Math.Abs(lon) > 180)
                throw new FormatException("Road access checks require a valid terminal and stop coordinates.");
            return new(lat, lon);
        }
        var orders = RoutingInput.Orders(root)
            .Where(o => PlanningEligibility.Issue(root, RoutingInput.Text(o["id"])!) is null)
            .ToLookup(o => Resolve(RoutingInput.CustomerTask(o)?["locationId"]), o => RoutingInput.Text(o["id"])!);
        if (orders.Count == 0) return root.ToJsonString();

        var vehicles = RoutingInput.Items(root["vehicles"]).ToArray();
        var profiles = vehicles.GroupBy(v => (Profile: RoutingInput.Text(v["routing"]?["profile"]),
            Rating: report["vehicles"]?[RoutingInput.Text(v["id"])!]?["gvwrLb"]?.GetValue<int>())).ToArray();
        if (profiles.Length == 0 || profiles.Any(p=>string.IsNullOrWhiteSpace(p.Key.Profile)))
            throw new FormatException("Choose a routing profile for each vehicle to check road access.");
        var depot = Resolve(RoutingInput.Items(root["depots"]).FirstOrDefault()?["locationId"] ?? vehicles[0]["start"]?["locationId"]);
        var points = orders.Select(g => g.Key).Where(p => p != depot).OrderBy(p => p.Latitude).ThenBy(p => p.Longitude).ToArray();
        var options = new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct };
        var issues = new JsonObject();
        var allowed = new JsonObject();
        foreach (var group in profiles)
        {
            var (profile,rating)=group.Key;
            // A restriction on a connecting road alone is not evidence against either customer.
            // Retest both endpoints of flagged legs as independent round trips.
            var suspects = new ConcurrentDictionary<Point, byte>();
            var blocked = new ConcurrentDictionary<Point, string>();
            await Parallel.ForEachAsync(points.Chunk(18), options, async (batch, token) =>
            {
                var result = await Probe(settings, profile!, rating, depot, batch, token);
                if (result is null) return;
                if (batch.Length == 1) blocked[batch[0]] = result.Value.Reason;
                else foreach (var point in result.Value.Suspects) suspects.TryAdd(point, 0);
            });
            await Parallel.ForEachAsync(suspects.Keys, options, async (point, token) =>
            {
                var result = await Probe(settings, profile!, rating, depot, [point], token);
                if (result is not null) blocked[point] = result.Value.Reason;
            });
            foreach(var point in points.Where(p=>!blocked.ContainsKey(p)))
                foreach(var id in orders[point])
                {
                    allowed[id]??=new JsonArray();
                    foreach(var vehicle in group)allowed[id]!.AsArray().Add(RoutingInput.Text(vehicle["id"]));
                }
            foreach (var (point, reason) in blocked)
                foreach (var id in orders[point])
                    issues[id] ??= $"Restricted road access ({profile}). PTV reported {reason} on the way to or from this stop. Check the pin and entrance before re-optimizing.";
        }
        foreach(var id in allowed.Select(pair=>pair.Key).ToArray())
        {
            if(!issues.Remove(id))allowed.Remove(id);
        }
        if(allowed.Count>0)report["roadAccessAllowed"]=allowed;
        if (issues.Count > 0) report["roadAccessIssues"] = issues;
        return root.ToJsonString();
    }

    // Add combination rules only to the solver copy so repeated runs never accumulate restrictions.
    public static void ApplyVehicleRestrictions(JsonObject root)
    {
        if(root["reporting"]?["roadAccessAllowed"] is not JsonObject allowed)return;
        var sets=new Dictionary<string,string>();
        foreach(var order in RoutingInput.Orders(root))
        {
            if(allowed[RoutingInput.Text(order["id"])!] is not JsonArray ids)continue;
            var signature=ids.ToJsonString();
            if(!sets.TryGetValue(signature,out var category))
            {
                category="AURORA_ACCESS_"+sets.Count;
                sets.Add(signature,category);
                var eligible=ids.Select(RoutingInput.Text).ToHashSet();
                foreach(var v in RoutingInput.Items(root["vehicles"]).Where(v=>eligible.Contains(RoutingInput.Text(v["id"]))))
                {
                    v["categories"]??=new JsonArray();
                    v["categories"]!.AsArray().Add(category);
                }
                root["constraints"]??=new JsonObject();
                root["constraints"]!["combinations"]??=new JsonObject();
                root["constraints"]!["combinations"]!["orderVehicle"]??=new JsonArray();
                root["constraints"]!["combinations"]!["orderVehicle"]!.AsArray().Add(new JsonObject
                    {["type"]="ORDER_REQUIRES_VEHICLE",["orderCategory"]=category,["vehicleCategory"]=category});
            }
            order["properties"]??=new JsonObject();
            order["properties"]!["categories"]??=new JsonArray();
            order["properties"]!["categories"]!.AsArray().Add(category);
        }
    }

    private static async Task<(string Reason, Point[] Suspects)?> Probe(PtvSettings settings, string profile, int? rating, Point depot, Point[] stops, CancellationToken ct)
    {
        var query = string.Join("&", stops.Prepend(depot).Append(depot).Select(p => "waypoints=" + p.Waypoint));
        var url = settings.RoutingUrl + "?" + query + "&results=VIOLATION_EVENTS_POLYLINE,WAYPOINT_EVENTS&options[polylineFormat]=GEO_JSON&options[trafficMode]=AVERAGE&profile=" + Uri.EscapeDataString(profile) + RoadRouteRequestDto.WeightQuery(rating);
        for (int attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Add("ApiKey", settings.ApiKey);
            using var response = await Client.SendAsync(request, ct);
            if (attempt < 2 && ((int)response.StatusCode == 429 || (int)response.StatusCode >= 500))
            {
                await Task.Delay(TimeSpan.FromSeconds(1 << attempt), ct);
                continue;
            }
            response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            if (!root.TryGetProperty("violated", out var flag) || flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new HttpRequestException("PTV returned no road access status.");
            var suspects = new HashSet<Point>();
            string? reason = null;
            int leg = -1;
            if (root.TryGetProperty("events", out var events))
                foreach (var e in events.EnumerateArray())
                {
                    if (e.TryGetProperty("waypoint", out var w) && w.TryGetProperty("index", out var index)) leg = index.GetInt32();
                    if (!e.TryGetProperty("violation", out var v)) continue;
                    reason ??= v.GetProperty("type").GetString() switch
                    {
                        "PROHIBITED" => "prohibited motor vehicle access",
                        "VEHICLE_PROPERTY" => "a vehicle restriction",
                        "DELIVERY_ONLY" => "delivery-only access",
                        "RESIDENTS_ONLY" => "residents-only access",
                        _ => "a road restriction"
                    };
                    if (leg > 0 && leg <= stops.Length) suspects.Add(stops[leg-1]);
                    if (leg >= 0 && leg < stops.Length) suspects.Add(stops[leg]);
                    if (leg < 0 || leg > stops.Length) suspects.UnionWith(stops);
                }
            if (!flag.GetBoolean() && reason is null) return null;
            return (reason ?? "a road restriction", suspects.Count == 0 ? stops : suspects.ToArray());
        }
    }
}
