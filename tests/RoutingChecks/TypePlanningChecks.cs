using System.Text.Json;
using System.Text.Json.Nodes;
using Aurora.Contracts;
using Aurora.Modules.Routing;

static class TypePlanningChecks
{
    public static void Run(Action<bool,string> check,Action<Action,string> reject)
    {
        var box=new EquipmentTypeDto{Code="BOX",Description="Box truck",Weight=10000,Cubes=1000,PerHour=10,PerKilometer=1};
        var big=new EquipmentTypeDto{Code="SEMI",Description="Trailer rig",Weight=40000,Cubes=4000,PerHour=20,PerKilometer=2,RoutingProfile="USA_8_SEMITRAILER_5AXLE"};
        var catalog=new EquipmentCatalogDto([],[]){PlanningTypes=[box,big]};
        check(new[]{"53 TDRY","BOX:A/B","équipement",new string('漢',80)}.All(code=>System.Text.RegularExpressions.Regex.IsMatch(TypeFleetPlanning.Slot(code,1),"^[a-zA-Z0-9_-]{1,200}$")),"route identifiers satisfy PTV's pattern for spaces, punctuation and Unicode type names");
        check(TypeFleetPlanning.Slot("A B",1)!=TypeFleetPlanning.Slot("A_B",1),"different type codes cannot collapse into the same route identifier");
        var input="""{"locations":[{"id":"DEPOT","latitude":28,"longitude":-82}],"vehicles":[{"id":"DATE_SEED","start":{"locationId":"DEPOT","earliestStartTime":"2030-01-01T06:00:00-05:00"}}],"orders":{"deliveries":[{"id":"1"},{"id":"2"}]},"reporting":{"terminal":"TPA"}}""";
        var built=RoutingInput.Parse(FleetPlanning.Build(input,catalog));
        check(RoutingInput.Items(built["vehicles"]).Count()==4,"as-needed fleet offers a route slot per order and type without physical equipment");
        check(TypeFleetPlanning.Requirement(built,TypeFleetPlanning.Slot("BOX",1))?.Weight==10000,"route slots retain the equipment type snapshot");
        var large=RoutingInput.Parse(input);large["orders"]!["deliveries"]=new JsonArray(Enumerable.Range(1,600).Select(i=>(JsonNode)new JsonObject{["id"]=i.ToString()}).ToArray());
        large=RoutingInput.Parse(TypeFleetPlanning.Build(large.ToJsonString(),catalog));
        check(RoutingInput.Items(large["vehicles"]).Count()==1000,"as-needed fleet stays within provider request limit");
        check(TypeFleetPlanning.LimitWarning(large,Enumerable.Range(1,500).Select(i=>TypeFleetPlanning.Slot("BOX",i)))?.Contains("optimizer limit")==true,"provider exhaustion is distinguished from actual equipment availability");
        var id=TypeFleetPlanning.Slot("BOX",1);var slot=RoutingInput.Items(built["vehicles"]).First(v=>RoutingInput.Text(v["id"])==id);
        slot["constraints"]!["maximumLoads"]![0]!["value"]=999999;
        var canonical=RoutingInput.Parse(FleetPlanning.ApplySavedFleet(built.ToJsonString(),catalog,"TPA"));
        check(canonical["vehicles"]![0]!["constraints"]!["maximumLoads"]![0]!["value"]!.GetValue<double>()==10000,"server rebuilds capacities from saved types after browser edits");
        box.Weight=9000;reject(()=>FleetPlanning.ApplySavedFleet(built.ToJsonString(),catalog,"TPA"),"changed equipment type requires replanning");box.Weight=10000;
        var fabricated=(JsonObject)built.DeepClone();fabricated["vehicles"]![0]!["id"]="PHYSICAL-TRUCK";
        reject(()=>FleetPlanning.ApplySavedFleet(fabricated.ToJsonString(),catalog,"TPA"),"physical unit cannot be injected into a type plan");
        var none=(JsonObject)built.DeepClone();none["vehicles"]=new JsonArray();reject(()=>FleetPlanning.ApplySavedFleet(none.ToJsonString(),catalog,"TPA"),"an equipment type must be selected");
        var actual=JsonSerializer.Deserialize<EquipmentTypeDto>(JsonSerializer.Serialize(box))!;actual.Code="NOVA-123";actual.PlanningTypeCode="BOX";
        check(TypeFleetPlanning.Incompatible(box,actual) is null,"dispatch accepts a matching physical unit");
        actual.Cubes=900;check(TypeFleetPlanning.Incompatible(box,actual) is not null,"dispatch rejects lower-capacity units");actual.Cubes=1000;
        actual.RoutingProfile=big.RoutingProfile;check(TypeFleetPlanning.Incompatible(box,actual) is not null,"dispatch rejects a different routing profile");actual.RoutingProfile=box.RoutingProfile;
        actual.PlanningTypeCode="SEMI";check(TypeFleetPlanning.Incompatible(box,actual) is not null,"dispatch rejects the wrong equipment type");
        var receipt="Aurora routing export v1 "+new string('A',64);
        var notes=ManifestNotes.WithEquipment(ManifestNotes.WithTripUntil(ManifestNotes.SetPlanningLock(receipt,true),new(2030,1,2)),box);
        notes=ManifestNotes.Write(notes,"Deliver at rear door");
        check(ManifestNotes.EquipmentRequirement(notes)?.Code=="BOX"&&ManifestNotes.Read(notes)=="Deliver at rear door"&&ManifestNotes.Receipt(notes)==receipt&&ManifestNotes.OptimizationLocked(notes)&&ManifestNotes.TripUntil(notes)==new DateOnly(2030,1,2),"manifest notes preserve hidden type requirements, export receipt and trip metadata");
        check(ManifestNotes.EquipmentRequirement(ManifestNotes.WithReceipt(notes,receipt))?.Code=="BOX","export retries preserve equipment type metadata");
        reject(()=>ManifestNotes.Write(notes,"Aurora equipment type v1 {}"),"dispatcher cannot replace equipment requirements through notes");
        check(ManifestNotes.EquipmentRequirement(ManifestNotes.WithEquipment(notes,null)) is null&&ManifestNotes.Read(ManifestNotes.WithEquipment(notes,null))=="Deliver at rear door","legacy manifest notes remain compatible");
    }
}
