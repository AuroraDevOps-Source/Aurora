using System.Text.Json;
using System.Text.Json.Nodes;
using Aurora.Contracts;
using Aurora.Integrations.Nova;
using Aurora.Modules.Routing;
using Dapper;
using FirebirdSql.Data.FirebirdClient;
using Npgsql;

static class TypeFleetChecks
{
    public static async Task Run(FbConnection db,NpgsqlConnection pg,FirebirdRoutingSource source,Guid tenant,Action<bool,string> check)
    {
        // These databases are disposable fixtures owned by ManifestReplanningChecks.
        foreach(var column in new[]{"EH_INT_LENGTH DOUBLE PRECISION","EH_INT_WIDTH DOUBLE PRECISION","EH_INT_HEIGHT DOUBLE PRECISION","EH_LENGTH DOUBLE PRECISION","EH_WIDTH DOUBLE PRECISION","EH_HEIGHT DOUBLE PRECISION","EH_TOT_FIXED_COST_HR DOUBLE PRECISION","EH_TOT_VAR_COST_MI DOUBLE PRECISION","EH_STD_START_TM VARCHAR(4)","EH_STD_END_TM VARCHAR(4)"})
            await db.ExecuteAsync("ALTER TABLE EQUIP_HEADER ADD "+column);
        foreach(var column in new[]{"EH_MAKE VARCHAR(50)","EH_MODEL VARCHAR(50)","EH_YEAR INTEGER","EH_VIN VARCHAR(50)","EH_TAG_NUMBER VARCHAR(15)","EH_TAG_STATE VARCHAR(2)","EH_EMPTY_WEIGHT DOUBLE PRECISION","EH_AXLES INTEGER","EH_MAX_OPS_MINS_PER_DAY INTEGER","EH_MAX_ROUTE_DURATION INTEGER","EH_BREAK_DURATION INTEGER","EH_START_BREAK_AFTER_MINS INTEGER"})
            await db.ExecuteAsync("ALTER TABLE EQUIP_HEADER ADD "+column);
        foreach(var column in new[]{"PB_STATUS_TIME TIMESTAMP","PB_ORDER_MODIFIED_INIT VARCHAR(8)","PB_ORDER_MODIFIED_TIME TIMESTAMP"})
            await db.ExecuteAsync("ALTER TABLE OPS_HEADER ADD "+column);
        await db.ExecuteAsync("ALTER TABLE OPS_STOP_REC ADD OPS_TRAILER BIGINT");
        await db.ExecuteAsync("ALTER TABLE OPS_STOP_REC ADD OPS_TRACTOR BIGINT");
        await db.ExecuteAsync("ALTER TABLE OPS_HEADER ADD PB_CURRENT_TRAILER BIGINT");
        var template=await source.SaveEquipmentType(new EquipmentTypeTemplate{Code="TYPE-CHECK-"+tenant.ToString("N"),Description="Box truck check",Payload=10000,Cubes=1000,PerMile=1,RoutingProfile="USA_1_PICKUP"},true,default);
        var required=TypeFleetPlanning.FromTemplate(template);
        check((await source.ReadPlanningFleet(default)).PlanningTypes!.Single(t=>t.Code==template.Code).RoutingProfile=="USA_1_PICKUP","native planning reads custom company types with their explicitly selected PTV profile");
        var beforeEquipment=await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM EQUIP_HEADER");
        foreach(var id in new[]{900,901})
        {
            await db.ExecuteAsync("INSERT INTO OPS_HEADER(PB_ID,PB_TYPE,PB_LOCATION,PB_STATUS,PBNUM,PBTPIECE,PBTWEIGH,PB_TTL_CUBE) VALUES(@id,'O','101',110,@id,1,100,10)",new{id});
            await db.ExecuteAsync("INSERT INTO OPS_STOP_REC(OPS_STOP_ID,OPS_ORDER_ID,OPS_STOP_NUMBER,OPS_TYPE,OPS_LATITUDE,OPS_LONGITUDE,OPS_NAME) VALUES(@stop,@id,2,'D',42,-71,'House')",new{id,stop=id*10});
        }
        var root=RoutingInput.Parse("""{"vehicles":[{"id":"DATE_SEED","start":{"locationId":"DEPOT","earliestStartTime":"2040-02-01T06:00:00-05:00"}}],"locations":[{"id":"DEPOT","latitude":42,"longitude":-71}],"orders":{"deliveries":[]},"reporting":{"terminal":"101","firebirdSource":"check","orders":{}}}""");
        foreach(var id in new[]{900,901})
        {
            root["locations"]!.AsArray().Add(new JsonObject{["id"]=$"FB-{id}",["latitude"]=42,["longitude"]=-71});
            root["orders"]!["deliveries"]!.AsArray().Add(new JsonObject{["id"]=$"FB-{id}",["delivery"]=new JsonObject{["locationId"]=$"FB-{id}"}});
            root["reporting"]!["orders"]![$"FB-{id}"]=new JsonObject{["nativeOrderId"]=id,["nativeStopId"]=id*10,["nativeStopKind"]="D"};
        }
        var input=TypeFleetPlanning.Build(root.ToJsonString(),new([],[]){PlanningTypes=[required]});
        var routes=new[]{900,901}.Select((id,i)=>new RouteSummaryDto(TypeFleetPlanning.Slot(required.Code,i+1),1,1,10,100,20,.1,.1,"101",43200,100,1,1,100,10,
            [new($"FB-{id}",1,"House","","","","",1,100,10,"",60,42,-71)],[],new(2040,2,1,6,0,0,TimeSpan.FromHours(-5)))).ToArray();
        var draft=Guid.NewGuid();var session=Guid.NewGuid();
        async Task<Dictionary<string,long>> Export(bool rollback=false)
        {
            await using var tx=db.BeginTransaction();return await source.ExportCore(db,tx,draft,session,input,routes,[110],[],default,rollback);
        }
        await Export(true);
        check(await db.ExecuteScalarAsync<long?>("SELECT OPS_MANIFEST_NUMBER FROM OPS_STOP_REC WHERE OPS_STOP_ID=9000") is null,"type export rollback leaves native orders unassigned");
        var result=await Export();var first=result[routes[0].Vehicle];var second=result[routes[1].Vehicle];
        await TypePlanFinishChecks.Run(db,pg,source,tenant,draft,session,input,routes,result,check);
        check(await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM EQUIP_HEADER")==beforeEquipment,"type optimization and export create no placeholder equipment records");
        check(await db.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM OPS_HEADER WHERE PB_ID IN (@first,@second) AND PB_CURRENT_TRACTOR IS NULL AND PB_PLANNED_TRAILER IS NULL AND PB_PLANNED_TRACTOR IS NULL",new{first,second})==2,"typed manifests are created without physical equipment");
        var notes=await db.ExecuteScalarAsync<string>("SELECT PB_NOTES FROM OPS_HEADER WHERE PB_ID=@first",new{first});
        check(ManifestNotes.EquipmentRequirement(notes)?.Weight==10000,"native manifest retains immutable type capacity");
        check((await Export())[routes[0].Vehicle]==first,"type export retry returns the same manifest");
        template.Payload=9000;template=await source.SaveEquipmentType(template,false,default);
        check((await Export())[routes[0].Vehicle]==first,"committed type export remains recoverable after a catalog edit");
        template.Payload=10000;template=await source.SaveEquipmentType(template,false,default);
        foreach(var (id,name,kind) in new[]{(800,"TYPE-UNIT",1),(801,"WRONG-UNIT",1),(802,"TYPE-DRIVER",2)})
            await db.ExecuteAsync("INSERT INTO EQUIP_HEADER(EH_ID,EH_UNIT_ID,EH_UNIT_TYPE,EH_DOMICILE,EH_MAX_WEIGHT,EH_MAX_CUBE,EH_TOT_FIXED_COST_HR,EH_TOT_VAR_COST_MI) VALUES(@id,@name,@kind,'101',10000,1000,0,1)",new{id,name,kind});
        await db.ExecuteAsync("INSERT INTO DRIVER_HEADER(DH_ID,DH_FIRST_NAME,DH_LAST_NAME) VALUES(802,'Type','Driver')");
        var unitRecord=await source.ReadRecord("fleet",800,default);
        var profile=await source.SaveEquipmentProfile(800,new(required.RoutingProfile,0,unitRecord.Revision){EquipmentType=template,DefaultDriverId=802,SetDefaultDriver=true},default);
        var editor=await source.ReadDispatch(first,default);
        check(editor.SuggestedTruck(802)==800 && editor.SuggestedDriver(800)==802 && editor.TruckId is null,"the editor suggests the default driver and compatible truck without assigning them");
        await db.ExecuteAsync("UPDATE DRIVER_HEADER SET DH_ASG_TRACTOR=801 WHERE DH_ID=802");
        check((await source.ReadDispatch(first,default)).SuggestedTruck(802) is null,"a conflicting native assignment requires manual selection");
        await db.ExecuteAsync("UPDATE DRIVER_HEADER SET DH_ASG_TRACTOR=NULL WHERE DH_ID=802");
        check(profile.EquipmentType?.Code==template.Code&&(await source.ReadEquipmentProfile(800,default)).Profile==required.RoutingProfile,"equipment can save and reload a company-created type and its PTV profile through the native service");
        await using var dispatchTx=db.BeginTransaction();
        var document=await source.DispatchDocument(db,dispatchTx,first,false,default);
        check(document.RequiredEquipmentType?.Code==required.Code&&document.PlannedTruckId is null&&document.TruckId is null,"dispatch shows type requirement and unassigned equipment");
        check(document.Trucks.Single(t=>t.Id==800).Unavailable is null&&document.Trucks.Single(t=>t.Id==801).Unavailable is not null,"dispatch offers matching units and rejects untyped units");
        try{await source.WriteDispatch(db,dispatchTx,first,new(document.Revision,802,801),false,"CHECK",default);throw new Exception("Wrong type was accepted");}
        catch(FormatException){check(true,"assignment endpoint rejects incompatible physical equipment");}
        var assigned=await source.WriteDispatch(db,dispatchTx,first,new(document.Revision,802,800),false,"CHECK",default);
        check(assigned.TruckId==800&&assigned.DriverId==802&&assigned.StatusCode=="ASG","dispatcher assigns actual equipment after manifest creation");
        var other=await source.DispatchDocument(db,dispatchTx,second,false,default);
        check(other.Trucks.Single(t=>t.Id==800).Unavailable is not null,"a physical unit cannot serve overlapping typed manifests");
        check(assigned.RequiredEquipmentType?.Code==required.Code,"physical assignment preserves planned equipment requirements");
        await dispatchTx.RollbackAsync();
        var localId=Guid.NewGuid();var otherId=Guid.NewGuid();var localDate=new DateOnly(2040,2,1);
        var details=new ManifestDetailsDto{RequiredEquipmentType=required,PlanningRouteId=routes[0].Vehicle,OriginTerminal="101",ManifestDate=localDate};
        await using var localTx=await pg.BeginTransactionAsync();
        await pg.ExecuteAsync("INSERT INTO routing_equipment_type(tenant_id,code,data) VALUES(@tenant,@Code,CAST(@json AS jsonb))",new{tenant,required.Code,json=JsonSerializer.Serialize(required)},localTx);
        var unit=new EquipmentUnitDto{Id="LOCAL-UNIT",TypeCode=required.Code,Terminal="101"};
        await pg.ExecuteAsync("INSERT INTO routing_equipment_unit(tenant_id,id,type_code,data) VALUES(@tenant,@Id,@TypeCode,CAST(@json AS jsonb))",new{tenant,unit.Id,unit.TypeCode,json=JsonSerializer.Serialize(unit)},localTx);
        foreach(var id in new[]{localId,otherId})await pg.ExecuteAsync("INSERT INTO aurora_manifest(tenant_id,id,vehicle,data,details,manifest_date,status) VALUES(@tenant,@id,'','{}',CAST(@json AS jsonb),@date,'Planning')",new{tenant,id,json=JsonSerializer.Serialize(details),date=localDate.ToDateTime(TimeOnly.MinValue)},localTx);
        async Task<bool> Rejected(string vehicle,string status)
        {
            try{await ManifestReservations.Validate(tenant,localId,vehicle,status,localDate,details,pg,localTx,default);return false;}
            catch(FormatException){return true;}
        }
        check(await Rejected("","Dispatched"),"local dispatch requires actual equipment");
        details.RequiredEquipmentType=null;
        await ManifestReservations.Validate(tenant,localId,unit.Id,"Planning",localDate,details,pg,localTx,default);
        check(details.RequiredEquipmentType?.Code==required.Code&&details.PlanningRouteId==routes[0].Vehicle,"local assignment restores requirements removed by a browser edit");
        await pg.ExecuteAsync("UPDATE routing_equipment_type SET data=jsonb_set(data,'{Weight}','9000') WHERE tenant_id=@tenant AND code=@Code",new{tenant,required.Code},localTx);
        check(await Rejected(unit.Id,"Planning"),"local dispatch rejects reduced equipment capacity");
        await pg.ExecuteAsync("UPDATE routing_equipment_type SET data=CAST(@json AS jsonb) WHERE tenant_id=@tenant AND code=@Code",new{tenant,required.Code,json=JsonSerializer.Serialize(required)},localTx);
        await pg.ExecuteAsync("UPDATE aurora_manifest SET vehicle=@unit WHERE id=@otherId",new{unit=unit.Id,otherId},localTx);
        check(await Rejected(unit.Id,"Planning"),"local dispatch prevents double booking a physical unit");
        await localTx.RollbackAsync();
        await source.DeleteEquipmentType(template.Code,template.Revision,default);
        check((await source.ReadEquipmentTypes(default)).All(t=>t.Code!=template.Code),"native type deletion succeeds while equipment still uses the type");
        check((await source.ReadEquipmentProfile(800,default)).EquipmentType?.Code==template.Code,"type deletion retains the equipment's saved type snapshot");
        unitRecord=await source.ReadRecord("fleet",800,default);
        profile=await source.SaveEquipmentProfile(800,new(template.Profile(),profile.Revision,unitRecord.Revision){EquipmentType=template},default);
        check(profile.EquipmentType?.Payload==template.Payload,"existing native equipment remains editable after its catalog type is deleted");
        await source.DeleteTruck(800,unitRecord.Revision,default,rollbackOnly:true);
        check((await source.ReadEquipmentProfile(800,default)).EquipmentType?.Code==template.Code,"truck deletion rollback keeps its type assignment");
        await source.DeleteTruck(800,unitRecord.Revision,default);
        check((await source.ReadEquipmentTypes(default)).All(t=>t.Code!=template.Code),"deleting the assigned truck does not restore its deleted type");
        check(ManifestNotes.EquipmentRequirement(await db.ExecuteScalarAsync<string>("SELECT PB_NOTES FROM OPS_HEADER WHERE PB_ID=@first",new{first}))?.Code==template.Code,"type deletion preserves existing manifest requirement snapshots");
        var unassignedRecord=await source.ReadRecord("fleet",801,default);
        try{await source.SaveEquipmentProfile(801,new(template.Profile(),0,unassignedRecord.Revision){EquipmentType=template},default);throw new Exception("Deleted type was assigned");}
        catch(FormatException){check(true,"native assignment rejects a type deleted since the equipment editor opened");}
    }
}
