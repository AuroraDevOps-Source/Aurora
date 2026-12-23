using System.Globalization;
using System.Text.Json;
using Aurora.Contracts;
using Aurora.Modules.Routing.Optimization;
using Microsoft.Extensions.Options;

namespace Aurora.Api.Features.Routing;

public static class RoadRoutingEndpoint
{
    public static async Task<IResult> Calculate(RoadRouteRequestDto request, IOptions<PtvSettings> settings, IHttpClientFactory clients, CancellationToken ct)
    {
        if (request.Points is null || request.Points.Count is < 2 or > 500 ||
            request.Points.Any(p => p is null || !double.IsFinite(p.Latitude) || !double.IsFinite(p.Longitude) || Math.Abs(p.Latitude) > 90 || Math.Abs(p.Longitude) > 180) ||
            string.IsNullOrWhiteSpace(request.Profile) || request.Profile.Length > 100 || request.GvwrLb is <=0 or >2000000)
            return Results.BadRequest(new ApiErrorDto("Provide valid stops and a routing profile."));
        if (string.IsNullOrWhiteSpace(settings.Value.ApiKey))
            return Results.Json(new ApiErrorDto("PTV road routing is not configured."), statusCode: 503);

        using var http = clients.CreateClient("PtvRoadRouting");
        http.DefaultRequestHeaders.Add("ApiKey", settings.Value.ApiKey);
        var points = new List<RoadPointDto>();
        var directions = new List<RoadDirectionDto>();
        var restrictions = new List<RoadRestrictionDto>();
        var hasViolations = false;
        try
        {
            // Overlapping chunks preserve the manifest order and keep URLs bounded.
            for (var start = 0; start < request.Points.Count - 1; start += 19)
            {
                var query = string.Join("&", request.Points.Skip(start).Take(20).Select(p =>
                    "waypoints=" + Uri.EscapeDataString(p.Latitude.ToString(CultureInfo.InvariantCulture) + "," + p.Longitude.ToString(CultureInfo.InvariantCulture) + ";includeLastMeters")));
                using var response = await http.GetAsync("https://api.myptv.com/routing/v1/routes?" + query +
                    "&results=POLYLINE,MANEUVER_EVENTS,VIOLATION_EVENTS_POLYLINE,WAYPOINT_EVENTS&options[polylineFormat]=GEO_JSON&options[language]=en&options[trafficMode]=AVERAGE&profile=" + Uri.EscapeDataString(request.Profile) + RoadRouteRequestDto.WeightQuery(request.GvwrLb), ct);
                if (!response.IsSuccessStatusCode)
                    return Results.Json(new ApiErrorDto("PTV could not load road directions. Check Routing API access and the vehicle profile, then retry."), statusCode: 502);
                using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                hasViolations |= body.RootElement.TryGetProperty("violated", out var violated) && violated.GetBoolean();
                points.AddRange(ReadPolyline(body.RootElement.GetProperty("polyline")));
                int? legStart = null;
                var chunkSize = Math.Min(20, request.Points.Count - start);
                if (body.RootElement.TryGetProperty("events", out var events))
                    foreach (var item in events.EnumerateArray())
                    {
                        if (item.TryGetProperty("waypoint", out var waypoint) && waypoint.TryGetProperty("index", out var index))
                            legStart = index.TryGetInt32(out var i) && i >= 0 && i < chunkSize - 1 ? start + i : null;
                        if (item.TryGetProperty("maneuver", out var maneuver))
                            directions.Add(new RoadDirectionDto(maneuver.GetProperty("description").GetString() ?? "Continue",
                                item.GetProperty("latitude").GetDouble(), item.GetProperty("longitude").GetDouble()));
                        if (item.TryGetProperty("violation", out var violation))
                        {
                            hasViolations = true;
                            // ENTER contains the segment; EXIT repeats its restriction.
                            if (violation.TryGetProperty("accessType", out var access) && access.GetString() == "EXIT") continue;
                            var restriction = new RoadRestrictionDto(RestrictionDescription(violation),
                                item.GetProperty("latitude").GetDouble(), item.GetProperty("longitude").GetDouble(),
                                violation.TryGetProperty("polyline", out var segment) ? ReadPolyline(segment) : [])
                                { FromWaypointIndex = legStart };
                            if (!restrictions.Any(r => r.FromWaypointIndex == legStart && r.Description == restriction.Description && r.Latitude == restriction.Latitude && r.Longitude == restriction.Longitude))
                                restrictions.Add(restriction);
                        }
                    }
            }
            if (points.Count < 2) throw new JsonException();
            return Results.Ok(new RoadRouteDto(points, directions) { Violated = hasViolations, Restrictions = restrictions });
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Results.Json(new ApiErrorDto("Road directions timed out. Please retry."), statusCode: 504);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return Results.Json(new ApiErrorDto("Road directions are unavailable. Please retry."), statusCode: 502);
        }
    }

