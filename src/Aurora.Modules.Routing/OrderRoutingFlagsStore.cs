using System.Text.Json.Nodes;
using Aurora.Contracts;
using Aurora.Infrastructure.Data;
using Aurora.Infrastructure.Tenancy;
using Dapper;
using Npgsql;

namespace Aurora.Modules.Routing;

public sealed class OrderRoutingFlagsStore(NpgsqlConnectionFactory factory, ITenantContext tenant)
{
    private sealed record Flags(string Id,bool Hot,bool AppointmentRequired);
    public async Task<string> Apply(string json, string basis, Guid sourceId, CancellationToken ct)
    {
        await using var db = await factory.OpenConnectionAsync(ct);
        return await Apply(json, basis, sourceId, db, null, ct);
    }
    // Identity is always taken from the saved draft, never from client-supplied metadata.
    // Finish calls this under the same planning lock used by order edits.
    public async Task<string> Apply(string json, string basis, Guid sourceId, NpgsqlConnection db, NpgsqlTransaction? tx, CancellationToken ct)
    {
        var root = RoutingInput.Parse(json); var saved = RoutingInput.Parse(basis);
        var ids = OrderWorkspace.OrderIds(basis);
        Dictionary<string,Flags> flags;
        if (RoutingInput.Text(saved["reporting"]?["firebirdSource"]) is { } sourceKey)
        {
            var native = ids.ToDictionary(id => id, id => RoutingInput.ReportOrder(saved, id)?["nativeOrderId"]?.GetValue<long>()
                ?? throw new FormatException($"Order {id} has no Nova identity. Refresh Orders and start a new plan."));
            var flagged = (await db.QueryAsync<Flags>(new CommandDefinition("SELECT order_id::text AS Id,hot,appointment_required AS AppointmentRequired FROM aurora_order_routing WHERE tenant_id=@TenantId AND source_key=@sourceKey AND order_id=ANY(@nativeIds)", new { tenant.TenantId, sourceKey, nativeIds = native.Values.Distinct().ToArray() }, tx, cancellationToken: ct))).ToDictionary(f=>long.Parse(f.Id));
            flags = native.Where(n=>flagged.ContainsKey(n.Value)).ToDictionary(n=>n.Key,n=>flagged[n.Value],StringComparer.Ordinal);
        }
        else
            flags = (await db.QueryAsync<Flags>(new CommandDefinition("SELECT id,routing_hot AS Hot,routing_appointment_required AS AppointmentRequired FROM aurora_order WHERE tenant_id=@TenantId AND source_id=@sourceId AND id=ANY(@ids) AND deleted_at IS NULL", new { tenant.TenantId, sourceId, ids }, tx, cancellationToken: ct))).ToDictionary(f=>f.Id,StringComparer.Ordinal);
        root["reporting"] ??= new JsonObject(); root["reporting"]!["orders"] ??= new JsonObject();
        foreach (var order in RoutingInput.Orders(root))
        {
            var id = RoutingInput.Text(order["id"])!;
            root["reporting"]!["orders"]![id] ??= new JsonObject();
            RoutingInput.ReportOrder(root, id)!["hot"] = flags.GetValueOrDefault(id)?.Hot??false;
            RoutingInput.ReportOrder(root, id)!["appointmentRequired"] = flags.GetValueOrDefault(id)?.AppointmentRequired??false;
        }
        return root.ToJsonString();
    }
}
