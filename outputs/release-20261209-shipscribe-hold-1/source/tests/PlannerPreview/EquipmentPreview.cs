using System.Net;
using System.Net.Http.Json;
using Aurora.Contracts;

public sealed partial class PreviewHttp
{
    EquipmentTypeTemplate[] equipmentTypes=[
        new(){Code="26 BOX",Description="26-foot box truck",Payload=11500,Cubes=1683,PerMile=2.28m,RoutingProfile="USA_5_DELIVERY",InteriorLength=25.5m,InteriorWidth=8,InteriorHeight=8.25m},
        new(){Code="53 DRY",Description="53-foot dry van trailer",Payload=44500,Cubes=4016,PerMile=2.68m,RoutingProfile="USA_8_SEMITRAILER_5AXLE"}
    ];
    readonly Dictionary<long,NovaRecordDocument> equipmentRecords=[];
    readonly Dictionary<long,EquipmentRoutingProfile> equipmentProfiles=[];
    static NovaRecordDocument BlankEquipment()=>new(0,"New truck","new",[new("header","Equipment",[
        new("EH_UNIT_ID","Unit ID","text",20,false,""),new("EH_DOMICILE","Terminal","terminal",12,false,"KC"),
        new("EH_UNIT_TYPE","Equipment kind","equipment-type",0,false,"1"),
        new("EH_MAX_WEIGHT","Payload","number",0,false,null),new("EH_MAX_CUBE","Cubic capacity","integer",0,false,null),
        new("EH_TOT_VAR_COST_MI","Cost per mile","number",0,false,null),new("EH_EMPTY_WEIGHT","Empty weight","number",0,false,null),
        new("EH_AXLES","Axles","integer",0,false,null),
        ..EquipmentTypeTemplate.DimensionFields.Select(key=>new NovaField(key,key,"dimension",0,false,null))])]);
    async Task<HttpResponseMessage?> EquipmentPreview(HttpRequestMessage request,CancellationToken ct)
    {
        var path=request.RequestUri!.AbsolutePath;
        HttpResponseMessage Ok<T>(T data)=>new(HttpStatusCode.OK){Content=JsonContent.Create(data)};
        if(path=="/api/v1/aurora/drafts/eeeeeeee-eeee-eeee-eeee-eeeeeeeeee01" && request.Method==HttpMethod.Get)
        {
            EquipmentTypeTemplate[] types=[
                new(){Code="PICKUP",Description="Pickup truck",Payload=2500,Cubes=100,PerMile=1.25m,RoutingProfile="USA_1_PICKUP"},
                ..equipmentTypes
            ];
            var sample=await File.ReadAllTextAsync("../../src/Aurora.Client/wwwroot/samples/appointment-test.json",ct);
            var json=TypeFleetPlanning.Build(sample,new([],[]){PlanningTypes=types.Select(TypeFleetPlanning.FromTemplate).ToArray()});
            return Ok(new OrderDraftDto(Guid.Parse("eeeeeeee-eeee-eeee-eeee-eeeeeeeeee01"),SourceId,"Equipment type layout preview",json,false));
        }
        if(request.Method==HttpMethod.Delete && path is "/api/v1/aurora/firebird/equipment-types" or "/api/v1/routing/equipment/types")
        {
            var query=Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(request.RequestUri.Query);
            var code=query["code"].ToString();var revision=long.Parse(query["revision"].ToString());
            string? error=null;
            if(path.EndsWith("/equipment-types"))
            {
                if(equipmentTypes.SingleOrDefault(t=>t.Code==code)?.Revision!=revision)error="Equipment type changed. Reload it before deleting.";
                else equipmentTypes=equipmentTypes.Where(t=>t.Code!=code).ToArray();
            }
            else
            {
                if(catalog.Types.SingleOrDefault(t=>t.Code==code)?.Revision!=revision)error="Equipment type changed. Reload it before deleting.";
                else catalog=catalog with{Types=catalog.Types.Where(t=>t.Code!=code).ToArray()};
            }
            return error is null?new(HttpStatusCode.NoContent):new(HttpStatusCode.BadRequest){Content=JsonContent.Create(new ApiErrorDto(error))};
        }
        if(path=="/api/v1/aurora/firebird/equipment-types")
        {
            if(request.Method==HttpMethod.Get)return Ok(equipmentTypes);
            var type=(await request.Content!.ReadFromJsonAsync<EquipmentTypeTemplate>(ct))!;
            try{
                type.ValidateForPlanning();
                var existing=equipmentTypes.SingleOrDefault(t=>t.Code==type.Code);
                if(request.Method==HttpMethod.Post?existing is not null:existing is null||existing.Revision!=type.Revision)
                    throw new FormatException("Equipment type changed or already exists. Refresh before saving.");
                type.Revision++;equipmentTypes=equipmentTypes.Where(t=>t.Code!=type.Code).Append(type).ToArray();return Ok(type);
            }catch(FormatException ex){return new(HttpStatusCode.BadRequest){Content=JsonContent.Create(new ApiErrorDto(ex.Message))};}
        }
        if(path=="/api/v1/aurora/firebird/record-options")return Ok(new NovaRecordOptions(["KC"],[new(110,"Ready")]){EquipmentTypes=[new(1,"Truck")],TerminalNames=new(){["KC"]="Kansas City"}});
        if(path=="/api/v1/aurora/firebird/drivers")return Ok(new DriverDirectory([],[],["KC"]));
        if(path=="/api/v1/aurora/firebird/records/fleet/new")return Ok(BlankEquipment());
        if(path=="/api/v1/aurora/firebird/records/fleet"&&request.Method==HttpMethod.Get)
            return Ok(new NovaRecordPage(equipmentRecords.Values.Select(r=>new NovaRecordSummary(r.Id,r.Parts[0].Fields.Single(f=>f.Key=="EH_UNIT_ID").Value!,equipmentProfiles.GetValueOrDefault(r.Id)?.EquipmentType?.Description??"Truck","KC","Available")).ToArray(),false));
        if(path.StartsWith("/api/v1/aurora/firebird/records/fleet",StringComparison.Ordinal))
        {
            var id=long.TryParse(path.Split('/').Last(),out var parsed)?parsed:equipmentRecords.Count+100;
            var record=equipmentRecords.GetValueOrDefault(id)??BlankEquipment();
            if(request.Method!=HttpMethod.Get)
            {
                var edit=(await request.Content!.ReadFromJsonAsync<NovaRecordEdit>(ct))!;
                record=record with{Id=id,Title=edit.Values["header"]["EH_UNIT_ID"]!,Revision=Guid.NewGuid().ToString(),Parts=record.Parts.Select(p=>p with{Fields=p.Fields.Select(f=>f with{Value=edit.Values[p.Key].GetValueOrDefault(f.Key)}).ToArray()}).ToArray()};
                equipmentRecords[id]=record;
            }
            return Ok(record);
        }
        if(path.StartsWith("/api/v1/aurora/firebird/equipment/",StringComparison.Ordinal)&&path.EndsWith("/routing-profile"))
        {
            var id=long.Parse(path.Split('/')[6]);
            var profile=equipmentProfiles.GetValueOrDefault(id)??new();
            if(request.Method==HttpMethod.Put)
            {
                var edit=(await request.Content!.ReadFromJsonAsync<EquipmentRoutingProfileEdit>(ct))!;
                profile=new(edit.Profile,profile.Revision+1){EquipmentType=edit.EquipmentType,DefaultDriverId=edit.DefaultDriverId};equipmentProfiles[id]=profile;
            }
            return Ok(profile);
        }
        return null;
    }
}
