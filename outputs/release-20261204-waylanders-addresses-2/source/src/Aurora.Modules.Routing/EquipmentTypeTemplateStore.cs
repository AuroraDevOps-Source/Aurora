using System.Text.Json;
using Aurora.Contracts;
using Aurora.Infrastructure.Data;
using Aurora.Infrastructure.Tenancy;
using Dapper;
using Npgsql;

namespace Aurora.Modules.Routing;

public sealed class EquipmentTypeTemplateStore(NpgsqlConnectionFactory factory, ITenantContext tenant)
{
    public static Task Lock(NpgsqlConnection db,NpgsqlTransaction tx,Guid tenantId,CancellationToken ct) =>
        OperationalOutbox.Lock(db,tx,tenantId,ct);
    public async Task<EquipmentTypeTemplate[]> List(CancellationToken ct)
    {
        await using var db=await factory.OpenConnectionAsync(ct);
        var rows=await db.QueryAsync<string>(new CommandDefinition("""
            SELECT (data || jsonb_build_object('Revision',revision))::text FROM (
                SELECT code,data,revision FROM aurora_equipment_type_override WHERE tenant_id=@TenantId AND deleted_at IS NULL
                UNION ALL
                SELECT r.code,r.data,0::bigint FROM aurora_equipment_type r
                WHERE NOT EXISTS (SELECT 1 FROM aurora_equipment_type_override o WHERE o.tenant_id=@TenantId AND o.code=r.code)
            ) types ORDER BY code
            """,new{tenant.TenantId},cancellationToken:ct));
        return rows.Select(json=>{
            var type=JsonSerializer.Deserialize<EquipmentTypeTemplate>(json)!;
            type.RoutingProfile=type.Profile();
            return type;
        }).ToArray();
    }

    public async Task<EquipmentTypeTemplate> Save(EquipmentTypeTemplate input,bool create,CancellationToken ct)
    {
        var type=input.Copy();
        type.Code=(type.Code??"").Trim();type.Description=(type.Description??"").Trim();
        // New writes must explicitly select a supported PTV profile.
        EquipmentRoutingProfiles.Validate(type.RoutingProfile!);
        type.ValidateForPlanning();
        await using var db=await factory.OpenConnectionAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await OperationalOutbox.Lock(db,tx,tenant.TenantId,ct);
        var current=await ReadCurrent(db,tx,type.Code,ct);
        if(create && current is {Deleted:false})throw new FormatException("That equipment type already exists. Open it to edit its settings.");
        if(create ? type.Revision!=0 : current is null || current.Deleted || current.Revision!=type.Revision)
            throw new FormatException("Equipment type changed. Reload it before saving again.");
        type.Revision=(current?.Revision??0)+1;
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO aurora_equipment_type_override(tenant_id,code,data,revision)
            VALUES(@TenantId,@Code,CAST(@json AS jsonb),@Revision)
            ON CONFLICT(tenant_id,code) DO UPDATE SET data=excluded.data,revision=excluded.revision,updated_utc=now(),deleted_at=NULL
            """,new{tenant.TenantId,type.Code,type.Revision,json=JsonSerializer.Serialize(type)},tx,cancellationToken:ct));
        await tx.CommitAsync(ct);
        return type;
    }

    public async Task Delete(string code,long revision,CancellationToken ct)
    {
        await using var db=await factory.OpenConnectionAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        await OperationalOutbox.Lock(db,tx,tenant.TenantId,ct);
        var current=await ReadCurrent(db,tx,code,ct);
        if(current is null || current.Deleted || current.Revision!=revision)
            throw new FormatException("Equipment type changed. Reload it before deleting.");
        await db.ExecuteAsync(new CommandDefinition("""
            INSERT INTO aurora_equipment_type_override(tenant_id,code,data,revision,deleted_at)
            VALUES(@TenantId,@code,CAST(@Json AS jsonb),@nextRevision,now())
            ON CONFLICT(tenant_id,code) DO UPDATE SET revision=excluded.revision,deleted_at=now(),updated_utc=now()
            """,new{tenant.TenantId,code,current.Json,nextRevision=revision+1},tx,cancellationToken:ct));
        await tx.CommitAsync(ct);
    }

    public static Task<bool> IsActive(NpgsqlConnection db,NpgsqlTransaction tx,Guid tenantId,string code,CancellationToken ct) =>
        db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM aurora_equipment_type_override WHERE tenant_id=@tenantId AND code=@code AND deleted_at IS NULL)
              OR EXISTS(SELECT 1 FROM aurora_equipment_type r WHERE r.code=@code
                AND NOT EXISTS(SELECT 1 FROM aurora_equipment_type_override o WHERE o.tenant_id=@tenantId AND o.code=r.code))
            """,new{tenantId,code},tx,cancellationToken:ct));

    private Task<Current?> ReadCurrent(NpgsqlConnection db,NpgsqlTransaction tx,string code,CancellationToken ct) =>
        db.QuerySingleOrDefaultAsync<Current>(new CommandDefinition("""
            SELECT revision,deleted_at IS NOT NULL AS Deleted,data::text AS Json FROM aurora_equipment_type_override WHERE tenant_id=@TenantId AND code=@code
            UNION ALL
            SELECT 0::bigint,false,r.data::text FROM aurora_equipment_type r WHERE r.code=@code
              AND NOT EXISTS(SELECT 1 FROM aurora_equipment_type_override o WHERE o.tenant_id=@TenantId AND o.code=r.code)
            """,new{tenant.TenantId,code},tx,cancellationToken:ct));
    private sealed record Current(long Revision,bool Deleted,string Json);
}
