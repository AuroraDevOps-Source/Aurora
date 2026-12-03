using Aurora.Contracts;
using Aurora.Infrastructure.Data;
using Aurora.Infrastructure.Tenancy;
using Aurora.Modules.Routing;
using Dapper;
using Npgsql;

static class EquipmentTemplateChecks
{
    public static async Task Run(NpgsqlDataSource dataSource,NpgsqlConnectionFactory factory,ITenantContext tenant,Action<bool,string> check)
    {
        var store=new EquipmentTypeTemplateStore(factory,tenant);
        var defaults=await store.List(default);
        check(defaults.Length>0&&defaults.All(t=>t.Revision==0&&EquipmentRoutingProfiles.Choices.ContainsKey(t.Profile())),"reference types load with explicit PTV profiles");
        var other=new TemplateTenant(Guid.NewGuid());var otherFactory=new NpgsqlConnectionFactory(dataSource,other);
        var otherStore=new EquipmentTypeTemplateStore(otherFactory,other);
        await using var db=await factory.OpenConnectionAsync();
        await using var otherDb=await otherFactory.OpenConnectionAsync();
        await otherDb.ExecuteAsync("INSERT INTO tenant(id,name,slug) VALUES(@TenantId,'Other equipment company',@slug)",new{other.TenantId,slug="type-test-"+other.TenantId});
        async Task Reject(Func<Task> action,string name){try{await action();throw new Exception(name);}catch(FormatException){check(true,name);}}
        try
        {
            var custom=await store.Save(new(){Code="CUSTOM TYPE",Description="Custom trailer",Payload=12000,Cubes=1800,PerMile=2.25m,RoutingProfile="USA_5_DELIVERY"},true,default);
            check(custom.Revision==1&&(await store.List(default)).Single(t=>t.Code==custom.Code).Profile()=="USA_5_DELIVERY","custom type and explicit PTV choice persist");
            check((await otherStore.List(default)).All(t=>t.Code!=custom.Code),"custom types are invisible to another company");
            check(await otherDb.ExecuteScalarAsync<int>("SELECT count(*) FROM aurora_equipment_type_override")==0,"row-level security hides other companies' type edits without a tenant filter");
            await Reject(()=>store.Save(custom.Copy(),true,default),"duplicate type creation is rejected");
            var stale=custom.Copy();custom.PerMile=2.5m;custom=await store.Save(custom,false,default);
            check(custom.Revision==2&&(await store.List(default)).Single(t=>t.Code==custom.Code).PerMile==2.5m,"editing a type advances its revision and saves its costs");
            await Reject(()=>store.Save(stale,false,default),"stale editor cannot overwrite a newer type");
            var bad=custom.Copy();bad.RoutingProfile="UNKNOWN";
            await Reject(()=>store.Save(bad,false,default),"invalid PTV profiles are rejected by the store");
            bad=custom.Copy();bad.Payload=0;
            await Reject(()=>store.Save(bad,false,default),"types require usable planning capacities");
            bad=custom.Copy();bad.PerMile=null;
            await Reject(()=>store.Save(bad,false,default),"types require explicitly configured mileage costs");
            var reference=defaults[0].Copy();reference.Payload+=1;reference.RoutingProfile="USA_1_PICKUP";
            var overridden=await store.Save(reference,false,default);
            check(overridden.Revision==1&&(await store.List(default)).Count(t=>t.Code==reference.Code)==1,"editing a reference replaces its company view without duplicating it");
            check((await otherStore.List(default)).Single(t=>t.Code==reference.Code).Payload==defaults[0].Payload,"editing a reference leaves another company's defaults unchanged");
            await Reject(()=>store.Save(reference,false,default),"two initial reference editors cannot overwrite each other");
            await Reject(()=>otherStore.Save(custom,false,default),"a company cannot edit a type that belongs only to another company");
            var independent=custom.Copy();independent.Revision=0;independent.Payload=20000;
            await otherStore.Save(independent,true,default);
            check((await store.List(default)).Single(t=>t.Code==custom.Code).Payload==12000,"companies may independently define the same type code");

            var planType=TypeFleetPlanning.FromTemplate(custom);
            const string seed="""{"locations":[{"id":"DEPOT","latitude":28,"longitude":-82}],"vehicles":[{"id":"DATE","start":{"locationId":"DEPOT","earliestStartTime":"2030-01-01T06:00:00-05:00"}}],"orders":{"deliveries":[{"id":"1"},{"id":"2"},{"id":"3"}]}}""";
            var catalog=new EquipmentCatalogDto([],[]){PlanningTypes=[planType]};
            var plan=RoutingInput.Parse(FleetPlanning.Build(seed,catalog));
            check(RoutingInput.Items(plan["vehicles"]).Count()==3&&RoutingInput.Items(plan["vehicles"]).All(v=>RoutingInput.Text(v["routing"]?["profile"])==custom.RoutingProfile),"a saved custom type plans multiple routes with zero physical units and its selected PTV profile");
            custom.Payload=11000;custom=await store.Save(custom,false,default);
            await Reject(()=>Task.FromResult(TypeFleetPlanning.Apply(plan.ToJsonString(),catalog with{PlanningTypes=[TypeFleetPlanning.FromTemplate(custom)]})),"a capacity change requires a fresh plan while preserving the old snapshot");
            check(TypeFleetPlanning.Requirement(plan,TypeFleetPlanning.Slot(planType.Code,1))?.Weight==12000,"the saved plan retains its original capacity");

            await Reject(()=>store.Delete(custom.Code,custom.Revision-1,default),"stale type editor cannot delete a newer revision");
            const string unitProfile="nova-profile:fixture:100";
            await db.ExecuteAsync("INSERT INTO routing_equipment_type(tenant_id,code,data) VALUES(@TenantId,@code,CAST(@json AS jsonb))",
                new{tenant.TenantId,code=unitProfile,json=System.Text.Json.JsonSerializer.Serialize(new EquipmentRoutingProfile(custom.Profile(),1){EquipmentType=custom.Copy()})});
            await store.Delete(custom.Code,custom.Revision,default);
            check(await db.ExecuteScalarAsync<string>("SELECT data->'EquipmentType'->>'Code' FROM routing_equipment_type WHERE tenant_id=@TenantId AND code=@code",new{tenant.TenantId,code=unitProfile})==custom.Code,"deleting an assigned type preserves the unit's saved type snapshot");
            await db.ExecuteAsync("DELETE FROM routing_equipment_type WHERE tenant_id=@TenantId AND code=@code",new{tenant.TenantId,code=unitProfile});
            check((await store.List(default)).All(t=>t.Code!=custom.Code),"deleting a custom type removes it from the company catalog");
            check((await otherStore.List(default)).Any(t=>t.Code==custom.Code),"deleting a type leaves another company's same-code type intact");
            await Reject(()=>store.Delete(custom.Code,custom.Revision,default),"repeated deletion rejects the stale revision");
            await Reject(()=>store.Save(custom,false,default),"an old editor cannot resurrect a deleted custom type");
            await using(var tx=await db.BeginTransactionAsync())
            {
                check(!await EquipmentTypeTemplateStore.IsActive(db,tx,tenant.TenantId,custom.Code,default),"deleted type is unavailable to native equipment assignment");
                await tx.RollbackAsync();
            }
            var recreated=custom.Copy();recreated.Revision=0;recreated=await store.Save(recreated,true,default);
            check(recreated.Revision>custom.Revision+1,"explicitly recreating a type preserves increasing revisions");
            await Reject(()=>store.Delete(custom.Code,custom.Revision,default),"an old delete cannot remove a recreated type");
            await store.Delete(overridden.Code,overridden.Revision,default);
            check((await store.List(default)).All(t=>t.Code!=overridden.Code),"deleting an edited reference type does not reveal its shared default");
            check((await otherStore.List(default)).Any(t=>t.Code==overridden.Code),"deleting a shared type affects only the current company");
            await Reject(()=>store.Save(overridden,false,default),"a stale editor cannot restore a deleted reference type");
            var untouched=defaults[1];await store.Delete(untouched.Code,0,default);
            check((await store.List(default)).All(t=>t.Code!=untouched.Code),"an unedited reference type can be deleted for the company");
            await using(var tx=await db.BeginTransactionAsync())
            {
                check(!await EquipmentTypeTemplateStore.IsActive(db,tx,tenant.TenantId,untouched.Code,default),"deleted shared type cannot be assigned through the reference fallback");
                await tx.RollbackAsync();
            }
            var onlyOther=custom.Copy();onlyOther.Code="ONLY OTHER";onlyOther.Revision=0;onlyOther=await otherStore.Save(onlyOther,true,default);
            await Reject(()=>store.Delete(onlyOther.Code,onlyOther.Revision,default),"a company cannot delete another company's type");
            check((await otherStore.List(default)).Any(t=>t.Code==onlyOther.Code),"another company's type survives a cross-company delete attempt");
        }
        finally{await otherDb.ExecuteAsync("DELETE FROM tenant WHERE id=@TenantId",new{other.TenantId});}
    }
    sealed record TemplateTenant(Guid TenantId):ITenantContext{public Guid? TenantIdOrNull=>TenantId;public Guid? UserIdOrNull=>null;}
}
