using System.Text.Json.Nodes;

namespace Aurora.Contracts;

/// <summary>Hot is mandatory planner intent, independent of execution status and Hold.</summary>
public static class OrderHot
{
    public static bool IsHot(JsonObject root, string id) => RoutingInput.ReportOrder(root, id)?["hot"]?.GetValue<bool>() == true;
    public static string[] Missing(string json, IEnumerable<RouteSummaryDto> routes)
    {
        var root = RoutingInput.Parse(json);
        var shipped = routes.SelectMany(r => r.Pros).Select(p => p.ProNumber).ToHashSet(StringComparer.Ordinal);
        return RoutingInput.Orders(root).Select(o => RoutingInput.Text(o["id"])!).Where(id => IsHot(root, id) && !shipped.Contains(id)).ToArray();
    }
    public static string Message(IEnumerable<string> ids) => "Hot orders must ship: " + string.Join(", ", ids) + ". Resolve capacity, Hold, dock hours, or appointment conflicts and re-optimize before accepting the plan or creating manifests.";
    public static void RequireScheduled(string json, IEnumerable<RouteSummaryDto> routes)
    {
        var missing = Missing(json, routes);
        if (missing.Length > 0) throw new FormatException(Message(missing));
    }
    public static void RequireIncluded(JsonObject root, string id, string decision)
    {
        if (IsHot(root, id) && decision is PlanOrderDecisions.Excluded or PlanOrderDecisions.LeftOff)
            throw new FormatException($"Hot order {id} cannot be removed from the plan. Clear Hot in the order editor if it no longer has to ship.");
    }
    // PTV first maximizes scheduled orders without outsourcing cost/insourcing revenue,
    // then minimizes net cost. Put Hot alone in that first objective. Ordinary orders
    // retain a strong incentive to ship in the second objective. This is solver-only:
    // insourcing revenue does not inflate gross operating cost displayed in Aurora.
    // Always validate the returned routes too: an infeasible Hot order can still be dropped.
    public static void ApplySolverPriority(JsonObject root)
    {
        var orders = RoutingInput.Orders(root).ToArray();
        if (!orders.Any(o => IsHot(root, RoutingInput.Text(o["id"])!))) return;
        foreach (var order in orders)
        {
            order["properties"] ??= new JsonObject();
            var properties = order["properties"]!.AsObject();
            if (IsHot(root, RoutingInput.Text(order["id"])!))
            {
                properties.Remove("outsourcingCost"); properties.Remove("insourcingRevenue");
            }
            else if (properties["outsourcingCost"] is null && properties["insourcingRevenue"] is null)
                properties["insourcingRevenue"] = 1_000_000d;
        }
    }
}