    private static List<RoadPointDto> ReadPolyline(JsonElement value)
    {
        using var geometry = JsonDocument.Parse(value.GetString()!);
        return geometry.RootElement.GetProperty("coordinates").EnumerateArray()
            .Select(pair => new RoadPointDto(pair[1].GetDouble(), pair[0].GetDouble())).ToList();
    }

    private static string Readable(string? value) => value?.Replace('_', ' ').ToLowerInvariant() ?? "";

    private static string VehicleProperty(JsonElement item)
    {
        if (!item.TryGetProperty("property", out var property)) return "";
        var key = property.GetString();
        var name = Readable(key);
        if (item.TryGetProperty("limit", out var limit) && limit.ValueKind == JsonValueKind.Number)
        {
            var unit = key switch
            {
                "WEIGHT" or "AXLE_WEIGHT" or "TOTAL_PERMITTED_WEIGHT" => " kg",
                "HEIGHT" or "WIDTH" or "LENGTH" or "KPRA_LENGTH" => " cm",
                "NUMBER_OF_AXLES" => "",
                _ => null
            };
            if (unit is not null) return $"{name} exceeds {limit}{unit}";
        }
        return item.TryGetProperty("value", out var detail) && detail.ValueKind == JsonValueKind.String
            ? $"{name} ({detail.GetString()})" : name;
    }

    private static string Details(JsonElement violation, string key, Func<JsonElement,string> label)
    {
        if (!violation.TryGetProperty(key, out var items) || items.ValueKind != JsonValueKind.Array) return "";
        var text = string.Join(", ", items.EnumerateArray().Select(label).Where(s => !string.IsNullOrWhiteSpace(s)));
        return text.Length == 0 ? "" : " — " + text;
    }

    private static string RestrictionDescription(JsonElement violation) =>
        (violation.TryGetProperty("temporary", out var temporary) && temporary.ValueKind == JsonValueKind.True ? "Temporary · " : "") +
        (violation.GetProperty("type").GetString() switch
    {
        "PROHIBITED" => "Motor vehicle access prohibited here. PTV gave no more specific rule. Check the stop pin and delivery entrance.",
        "DELIVERY_ONLY" => "Road restricted to delivery vehicles",
        "URBAN" => "Urban road access restricted",
        "RESIDENTS_ONLY" => "Road restricted to residents",
        "RESTRICTED_ACCESS" => "Restricted access, such as a gate or bollard",
        "VEHICLE_PROPERTY" => "Vehicle restriction" + Details(violation, "violatedVehicleProperties", VehicleProperty),
        "COMBINED_TRANSPORT" => "Ferry or rail connection prohibited for this vehicle",
        "SCHEDULE" => "Route schedule restriction" + Details(violation, "scheduleViolationTypes", v => Readable(v.GetString())),
        "BLOCKED_ROAD_BY_INTERSECTION" => "Road blocked by the routing settings",
        _ => "Road restriction reported by PTV"
    }) + (violation.TryGetProperty("timeDomain", out var period) && period.ValueKind == JsonValueKind.String
        ? " · Applies at certain times. Verify the access hours." : "");
}
