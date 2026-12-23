using Aurora.Contracts;
using Dapper;
using FirebirdSql.Data.FirebirdClient;

using Aurora.Modules.Routing;

namespace Aurora.Integrations.Nova;

public sealed partial class FirebirdRoutingSource
{
    private sealed record OrderRoutingRow(long OrderId, string? ReceivingTerminal, int Revision, bool Hold, bool Hot, bool AppointmentRequired);

    private async Task<Dictionary<long, OrderRoutingRow>> OrderRouting(long[] ids, CancellationToken ct)
    {
        RequireEnabled();
        await using var db = await factory.OpenConnectionAsync(ct);
        var rows = await db.QueryAsync<OrderRoutingRow>(new CommandDefinition("""
            SELECT order_id AS OrderId, receiving_terminal AS ReceivingTerminal, revision, hold, hot, appointment_required AS AppointmentRequired
            FROM aurora_order_routing WHERE tenant_id=@TenantId AND source_key=@SourceKey AND order_id=ANY(@ids)
            """, new { tenant.TenantId, Options.SourceKey, ids }, cancellationToken: ct));
        var result=rows.ToDictionary(r => r.OrderId);
        if(ids.Length==0)return result;
        await using var native=await Open(ct);
        var stops=(await native.QueryAsync<SourceOrder>(new CommandDefinition($"""
            SELECT h.PB_ID AS NativeId,{NativeRoutingSql.Terminal()} AS Terminal,TRIM(s.OPS_DELIVERY_TERMINAL) AS DestinationTerminal
            FROM OPS_HEADER h JOIN OPS_STOP_REC s ON s.OPS_ORDER_ID=h.PB_ID WHERE h.PB_ID IN @ids AND s.OPS_TYPE='D'
            """,new{ids},cancellationToken:ct))).ToArray();
        var lanes=await native.QueryAsync<NovaTerminalLane>(new CommandDefinition("SELECT TRIM(TS_ORIGLOC) AS Origin,TRIM(TS_DESTLOC) AS Destination,TRIM(TS_VIA1) AS Via1,TRIM(TS_VIA2) AS Via2 FROM TERMINALSERVICE",cancellationToken:ct));
        foreach(var group in stops.GroupBy(s=>s.NativeId).Where(g=>g.Count()==1))
        {
            var stop=group.Single();var saved=result.GetValueOrDefault(stop.NativeId);
            if(saved?.ReceivingTerminal is not null && !saved.ReceivingTerminal.Equals(stop.Terminal,StringComparison.OrdinalIgnoreCase))continue;
            try{result[stop.NativeId]=new(stop.NativeId,NovaTerminalLeg.Next(stop.Terminal,stop.DestinationTerminal,lanes),saved?.Revision??0,saved?.Hold??false,saved?.Hot??false,saved?.AppointmentRequired??false);}
            catch(FormatException){ /* Refresh reports invalid routes and excludes them from planning. */ }
        }
        return result;
    }

    public async Task<NovaOrderRouting> ReadOrderRouting(long id, CancellationToken ct)
    {
        await ReadRecord("orders", id, ct);
        var rows = await OrderRouting([id], ct);
        return rows.TryGetValue(id, out var row) ? new(row.ReceivingTerminal, row.Revision){Hold=row.Hold,Hot=row.Hot,AppointmentRequired=row.AppointmentRequired} : new(null, 0);
    }

