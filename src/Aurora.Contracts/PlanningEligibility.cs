using System.Text.Json.Nodes;

namespace Aurora.Contracts;

/// <summary>Blocked orders remain in Aurora for review but never enter a solver route.</summary>
public static class PlanningEligibility
{
    public static string? Issue(JsonObject root,string id)=>OrderAppointment.Issue(root,id)??DockHoursPlanning.Issue(root,id)??RoadIssue(root,id);
    public static string? RoadIssue(JsonObject root,string id) => RoutingInput.Text(root["reporting"]?["roadAccessIssues"]?[id]);
    public static bool AllBlocked(string json)
    {
        var root=RoutingInput.Parse(json);var orders=RoutingInput.Orders(root).ToArray();
        return orders.Length>0 && orders.All(o=>Issue(root,RoutingInput.Text(o["id"])!) is not null);
    }
    public static void RemoveBlocked(JsonObject root)
    {
        var blocked=RoutingInput.Orders(root).Where(o=>Issue(root,RoutingInput.Text(o["id"])!) is not null).ToArray();
        if(blocked.Length==0)return;
        var ids=blocked.Select(o=>RoutingInput.Text(o["id"])!).ToHashSet(StringComparer.Ordinal);
        var categories=blocked.SelectMany(o=>(o["properties"]?["categories"] as JsonArray)?.Select(RoutingInput.Text)??[]).OfType<string>().Where(c=>c.StartsWith("AURORA_ORDER_PIN_",StringComparison.Ordinal)).ToHashSet();
        foreach(var order in blocked)((JsonArray)order.Parent!).Remove(order);
        if(root["constraints"]?["combinations"]?["orderVehicle"] is JsonArray combinations)
            foreach(var rule in RoutingInput.Items(combinations).Where(c=>categories.Contains(RoutingInput.Text(c["orderCategory"])??"")).ToArray())combinations.Remove(rule);
        // Also protect imported/preassigned requests, not only quick-update seeds.
        if(root["routes"] is JsonArray routes)
        {
            foreach(var route in RoutingInput.Items(routes).ToArray())
            {
                if (route["tasks"] is JsonArray tasks)
                {
                    foreach (var task in RoutingInput.Items(tasks).Where(t => ids.Contains(RoutingInput.Text(t["orderId"]) ?? "")).ToArray())
                        tasks.Remove(task);
                    if (tasks.Count == 0) { routes.Remove(route); continue; }
                }
                // Seed routes are advisory. Drop any seed that mentioned blocked work rather
                // than retaining an empty appointment or a dependent loading sequence.
                if(RoutingInput.Items(route["stops"]).SelectMany(s=>RoutingInput.Items(s["appointments"])).SelectMany(a=>RoutingInput.Items(a["tasks"])).Any(t=>ids.Contains(RoutingInput.Text(t["orderId"])??"")))routes.Remove(route);
            }
        }
        PlannerEdits.RemoveUnusedLocations(root);
    }
}
