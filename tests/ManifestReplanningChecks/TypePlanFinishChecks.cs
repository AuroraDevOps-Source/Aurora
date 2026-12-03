using System.Text.Json;
using System.Text.Json.Nodes;
using Aurora.Contracts;
using Aurora.Infrastructure.Data;
using Aurora.Integrations.Nova;
using Aurora.Modules.Routing;
using Dapper;
using FirebirdSql.Data.FirebirdClient;
using Npgsql;

static class TypePlanFinishChecks
{
    public static async Task Run(FbConnection fb,NpgsqlConnection pg,FirebirdRoutingSource external,Guid tenantId,
        Guid draft,Guid session,string input,RouteSummaryDto[] routes,Dictionary<string,long> native,Action<bool,string> check)
    {
        if(!pg.Database.StartsWith("aurora_replan_"))throw new Exception("Disposable database required.");
        await using var ds=NpgsqlDataSource.Create(pg.ConnectionString);
        var tenant=new TestTenant(tenantId);
        var factory=new NpgsqlConnectionFactory(ds,tenant);
        var workspace=new OrderWorkspace(factory,tenant,external);
        var source=Guid.NewGuid();
        await Seed(pg,tenantId,source,draft,input,routes);
        var result=Result(routes);

        // Reproduce the old rule after Nova has committed, exactly the recovery
        // window in which finishing an equipment-type plan used to fail.
        await pg.ExecuteAsync("DROP INDEX ux_aurora_manifest_draft_route; ALTER TABLE aurora_manifest ADD CONSTRAINT aurora_manifest_tenant_id_draft_id_vehicle_key UNIQUE(tenant_id,draft_id,vehicle)");
        try
        {
            await workspace.Finish(draft,session,"owner",result,default,acceptedRequest:input);
            throw new Exception("The legacy rule should reject multiple unassigned routes.");
        }
        catch(PostgresException ex) when(ex.SqlState=="23505" && ex.ConstraintName=="aurora_manifest_tenant_id_draft_id_vehicle_key")
        { check(true,"reproduces the legacy blank-equipment collision during Finish"); }
        check(await pg.ExecuteScalarAsync<int>("SELECT count(*) FROM aurora_manifest WHERE tenant_id=@tenantId AND draft_id=@draft",new{tenantId,draft})==0,"failed Finish rolls back every Aurora manifest");
        check(await pg.ExecuteScalarAsync<bool>("SELECT finished_session IS NULL FROM aurora_planning_draft WHERE tenant_id=@tenantId AND id=@draft",new{tenantId,draft}),"failed Finish leaves the original plan recoverable");
        await pg.ExecuteAsync(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,"0075_manifest_planning_route_identity.sql")));

        var saved=await workspace.Finish(draft,session,"owner",result,default,acceptedRequest:input);
        check(saved.Count==routes.Length && saved.All(m=>m.Vehicle==""),"Finish saves multiple typed routes with physical equipment unassigned");
        check(saved.Select(m=>m.Number).ToHashSet().SetEquals(native.Values.Select(n=>n.ToString())),"Finish recovers the original Nova manifest numbers");
        check(saved.All(m=>m.Details?.PlanningRouteId==m.Route.Vehicle && m.Details.RequiredEquipmentType is not null),"saved manifests retain separate route identities and equipment requirements");
        check(await pg.ExecuteScalarAsync<int>("SELECT count(*) FROM aurora_manifest_order WHERE tenant_id=@tenantId AND source_id=@source",new{tenantId,source})==routes.Sum(r=>r.Pros.Count),"recovered manifests contain every scheduled order exactly once");
        var retry=await workspace.Finish(draft,session,"owner",result,default,acceptedRequest:input);
        check(retry.Select(m=>m.Id).ToHashSet().SetEquals(saved.Select(m=>m.Id)),"repeated Finish returns the same Aurora manifests");
        check(await fb.ExecuteScalarAsync<int>("SELECT count(*) FROM OPS_HEADER WHERE PB_TYPE='M' AND PB_EXTERNAL_REF STARTING WITH @prefix",new{prefix=FirebirdRoutingSource.ExportPrefix(tenantId,draft)})==routes.Length,"recovery and retries create no duplicate Nova manifests");
        var first=saved[0];
        await pg.ExecuteAsync("UPDATE aurora_manifest SET vehicle='PHYSICAL-ASSIGNMENT' WHERE tenant_id=@tenantId AND id=@id",new{tenantId,id=first.Id});
        try
        {
            await pg.ExecuteAsync("INSERT INTO aurora_manifest(tenant_id,id,draft_id,vehicle,data) VALUES(@tenantId,@id,@draft,'OTHER-ASSIGNMENT',CAST(@data AS jsonb))",new{tenantId,id=Guid.NewGuid(),draft,data=JsonSerializer.Serialize(first.Route)});
            throw new Exception("Duplicate planning route was accepted.");
        }
        catch(PostgresException ex) when(ex.SqlState=="23505" && ex.ConstraintName=="ux_aurora_manifest_draft_route")
        {check(true,"duplicate route remains blocked after physical equipment changes");}
        await pg.ExecuteAsync("UPDATE aurora_manifest SET vehicle='' WHERE tenant_id=@tenantId AND id=@id",new{tenantId,id=first.Id});

        // Exercise the same multi-route commit through local planning and its outbox.
        var localTenant=new TestTenant(Guid.NewGuid());
        await pg.ExecuteAsync("INSERT INTO tenant(id,name,slug) VALUES(@id,'Local type finish check',@slug)",new{id=localTenant.TenantId,slug=localTenant.TenantId.ToString()});
        var localFactory=new NpgsqlConnectionFactory(ds,localTenant);
        var equipment=new EquipmentStore(localFactory,localTenant);
        var required=TypeFleetPlanning.Requirement(RoutingInput.Parse(input),routes[0].Vehicle)!;
        await equipment.AddMissing(new([required],[]),default);
        var terminals=new TerminalStore(localFactory,localTenant);
        await terminals.Save(new(){Code="101",Name="Local fixture",Latitude=42,Longitude=-71},true,default);
        var terminal=(await terminals.List(default)).Single();
        var localRoot=RoutingInput.Parse(input);
        var savedType=(await equipment.List(default)).Types.Single();
        localRoot["reporting"]!["planningTypes"]![savedType.Code]=JsonSerializer.SerializeToNode(savedType);
        var localSource=Guid.NewGuid();var localDraft=Guid.NewGuid();var localSession=Guid.NewGuid();
        localRoot["reporting"]!.AsObject().Remove("firebirdSource");
        localRoot["reporting"]!["auroraTenant"]=localTenant.TenantId.ToString();
        localRoot["reporting"]!["sourceId"]=localSource.ToString();
        localRoot["reporting"]!["terminalRevisions"]=new JsonObject{["101"]=terminal.Revision};
        foreach(var report in localRoot["reporting"]!["orders"]!.AsObject())report.Value!["localRevision"]=0;
        var localInput=localRoot.ToJsonString();
        await Seed(pg,localTenant.TenantId,localSource,localDraft,localInput,routes);
        var localSourceAdapter=new LocalPlanningDataSource(localFactory,localTenant,terminals,equipment,new(localFactory,localTenant));
        var localWorkspace=new OrderWorkspace(localFactory,localTenant,localSourceAdapter);
        var localSaved=await localWorkspace.Finish(localDraft,localSession,"owner",result,default,acceptedRequest:localInput);
        check(localSaved.Count==routes.Length && localSaved.All(m=>m.Vehicle=="" && m.Details?.RequiredEquipmentType?.Code==required.Code),"local Finish saves multiple unassigned typed manifests and requirements");
        check((await localWorkspace.Finish(localDraft,localSession,"owner",result,default)).Select(m=>m.Id).ToHashSet().SetEquals(localSaved.Select(m=>m.Id)),"local typed Finish is idempotent");
    }

    static async Task Seed(NpgsqlConnection db,Guid tenant,Guid source,Guid draft,string input,RouteSummaryDto[] routes)
    {
        var ids=routes.SelectMany(r=>r.Pros).Select(p=>p.ProNumber).ToArray();
        await db.ExecuteAsync("INSERT INTO aurora_order_source(tenant_id,id,name,request) VALUES(@tenant,@source,'Typed finish check',CAST(@input AS jsonb))",new{tenant,source,input});
        await db.ExecuteAsync("INSERT INTO aurora_planning_draft(tenant_id,id,owner_id,source_id,order_ids,request,name) VALUES(@tenant,@draft,'owner',@source,@ids,CAST(@input AS jsonb),'Typed finish check')",new{tenant,draft,source,ids,input});
        foreach(var id in ids)await db.ExecuteAsync("INSERT INTO aurora_order(tenant_id,source_id,id,scheduled_at,customer,city,status) VALUES(@tenant,@source,@id,now(),'Fixture','Fixture',@status)",new{tenant,source,id,status=WorkspaceOrderStatus.Ready});
    }
    static OptimizationResultDto Result(RouteSummaryDto[] routes)
    {
        var count=routes.Sum(r=>r.Pros.Count);
        return new("Typed finish check",null,DateTimeOffset.UtcNow,"101","SUCCEEDED",200,"OK",1,false,
            new("SUCCEEDED",routes.Length,routes.Length,count,0,20,200,40,0,count,count+1,20,10,1,"Weight"),routes,[],[],[],[],[],"{}",null,null);
    }
}
