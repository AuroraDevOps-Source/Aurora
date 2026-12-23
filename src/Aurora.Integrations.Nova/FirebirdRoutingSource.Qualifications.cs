using Aurora.Contracts;
using Dapper;
using FirebirdSql.Data.FirebirdClient;

namespace Aurora.Integrations.Nova;

public sealed partial class FirebirdRoutingSource
{
    private sealed class CredentialRow
    {
        public long DriverId {get;set;}
        public string Code {get;set;}="";
        public string? StateCode {get;set;}
        public string? Description {get;set;}
        public DateTime? ValidFrom {get;set;}
        public DateTime? Expires {get;set;}
    }

    private async Task<ILookup<long,string>> Credentials(FbConnection db,FbTransaction tx,DateTime start,DateTime end,CancellationToken ct)
    {
        var tables=await db.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM RDB$RELATIONS WHERE RDB$RELATION_NAME IN ('DRIVER_QUAL','CT_DQ_DESC')",transaction:tx,cancellationToken:ct));
        if(tables!=2)return Array.Empty<CredentialRow>().ToLookup(r=>r.DriverId,r=>r.Code);
        var rows=await db.QueryAsync<CredentialRow>(new CommandDefinition("""
            SELECT q.DQ_ID AS DriverId, TRIM(q.DQ_CODE) AS Code, TRIM(q.DQ_STATUS) AS StateCode,
                   q.DQ_DATE AS ValidFrom, q.DQ_EXP_DT AS Expires, TRIM(d.CTDD_DESC) AS Description
            FROM DRIVER_QUAL q LEFT JOIN CT_DQ_DESC d ON d.CTDD_CODE=q.DQ_CODE
            """,transaction:tx,cancellationToken:ct));
        return rows.Where(r=>r.ValidFrom is null || r.ValidFrom.Value.Date<=start.Date)
            .Where(r=>r.Expires is null || r.Expires.Value.Date>=end.Date)
            .Where(r=>Options.ValidQualificationStatuses.Contains(r.StateCode??"",StringComparer.OrdinalIgnoreCase))
            .Select(r=>(r.DriverId,Name:Options.QualificationNames.GetValueOrDefault(r.Code.ToUpperInvariant())
                ?? Options.QualificationNames.GetValueOrDefault(r.Description?.ToUpperInvariant()??"")))
            .Where(r=>r.Name is not null).ToLookup(r=>r.DriverId,r=>r.Name!);
    }

    private async Task<string[]> DeliveryRequirements(FbConnection db,FbTransaction tx,long[] stops,CancellationToken ct)
    {
        if(stops.Length==0)return [];
        await using var pg=await factory.OpenConnectionAsync(ct);
        var policies=await CustomerPolicies(pg,null,ct);
        if(!policies.Values.Any(p=>p.RequiredCredentials().Any()))return [];
        var required=new HashSet<string>();
        foreach(var ids in stops.Chunk(500))
        {
            var codes=await db.QueryAsync<string>(new CommandDefinition(
                "SELECT DISTINCT TRIM(OPS_ACCTID) FROM OPS_STOP_REC WHERE OPS_STOP_ID IN @ids AND OPS_TYPE='D'",
                new{ids},tx,cancellationToken:ct));
            foreach(var code in codes)
                if(policies.TryGetValue(code??"",out var policy))required.UnionWith(policy.RequiredCredentials());
        }
        return required.ToArray();
    }
}
