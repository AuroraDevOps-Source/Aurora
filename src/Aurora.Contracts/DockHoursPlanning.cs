using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aurora.Contracts;

/// <summary>Weekly receiving hours become dated, mandatory PTV slots. Orders with no
/// feasible window stay in Aurora's request for reporting but are omitted from the solver.</summary>
public static class DockHoursPlanning
{
    public const string SnapshotKey = "dockHours";
    public static DockAddress Address(JsonObject report) => new()
    {
        Address = RoutingInput.Text(report["address1"]) ?? "", Address2 = RoutingInput.Text(report["address2"]) ?? "",
        Address3 = RoutingInput.Text(report["address3"]) ?? "", City = RoutingInput.Text(report["city"]) ?? "",
        State = RoutingInput.Text(report["state"]) ?? "", PostalCode = RoutingInput.Text(report["postalCode"]) ?? "",
        Country = RoutingInput.Text(report["country"]) ?? ""
    };
    public static string? Issue(JsonObject root, string id) => RoutingInput.Text(RoutingInput.ReportOrder(root, id)?["dockHoursIssue"]);
    public static bool AllBlocked(string json)
    {
        var root = RoutingInput.Parse(json); var orders = RoutingInput.Orders(root).ToArray();
        return orders.Length > 0 && orders.All(o => Issue(root, RoutingInput.Text(o["id"])!) is not null);
    }
    public static void Restore(JsonObject root)
    {
        var locations = root["locations"]!.AsArray();
        foreach (var order in RoutingInput.Orders(root))
        {
            var report = RoutingInput.ReportOrder(root, RoutingInput.Text(order["id"])!);
            if (report?["dockHoursBaseLocation"] is not JsonObject original) continue;
            var task = RoutingInput.CustomerTask(order)!;
            var id = RoutingInput.Text(original["id"])!;
            if (!RoutingInput.Items(locations).Any(l => RoutingInput.Text(l["id"]) == id)) locations.Add(original.DeepClone());
            task["locationId"] = id;
            if (report["dockHoursBaseSlots"] is {} slots) task["timeSlotIds"] = slots.DeepClone(); else task.Remove("timeSlotIds");
            report.Remove("dockHoursBaseLocation"); report.Remove("dockHoursBaseSlots"); report.Remove("dockHoursIssue"); report.Remove("dockHoursWindows");
        }
        PlannerEdits.RemoveUnusedLocations(root);
    }
    public static JsonObject Apply(JsonObject root)
    {
        if (!RoutingInput.Orders(root).Any(o => RoutingInput.ReportOrder(root, RoutingInput.Text(o["id"])!)?[SnapshotKey] is not null)) return root;
        if (RoutingInput.Items(root["routes"]).Any()) throw new FormatException("Use a fresh optimization request to apply dock hours to preassigned routes.");
        Restore(root);
        var vehicles = RoutingInput.Items(root["vehicles"]).ToArray();
        var starts = vehicles.Select(v => RoutingInput.Time(v["start"]?["earliestStartTime"])).OfType<DateTimeOffset>().ToArray();
        var ends = vehicles.Select(v => RoutingInput.Time(v["end"]?["latestEndTime"])).OfType<DateTimeOffset>().ToArray();
        if (starts.Length == 0 || ends.Length == 0) throw new FormatException("Set the route departure and return times before applying dock hours.");
        var from = starts.Min(); var until = ends.Max();
        var locations = root["locations"]!.AsArray();
        var groupedDurations = GroupedDurations(root);
        foreach (var order in RoutingInput.Orders(root))
        {
            var id = RoutingInput.Text(order["id"])!;
            var report = RoutingInput.ReportOrder(root, id);
            if (OrderAppointment.Issue(root,id) is not null) continue;
            if (report?[SnapshotKey]?.Deserialize<DockHoursSnapshot>() is not {} saved) continue;
            var task = RoutingInput.CustomerTask(order)!;
            var location = RoutingInput.Items(locations).Single(l => RoutingInput.Text(l["id"]) == RoutingInput.Text(task["locationId"]));
            report["dockHoursBaseLocation"] = location.DeepClone();
            report["dockHoursBaseSlots"] = task["timeSlotIds"]?.DeepClone();
            var clone = (JsonObject)location.DeepClone();
            clone["id"] = "AURORA_DOCK_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..24];
            clone["stopProperties"] ??= new JsonObject();
            var properties = clone["stopProperties"]!.AsObject();
            var original = RoutingInput.Items(properties["timeSlots"]).ToList();
            var selected = (task["timeSlotIds"] as JsonArray)?.Select(RoutingInput.Text).ToHashSet(StringComparer.Ordinal);
            if (selected is { Count: > 0 }) original = original.Where(s => selected.Contains(RoutingInput.Text(s["id"]))).ToList();
            if (original.Count == 0 && properties["timeSlots"] is null && selected is not { Count: > 0 }) original.Add(new());
            var hours = saved.Schedule.Expand(from, until);
            report["dockHoursWindows"] = JsonSerializer.SerializeToNode(hours);
            var appointment = RoutingInput.Appointment(report);
            DateTimeOffset? apptFrom = null, apptTo = null;
            if (appointment is not null && RoutingInput.Confirmed(appointment) == true)
            {
                apptFrom = RoutingInput.Time(RoutingInput.Get(appointment, "blockBegin") ?? RoutingInput.Get(appointment, "start"));
                apptTo = RoutingInput.Time(RoutingInput.Get(appointment, "blockEnd") ?? RoutingInput.Get(appointment, "end"));
                if (apptFrom is null || apptTo is null || apptTo < apptFrom) throw new FormatException($"Order {id} needs a valid confirmed appointment start and end.");
            }
            var slots = new JsonArray();
            foreach (var window in hours)
            foreach (var slot in original)
            {
                var start = Max(window.EarliestStart!.Value, RoutingInput.Time(slot["earliestStart"]), apptFrom);
                var end = Min(window.LatestEnd!.Value, RoutingInput.Time(slot["latestEnd"]));
                var duration = groupedDurations.GetValueOrDefault(id, ServiceDuration(task, id))
                    + ((slot["preparationDuration"] ?? properties["preparationDuration"])?.GetValue<double>() ?? 0);
                if (!double.IsFinite(duration) || duration < 0) throw new FormatException($"Order {id} needs a valid unloading duration.");
                var latest = Min(end.AddSeconds(-duration), RoutingInput.Time(slot["latestStart"]), apptTo);
                if (latest < start || end <= start) continue;
                var allowed = (JsonObject)slot.DeepClone();
                allowed["id"] = "DOCK_" + slots.Count;
                allowed["earliestStart"] = start.ToString("O"); allowed["latestStart"] = latest.ToString("O"); allowed["latestEnd"] = end.ToString("O");
                slots.Add(allowed);
            }
            if (slots.Count == 0)
                report["dockHoursIssue"] = hours.Count == 0 ? "Dock closed during the selected route dates and hours."
                    : apptFrom is not null ? "The confirmed appointment and unloading time do not fit the dock hours."
                    : "No dock window fits the unloading time and existing delivery restrictions.";
            else report.Remove("dockHoursIssue");
            properties["timeSlots"] = slots;
            locations.Add(clone); task["locationId"] = RoutingInput.Text(clone["id"]);
            task["timeSlotIds"] = new JsonArray(slots.Select(s => s!["id"]!.DeepClone()).ToArray());
        }
        PlannerEdits.RemoveUnusedLocations(root);
        return root;
    }
    // Orders that must share a visit need the same windows, sized for the whole
    // unloading operation. Per-order latest starts otherwise prevent location grouping.
    private static Dictionary<string, double> GroupedDurations(JsonObject root)
    {
        var locations = RoutingInput.Items(root["locations"]).ToDictionary(l => RoutingInput.Text(l["id"])!);
        var groups = new Dictionary<string, List<(string Id, double Duration)>>(StringComparer.Ordinal);
        foreach (var order in RoutingInput.Orders(root))
        {
            var id = RoutingInput.Text(order["id"])!;
            var report = RoutingInput.ReportOrder(root, id);
            if (report?["keepTogether"]?.GetValue<bool>() != true || report[SnapshotKey] is null
                || RoutingInput.Text(report["destinationKey"]) is not {} destination || OrderAppointment.Issue(root, id) is not null) continue;
            var task = RoutingInput.CustomerTask(order)!;
            var location = (JsonObject)locations[RoutingInput.Text(task["locationId"])!].DeepClone();
            location.Remove("id");
            var key = JsonSerializer.Serialize(new[] { destination, location.ToJsonString(), task["timeSlotIds"]?.ToJsonString(),
                RoutingInput.Appointment(report)?.ToJsonString(), report[SnapshotKey]!.ToJsonString() });
            if (!groups.TryGetValue(key, out var group)) groups[key] = group = [];
            group.Add((id, ServiceDuration(task, id)));
        }
        return groups.Values.SelectMany(group => group.Select(order => (order.Id, Duration: group.Sum(o => o.Duration))))
            .ToDictionary(order => order.Id, order => order.Duration, StringComparer.Ordinal);
    }
    private static double ServiceDuration(JsonObject task, string id)
    {
        var duration = task["duration"]?.GetValue<double>() ?? 0;
        if (!double.IsFinite(duration) || duration < 0) throw new FormatException($"Order {id} needs a valid unloading duration.");
        return duration;
    }
    private static DateTimeOffset Max(DateTimeOffset seed, params DateTimeOffset?[] values) => values.OfType<DateTimeOffset>().Append(seed).Max();
    private static DateTimeOffset Min(DateTimeOffset seed, params DateTimeOffset?[] values) => values.OfType<DateTimeOffset>().Append(seed).Min();
    public static DockHoursInfoDto? Describe(JsonObject root, string id)
    {
        var report = RoutingInput.ReportOrder(root, id);
        var saved = report?[SnapshotKey]?.Deserialize<DockHoursSnapshot>();
        return saved is null ? null : new(saved.Schedule.Summary, saved.Schedule.TimeZoneId,
            report?["dockHoursWindows"]?.Deserialize<AppointmentWindowDto[]>() ?? [], Issue(root, id));
    }
    public static void RemoveBlocked(JsonObject root)
    {
        var blocked=RoutingInput.Orders(root).Where(o => Issue(root, RoutingInput.Text(o["id"])!) is not null).ToArray();
        if(blocked.Length==0)return;
        var categories=blocked.SelectMany(o=>(o["properties"]?["categories"] as JsonArray)?.Select(RoutingInput.Text)??[]).OfType<string>().Where(c=>c.StartsWith("AURORA_ORDER_PIN_",StringComparison.Ordinal)).ToHashSet();
        foreach (var order in blocked) ((JsonArray)order.Parent!).Remove(order);
        if(root["constraints"]?["combinations"]?["orderVehicle"] is JsonArray combinations)
            foreach(var rule in RoutingInput.Items(combinations).Where(c=>categories.Contains(RoutingInput.Text(c["orderCategory"])??"")).ToArray())combinations.Remove(rule);
        PlannerEdits.RemoveUnusedLocations(root);
    }
}