    public async Task<NovaOrderRouting> SaveOrderRouting(long id, NovaOrderRoutingEdit input, CancellationToken ct)
    {
        RequireEnabled();
        var receiving = string.IsNullOrWhiteSpace(input.ReceivingTerminal) ? null : input.ReceivingTerminal.Trim();
        await using var pg = await factory.OpenConnectionAsync(ct);
        await using var tx = await pg.BeginTransactionAsync(ct);
        await Lock(pg, tx, ct);
        await using var fb = await Open(ct);
        await using var nativeTx = fb.BeginTransaction(new FbTransactionOptions {
            TransactionBehavior=FbTransactionBehavior.Write|FbTransactionBehavior.ReadCommitted|FbTransactionBehavior.NoRecVersion|FbTransactionBehavior.Wait,
            WaitTimeout=TimeSpan.FromSeconds(10) });
        var current = await ReadRecord(fb, nativeTx, "orders", id, true, ct);
        if (input.OrderRevision != current.Revision) throw new FormatException("This order changed in Nova. Reopen it before changing routing.");
        var savedRouting=(await OrderRouting([id],ct)).GetValueOrDefault(id);
        var hold=input.Hold??savedRouting?.Hold??false;
        var hot=input.Hot??savedRouting?.Hot??false;
        var appointmentRequired=input.AppointmentRequired??savedRouting?.AppointmentRequired??false;
        var routingChanged=!string.Equals(receiving,savedRouting?.ReceivingTerminal,StringComparison.OrdinalIgnoreCase);
        var origin = await fb.QuerySingleOrDefaultAsync<string>(new CommandDefinition($"""
            SELECT FIRST 1 {NativeRoutingSql.Terminal()} FROM OPS_HEADER h JOIN OPS_STOP_REC s ON s.OPS_ORDER_ID=h.PB_ID
            WHERE h.PB_ID=@id AND s.OPS_TYPE='D' ORDER BY s.OPS_STOP_NUMBER,s.OPS_STOP_ID
            """,new{id},nativeTx,cancellationToken:ct));
        if (routingChanged && receiving is not null)
        {
            if (current.Parts.Count(p => p.Title.StartsWith("Consignee")) != 1)
                throw new FormatException("Line haul requires exactly one delivery stop.");
            if (receiving.Equals(origin, StringComparison.OrdinalIgnoreCase)) throw new FormatException("Choose a receiving terminal different from the starting terminal.");
            if (!await fb.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT EXISTS(SELECT 1 FROM LOCMAST WHERE LM_ID=@receiving) FROM RDB$DATABASE", new { receiving }, nativeTx, cancellationToken: ct)))
                throw new FormatException("Choose a receiving terminal in this Nova database.");
        }
        var orderId = $"FB-{id}";
        if (routingChanged && await pg.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM aurora_planning_draft d JOIN aurora_order_source ds
                ON (ds.tenant_id,ds.id)=(d.tenant_id,d.source_id)
                WHERE d.tenant_id=@TenantId AND ds.request#>>'{reporting,firebirdSource}'=@SourceKey
                AND (@orderId=ANY(d.order_ids) OR @pickupId=ANY(d.order_ids)) AND d.finished_session IS NULL AND d.cancelled_at IS NULL)
            """, new { tenant.TenantId, Options.SourceKey, orderId, pickupId=$"FB-P-{id}" }, tx, cancellationToken: ct)))
            throw new FormatException("Cancel the order's open plan before changing its routing.");
        if (routingChanged && await fb.ExecuteScalarAsync<bool>(new CommandDefinition($"""
            SELECT EXISTS(SELECT 1 FROM OPS_STOP_REC s JOIN OPS_HEADER h ON h.PB_ID=s.OPS_ORDER_ID WHERE s.OPS_ORDER_ID=@id AND s.OPS_TYPE='D'
                AND (s.OPS_DELIVERED_TIME IS NOT NULL OR s.OPS_TO_AGENT_TIME IS NOT NULL OR NOT {NativeRoutingSql.Unassigned()})) FROM RDB$DATABASE
            """, new { id }, nativeTx, cancellationToken: ct)))
            throw new FormatException("Routing cannot be changed while the delivery is manifested or completed.");
        var revision = await pg.QuerySingleOrDefaultAsync<int?>(new CommandDefinition("""
            INSERT INTO aurora_order_routing(tenant_id,source_key,order_id,receiving_terminal,revision,hold,hot,appointment_required)
            SELECT @TenantId,@SourceKey,@id,@receiving,1,@hold,@hot,@appointmentRequired WHERE @Revision=0
            ON CONFLICT(tenant_id,source_key,order_id) DO NOTHING RETURNING revision
            """, new { tenant.TenantId, Options.SourceKey, id, receiving, input.Revision, hold, hot, appointmentRequired }, tx, cancellationToken: ct));
        if (input.Revision > 0)
            revision = await pg.QuerySingleOrDefaultAsync<int?>(new CommandDefinition("""
                UPDATE aurora_order_routing SET receiving_terminal=@receiving,hold=@hold,hot=@hot,appointment_required=@appointmentRequired,revision=revision+1
                WHERE tenant_id=@TenantId AND source_key=@SourceKey AND order_id=@id AND revision=@Revision RETURNING revision
                """, new { tenant.TenantId, Options.SourceKey, id, receiving, input.Revision, hold, hot, appointmentRequired }, tx, cancellationToken: ct));
        if (revision is null) throw new FormatException("Routing changed in another window. Reopen the order before saving.");
        await tx.CommitAsync(ct);
        await nativeTx.RollbackAsync(ct);
        return new(receiving, revision.Value){Hold=hold,Hot=hot,AppointmentRequired=appointmentRequired};
    }

    public async Task RejectHeldOrders(string json,CancellationToken ct)
    {
        ValidateSource(json);
        var root=RoutingInput.Parse(json);
        var ids=OrderWorkspace.OrderIds(json).Select(id=>Native(root,id).Order).Distinct().ToArray();
        var held=await HeldOrderIds(ids,ct);
        if(held.Count>0)throw new FormatException(OrderHold.Message($"FB-{held.Order().First()}"));
    }

    private async Task<HashSet<long>> HeldOrderIds(long[] ids,CancellationToken ct)
    {
        if(ids.Length==0)return [];
        await using var db=await factory.OpenConnectionAsync(ct);
        return (await db.QueryAsync<long>(new CommandDefinition("SELECT order_id FROM aurora_order_routing WHERE tenant_id=@TenantId AND source_key=@SourceKey AND order_id=ANY(@ids) AND hold",new{tenant.TenantId,Options.SourceKey,ids},cancellationToken:ct))).ToHashSet();
    }
}
