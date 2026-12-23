using System.Text.Json;
using Aurora.Contracts;
using Dapper;

using Aurora.Modules.Routing;

namespace Aurora.Integrations.Nova;

public sealed partial class FirebirdRoutingSource
{
    // Use the existing tenant-isolated equipment settings store. Source and native ID
    // prevent settings from leaking across connected Nova databases or renamed units.
    private string EquipmentProfileKey(long id) => $"nova-profile:{Options.SourceKey}:{id}";

    public Task<EquipmentTypeTemplate[]> ReadEquipmentTypes(CancellationToken ct) =>
        new EquipmentTypeTemplateStore(factory,tenant).List(ct);

    public Task<EquipmentTypeTemplate> SaveEquipmentType(EquipmentTypeTemplate input,bool create,CancellationToken ct) =>
        new EquipmentTypeTemplateStore(factory,tenant).Save(input,create,ct);

    public Task DeleteEquipmentType(string code,long revision,CancellationToken ct) =>
        new EquipmentTypeTemplateStore(factory,tenant).Delete(code,revision,ct);

    public async Task<EquipmentRoutingProfile> ReadEquipmentProfile(long id, CancellationToken ct)
    {
        await ReadRecord("fleet", id, ct);
        await using var pg = await factory.OpenConnectionAsync(ct);
        var json = await pg.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
            "SELECT data::text FROM routing_equipment_type WHERE tenant_id=@TenantId AND code=@code",
            new { tenant.TenantId, code=EquipmentProfileKey(id) }, cancellationToken:ct));
        return json is null ? new() : JsonSerializer.Deserialize<EquipmentRoutingProfile>(json)!;
    }

    public async Task<EquipmentRoutingProfile> SaveEquipmentProfile(long id, EquipmentRoutingProfileEdit input, CancellationToken ct)
    {
        EquipmentRoutingProfiles.Validate(input.Profile);
        if(input.GvwrLb is <=0 or >2000000)throw new FormatException("Enter a valid GVWR in pounds.");
        await using var pg = await factory.OpenConnectionAsync(ct);
        await using var tx = await pg.BeginTransactionAsync(ct);
        await Lock(pg, tx, ct);
        await EquipmentTypeTemplateStore.Lock(pg,tx,tenant.TenantId,ct);
        await using var fb = await Open(ct);
        await using var nativeTx = BeginCreate(fb);
        var record = await ReadRecord(fb, nativeTx, "fleet", id, true, ct);
        if(record.Revision != input.EquipmentRevision) throw new FormatException("Equipment changed. Reopen it before saving its routing profile.");
        var code = EquipmentProfileKey(id);
        var json = await pg.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
            "SELECT data::text FROM routing_equipment_type WHERE tenant_id=@TenantId AND code=@code",
            new { tenant.TenantId, code }, tx, cancellationToken:ct));
        var current = json is null ? new EquipmentRoutingProfile() : JsonSerializer.Deserialize<EquipmentRoutingProfile>(json)!;
        if(current.Revision != input.Revision) throw new FormatException("Routing profile changed. Reopen the equipment before saving.");
        if(input.EquipmentType is {} template)
        {
            template.Validate();
            if(current.EquipmentType?.Code!=template.Code && !await EquipmentTypeTemplateStore.IsActive(pg,tx,tenant.TenantId,template.Code,ct))throw new FormatException("The selected equipment type no longer exists.");
            var fields=record.Parts.Single(p=>p.Key=="header").Fields.ToDictionary(f=>f.Key,f=>f.Value);
            if(template.Fields(true).Any(pair=>!EquipmentTypeTemplate.SameNumber(fields.GetValueOrDefault(pair.Key),pair.Value)))throw new FormatException("Equipment values changed. Reopen the equipment before saving its type details.");
        }
        if(input.Interior is {} exactInterior)
        {
            var native=exactInterior.AsDimensions().Fields(true);
            var fields=record.Parts.Single(p=>p.Key=="header").Fields.ToDictionary(f=>f.Key,f=>f.Value);
            if(native.Where(p=>p.Key.StartsWith("EH_INT_")).Any(p=>!EquipmentTypeTemplate.SameNumber(fields.GetValueOrDefault(p.Key),p.Value)))
                throw new FormatException("Interior dimensions changed. Reopen the equipment.");
        }
        var defaultDriver = input.SetDefaultDriver ? input.DefaultDriverId : current.DefaultDriverId;
        if(defaultDriver is {} driverId)
        {
            var terminal=record.Parts.Single(p=>p.Key=="header").Fields.Single(f=>f.Key=="EH_DOMICILE").Value;
            var driver=(await Drivers(fb,nativeTx,ct)).SingleOrDefault(d=>d.Id==driverId);
            if(driver is null || !string.Equals(driver.Terminal,terminal,StringComparison.OrdinalIgnoreCase))
                throw new FormatException("Choose a default driver from the truck's terminal, or select No default driver.");
        }
        var saved = new EquipmentRoutingProfile(input.Profile, current.Revision+1){Interior=input.Interior??current.Interior,GvwrLb=input.SetGvwr?input.GvwrLb:current.GvwrLb,EquipmentType=input.EquipmentType??current.EquipmentType,DefaultDriverId=defaultDriver};
        await pg.ExecuteAsync(new CommandDefinition("""
            INSERT INTO routing_equipment_type(tenant_id,code,data) VALUES(@TenantId,@code,CAST(@data AS jsonb))
            ON CONFLICT(tenant_id,code) DO UPDATE SET data=excluded.data,updated_utc=now()
            """, new { tenant.TenantId, code, data=JsonSerializer.Serialize(saved) }, tx, cancellationToken:ct));
        await tx.CommitAsync(ct);
        return saved;
    }

    private async Task ApplyEquipmentProfiles(EquipmentCatalogDto catalog, CancellationToken ct)
    {
        await using var pg = await factory.OpenConnectionAsync(ct);
        var keys = catalog.Types.ToDictionary(t=>EquipmentProfileKey(long.Parse(t.Code[5..],System.Globalization.CultureInfo.InvariantCulture)));
        if(keys.Count==0) return;
        var rows = await EquipmentProfiles(pg, keys.Keys.ToArray(), ct);
        foreach(var row in rows)
        {
            var setting = JsonSerializer.Deserialize<EquipmentRoutingProfile>(row.Json)!;
            EquipmentRoutingProfiles.Validate(setting.Profile);
            var type = keys[row.Code];
            type.RoutingProfile = setting.Profile;
            type.GvwrLb = setting.GvwrLb;
            if(setting.EquipmentType is null && setting.Interior is {} exactInterior)
            {
                double? Exact(double? native,decimal? saved)=>saved is {} value&&native==(double)decimal.Round(value,1,MidpointRounding.AwayFromZero)?(double)value:native;
                type.InteriorLength=Exact(type.InteriorLength,exactInterior.Length);
                type.InteriorWidth=Exact(type.InteriorWidth,exactInterior.Width);
                type.InteriorHeight=Exact(type.InteriorHeight,exactInterior.Height);
            }
            if(setting.EquipmentType is {} template)
            {
                type.PlanningTypeCode=template.Code;type.CargoType=template.FreightType;type.LoadPosition=template.LoadingAccess;
                type.LengthWithPower=(double?)template.LengthWithPower;type.Axles=template.Axles;
                // Restore the configured precision only while Nova still holds its rounded value.
                double? Exact(double? native,decimal? saved)=>saved is {} value&&native==(double)decimal.Round(value,1,MidpointRounding.AwayFromZero)?(double)value:native;
                type.InteriorLength=Exact(type.InteriorLength,template.InteriorLength);type.InteriorWidth=Exact(type.InteriorWidth,template.InteriorWidth);type.InteriorHeight=Exact(type.InteriorHeight,template.InteriorHeight);
                type.ExteriorLength=Exact(type.ExteriorLength,template.ExteriorLength);type.ExteriorWidth=Exact(type.ExteriorWidth,template.ExteriorWidth);type.ExteriorHeight=Exact(type.ExteriorHeight,template.ExteriorHeight);
            }
            foreach(var unit in catalog.Units.Where(u=>u.TypeCode==type.Code))unit.DriverId=setting.DefaultDriverId;
            // Explicitly configured equipment represents the complete cargo-carrying rig.
            // Capacity and costs must still be configured before it is planning-ready.
            type.PowerOnly = false;
        }
    }
    private Task<IEnumerable<EquipmentProfileRow>> EquipmentProfiles(Npgsql.NpgsqlConnection pg, string[] codes, CancellationToken ct) =>
        pg.QueryAsync<EquipmentProfileRow>(new CommandDefinition(
            "SELECT code,data::text AS Json FROM routing_equipment_type WHERE tenant_id=@TenantId AND code=ANY(@codes)",
            new { tenant.TenantId, codes }, cancellationToken:ct));

    private sealed record EquipmentProfileRow(string Code, string Json);
}
