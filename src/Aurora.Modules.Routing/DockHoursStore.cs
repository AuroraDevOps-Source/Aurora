using System.Text.Json;
using System.Text.Json.Nodes;
using Aurora.Contracts;
using Aurora.Infrastructure.Data;
using Aurora.Infrastructure.Tenancy;
using Dapper;
using Npgsql;

namespace Aurora.Modules.Routing;

public sealed class DockHoursStore(NpgsqlConnectionFactory factory, ITenantContext tenant)
{
    private sealed record Row(string Code, string Settings, int Revision);
    private async Task<Dictionary<string, CustomerDockHours>> Read(NpgsqlConnection db, NpgsqlTransaction? tx, string scope, string[] codes, CancellationToken ct)
    {
        var rows = await db.QueryAsync<Row>(new CommandDefinition("SELECT customer_code AS Code,settings::text AS Settings,revision FROM aurora_customer_dock_hours WHERE tenant_id=@TenantId AND source_key=@scope AND customer_code=ANY(@codes)", new { tenant.TenantId, scope, codes }, tx, cancellationToken: ct));
        return rows.ToDictionary(r => r.Code, r => { var settings = JsonSerializer.Deserialize<CustomerDockHours>(r.Settings)!; settings.Revision = r.Revision; return settings; }, StringComparer.OrdinalIgnoreCase);
    }
    public async Task<CustomerDockHours> Read(string scope, string code, CancellationToken ct)
    {
        await using var db = await factory.OpenConnectionAsync(ct);
        return (await Read(db, null, scope, [DockAddress.Normalize(code)], ct)).GetValueOrDefault(DockAddress.Normalize(code)) ?? new();
    }
    public async Task<CustomerDockHours> Save(IPlanningDataSource source, string code, CustomerDockHours input, CancellationToken ct)
    {
        input.Validate(); code = DockAddress.Normalize(code);
        if (code.Length is 0 or > 200 || !source.Enabled) throw new FormatException("Select a saved customer in the current workspace.");
        await using var db = await factory.OpenConnectionAsync(ct); await using var tx = await db.BeginTransactionAsync(ct);
        // The same lock protects Finish. A dock edit cannot race the manifest recheck.
        await source.Lock(db, tx, ct);
        var scope = source.DockHoursSourceKey;
        var revision = await db.ExecuteScalarAsync<int?>(new CommandDefinition("""
            INSERT INTO aurora_customer_dock_hours(tenant_id,source_key,customer_code,settings,revision)
            SELECT @TenantId,@scope,@code,CAST(@json AS jsonb),1 WHERE @Revision=0
            ON CONFLICT(tenant_id,source_key,customer_code) DO NOTHING RETURNING revision
            """, new { tenant.TenantId, scope, code, input.Revision, json = JsonSerializer.Serialize(input) }, tx, cancellationToken: ct));
        if (revision is null && input.Revision > 0)
            revision = await db.ExecuteScalarAsync<int?>(new CommandDefinition("UPDATE aurora_customer_dock_hours SET settings=CAST(@json AS jsonb),revision=revision+1 WHERE tenant_id=@TenantId AND source_key=@scope AND customer_code=@code AND revision=@Revision RETURNING revision",
                new { tenant.TenantId, scope, code, input.Revision, json = JsonSerializer.Serialize(input) }, tx, cancellationToken: ct));
        if (revision is null) throw new FormatException("Dock hours changed in another window. Reload them before saving again.");
        await tx.CommitAsync(ct); input.Revision = revision.Value; return input;
    }
    public async Task<string> Apply(string json, string basis, IPlanningDataSource source, CancellationToken ct)
    {
        await using var db = await factory.OpenConnectionAsync(ct);
        return await Apply(json, basis, source.DockHoursSourceKey, db, null, ct);
    }
    private async Task<string> Apply(string json, string basis, string scope, NpgsqlConnection db, NpgsqlTransaction? tx, CancellationToken ct)
    {
        var root = RoutingInput.Parse(json); var saved = RoutingInput.Parse(basis);
        DockHoursPlanning.Restore(root);
        var codes = RoutingInput.Orders(saved).Select(o => DockAddress.Normalize(RoutingInput.Text(RoutingInput.ReportOrder(saved, RoutingInput.Text(o["id"])!)?["customerCode"]))).Where(c => c.Length > 0).Distinct().ToArray();
        var settings = await Read(db, tx, scope, codes, ct);
        foreach (var order in RoutingInput.Orders(root))
        {
            var id = RoutingInput.Text(order["id"])!; var identity = RoutingInput.ReportOrder(saved, id);
            root["reporting"] ??= new JsonObject(); root["reporting"]!["orders"] ??= new JsonObject();
            var report = RoutingInput.ReportOrder(root, id);
            if (report is null) root["reporting"]!["orders"]![id] = report = new JsonObject();
            report.Remove(DockHoursPlanning.SnapshotKey); report.Remove("dockHoursIssue"); report.Remove("dockHoursWindows");
            // Customer receiving schedules apply to the actual final delivery, never Bill To,
            // a shipper pickup, or a transfer to a terminal. Identity comes from the saved draft.
            var original = RoutingInput.Orders(saved).SingleOrDefault(o => RoutingInput.Text(o["id"]) == id);
            if (identity is null || original is null || RoutingInput.IsPickup(original) || identity["deliverToNode"] is not null || saved["reporting"]?["lineHaulTo"] is not null) continue;
            var code = DockAddress.Normalize(RoutingInput.Text(identity["customerCode"]));
            var customer = settings.GetValueOrDefault(code);
            if(customer?.Locations.Count>0 && (identity["address2"] is null || identity["country"] is null || (scope.StartsWith("nova:",StringComparison.Ordinal) && identity["address3"] is null)))
                throw new FormatException($"Order {id} needs its current delivery address to match dock hours. Refresh Orders and start a new plan.");
            var address = DockHoursPlanning.Address(identity);
            var location = customer?.Locations.SingleOrDefault(l => l.Address.Key == address.Key);
            if (location is not null) report[DockHoursPlanning.SnapshotKey] = JsonSerializer.SerializeToNode(new DockHoursSnapshot(code, address.Key, customer!.Revision, location.Schedule));
        }
        return root.ToJsonString();
    }
    public async Task ValidateCommit(string basis, string accepted, IReadOnlyList<RouteSummaryDto> routes, string scope, NpgsqlConnection db, NpgsqlTransaction? tx, CancellationToken ct)
    {
        var current = RoutingInput.Parse(await Apply(basis, basis, scope, db, tx, ct));
        var planned = RoutingInput.Parse(accepted);
        foreach (var pro in routes.SelectMany(r => r.Pros))
        {
            var now = RoutingInput.ReportOrder(current, pro.ProNumber)?[DockHoursPlanning.SnapshotKey];
            var before = RoutingInput.ReportOrder(planned, pro.ProNumber)?[DockHoursPlanning.SnapshotKey];
            if (!JsonNode.DeepEquals(now, before)) throw new FormatException($"Dock hours for order {pro.ProNumber} changed after optimization. Re-optimize before creating manifests.");
            if (now?.Deserialize<DockHoursSnapshot>() is not {} snapshot) continue;
            if (pro.Arrival is not {} arrival || pro.Departure is not {} departure || departure < arrival)
                throw new FormatException($"Order {pro.ProNumber} has no valid delivery timing to verify against its dock hours. Re-optimize before creating manifests.");
            var duration = pro.AllottedStopSeconds ?? 0;
            // Arrival may precede opening while a truck waits. Unloading must still fit
            // completely before departure, inside one continuous receiving window.
            if (!snapshot.Schedule.Expand(arrival.AddDays(-1), departure.AddDays(1)).Any(w => departure <= w.LatestEnd && departure.AddSeconds(-duration) >= w.EarliestStart))
                throw new FormatException($"Order {pro.ProNumber} falls outside its dock hours. Re-optimize before creating manifests.");
        }
    }
}
