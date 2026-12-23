using Aurora.Contracts;
using Dapper;
using FirebirdSql.Data.FirebirdClient;

namespace Aurora.Integrations.Nova;

public sealed partial class FirebirdRoutingSource
{
    // Some older Nova databases lack one or more optional header fields.
    private static async Task LoadDwellInputs(FbConnection db,FbTransaction tx,SourceOrder[] rows,
        Dictionary<string,CustomerPlanning> policies,CancellationToken ct)
    {
        if(rows.Length==0)return;
        var columns=(await db.QueryAsync<string>(new CommandDefinition(
            "SELECT TRIM(RDB$FIELD_NAME) FROM RDB$RELATION_FIELDS WHERE RDB$RELATION_NAME='OPS_HEADER'",
            transaction:tx,cancellationToken:ct))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string Field(string name)=>columns.Contains(name)?name:"NULL";
        var sql=$"""
            SELECT PB_ID AS NativeId,{Field("PB_LOAD_TYPE")} AS LoadType,{Field("PB_COMMODITY")} AS Product,
                {Field("PB_TTL_PALLETS")} AS Pallets,{Field("PB_BILL_ID")} AS BillToCode
            FROM OPS_HEADER WHERE PB_ID IN @ids
            """;
        foreach(var batch in rows.Chunk(500))
        {
            var ids=batch.Select(r=>r.NativeId).Distinct().ToArray();
            var headers=(await db.QueryAsync<SourceOrder>(new CommandDefinition(sql,new{ids},tx,cancellationToken:ct)))
                .ToDictionary(h=>h.NativeId);
            foreach(var row in batch)
            {
                var header=headers[row.NativeId];
                row.BillToCode=Text(header.BillToCode);
                row.LoadType=Text(header.LoadType);
                row.Product=Text(header.Product);
                row.Pallets=header.Pallets is >0 ? header.Pallets : null;
                row.Policy=policies.GetValueOrDefault(row.CustomerCode??"");
                row.BillToPolicy=policies.GetValueOrDefault(row.BillToCode);
            }
        }
    }

    private DwellInput DwellFor(SourceOrder row)
    {
        var pickup=row.StopKind=="P";
        var kind=row.ReceivingTerminal!=null?"Terminal":pickup?"Pickup":"Delivery";
        var account=row.Policy;
        var payer=row.BillToPolicy;
        var mapped=Options.LoadTypes.GetValueOrDefault(row.LoadType??"");
        var shipment=new[]{mapped,payer?.ShipmentType,account?.ShipmentType}
            .FirstOrDefault(s=>s!=null && FreightVocabulary.BillTypes.Contains(s))??"Unknown";
        var service=new[]{payer,account}.Select(p=>pickup?p?.PickupService:p?.DeliveryService)
            .FirstOrDefault(s=>!string.IsNullOrEmpty(s) && StopDwell.Allowed(kind,shipment,s))??"";
        var seconds=kind=="Terminal"?null:account?.ServiceSeconds(-1,row.Pieces,row.Weight,row.PlanningCube,row.LearnedRate);
        return new()
        {
            Kind=kind, Shipment=shipment, Service=service, Product=row.Product??"", Pallets=row.Pallets,
            Pieces=row.Pieces, Cubes=row.PlanningCube, CustomerSeconds=seconds is >=0?seconds:null,
            SetupSeconds=account?.SetupMinutes is {} setup?(int)Math.Round(setup*60):null,
            FallbackSeconds=Options.ServiceSeconds
        };
    }
}
