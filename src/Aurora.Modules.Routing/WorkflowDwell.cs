using System.Text.Json;
using System.Text.Json.Nodes;
using Aurora.Contracts;
using Dapper;
using Npgsql;

namespace Aurora.Modules.Routing;

public static class WorkflowDwell
{
    private sealed record Promise(string Id,string BillType,string Service);

    public static async Task Apply(NpgsqlConnection db,NpgsqlTransaction? tx,Guid tenant,Guid source,JsonObject root,CancellationToken ct)
    {
        var orders=RoutingInput.Orders(root).ToDictionary(o=>RoutingInput.Text(o["id"])!);
        if(!orders.Keys.Any(id=>RoutingInput.ReportOrder(root,id)?["dwellInput"] is not null))return;
        var rows=await db.QueryAsync<Promise>(new CommandDefinition("""
            SELECT order_id AS Id,data->>'BillType' AS BillType,data->>'Service' AS Service
            FROM aurora_freight_workflow WHERE tenant_id=@tenant AND source_id=@source AND order_id=ANY(@ids)
            """,new{tenant,source,ids=orders.Keys.ToArray()},tx,cancellationToken:ct));
        var locations=RoutingInput.Items(root["locations"]).ToDictionary(l=>RoutingInput.Text(l["id"])!);
        foreach(var row in rows)
        {
            var task=RoutingInput.CustomerTask(orders[row.Id])!;
            var report=RoutingInput.ReportOrder(root,row.Id)!;
            if(report?["dwellInput"]?.Deserialize<DwellInput>() is not {} input)continue;
            var resolved=Resolve(input,row.BillType,row.Service);
            if(resolved!=input)StopDwell.Apply(locations[RoutingInput.Text(task["locationId"])!],task,report,resolved);
        }
    }

    public static DwellInput Resolve(DwellInput input,string shipment,string? promised)
    {
        if(!FreightVocabulary.BillTypes.Contains(shipment) || input.Kind=="Terminal")return input;
        var service=StopDwell.Standards(input.Kind).Keys.FirstOrDefault(s=>
            (s.Equals(promised?.Trim(),StringComparison.OrdinalIgnoreCase)
             || (s.StartsWith("WG") && s[..3].Equals(promised?.Trim(),StringComparison.OrdinalIgnoreCase)))
            && StopDwell.Allowed(input.Kind,shipment,s));
        return input with { Shipment=shipment,Service=service??
            (StopDwell.Allowed(input.Kind,shipment,input.Service)?input.Service:"") };
    }
}
