using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text;
using System.Security.Cryptography;

namespace Aurora.Contracts;

// Slots identify routes in one plan, never equipment in the operational catalog.
public static class TypeFleetPlanning
{
    // PTV's request limit is shared across types, independent of physical inventory.
    public const int MaximumRouteSlots = 1000;
    public static bool Enabled(JsonObject root) => RoutingInput.Text(root["reporting"]?["fleetMode"]) == "types";
    public static string SlotPrefix(string code) => "TYPE_"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code)))+"_";
    public static string Slot(string code, int index) => $"{SlotPrefix(code)}{index:0000}";
    public static EquipmentTypeDto? Requirement(JsonObject root, string route) =>
        Enabled(root) ? root["reporting"]?["planningTypes"]?[RoutingInput.Text(root["reporting"]?["vehicles"]?[route]?["equipmentType"]) ?? ""]?.Deserialize<EquipmentTypeDto>() : null;
    public static string Label(JsonObject root, string route) => Requirement(root, route) is {} type ? $"{type.Code} · Route {route.Split('_').Last().TrimStart('0')}" : route;
    public static EquipmentTypeDto[] Eligible(EquipmentCatalogDto catalog) => (catalog.PlanningTypes ?? [])
        .Where(t => !t.PowerOnly && t.Weight > 0 && t.Cubes > 0 && t.PerHour >= 0 && t.PerKilometer >= 0).OrderBy(t=>t.Code,StringComparer.Ordinal).ToArray();

    public static IReadOnlyDictionary<string,string> RouteChoices(JsonObject root,IEnumerable<string> usedRoutes)
    {
        var ids=RoutingInput.Items(root["vehicles"]).Select(v=>RoutingInput.Text(v["id"])!).ToArray();
        if(!Enabled(root))return ids.ToDictionary(id=>id,id=>id);
        var used=usedRoutes.Concat((root["reporting"]?["orderDecisions"]?.AsObject()??new()).Select(p=>RoutingInput.Text(p.Value)).Where(s=>s?.StartsWith("truck:")==true).Select(s=>s![6..])).ToHashSet();
        var spare=ids.Where(id=>!used.Contains(id)).GroupBy(id=>RoutingInput.Text(root["reporting"]?["vehicles"]?[id]?["equipmentType"])).Select(g=>g.First()).ToHashSet();
        return ids.Where(id=>used.Contains(id)||spare.Contains(id)).ToDictionary(id=>id,id=>spare.Contains(id)?"New route · "+Requirement(root,id)?.Description:Label(root,id));
    }

    public static string Build(string json, EquipmentCatalogDto catalog)
    {
        var root=RoutingInput.Parse(json);
        var prototype=RoutingInput.Items(root["vehicles"]).FirstOrDefault() ?? throw new FormatException("Choose a route date and operating hours.");
        var start=RoutingInput.Text(prototype["start"]?["earliestStartTime"])??throw new FormatException("Choose a route date.");
        var end=RoutingInput.Text(prototype["end"]?["latestEndTime"])??RoutingInput.Time(JsonValue.Create(start))!.Value.AddHours(12).ToString("O");
        var types=Eligible(catalog);
        if(types.Length==0)throw new FormatException("Configure equipment types with weight, cubic capacity and operating costs before planning.");
        if(types.Length>MaximumRouteSlots)throw new FormatException("Select fewer equipment types for this plan.");
        var slots=Math.Min(Math.Max(1,RoutingInput.Orders(root).Count()),MaximumRouteSlots/types.Length);
        var vehicles=new JsonArray();var metadata=new JsonObject();var saved=new JsonObject();
        foreach(var type in types)
        {
            type.Validate();saved[type.Code]=JsonSerializer.SerializeToNode(type);
            // No route needs to be empty; also respect the provider's total request limit.
            for(var i=1;i<=slots;i++)
            {
                var id=Slot(type.Code,i);
                var vehicle=EquipmentPlanning.Vehicle(type,id,RoutingInput.Text(prototype["start"]?["locationId"])!,
                    start,end);
                vehicle["end"]!["locationId"]=prototype["end"]?["locationId"]?.DeepClone()??prototype["start"]?["locationId"]?.DeepClone();vehicles.Add(vehicle);
                metadata[id]=new JsonObject{["equipmentType"]=type.Code,["gvwrLb"]=type.GvwrLb};
            }
        }
        root["vehicles"]=vehicles;root.Remove("routes");root["reporting"]??=new JsonObject();
        root["reporting"]!["fleetMode"]="types";root["reporting"]!["planningTypes"]=saved;root["reporting"]!["vehicles"]=metadata;
        root["reporting"]!.AsObject().Remove("drivers");root["reporting"]!.AsObject().Remove("unavailableVehicles");
        return root.ToJsonString();
    }

    public static string Apply(string json,EquipmentCatalogDto catalog)
    {
        var root=RoutingInput.Parse(json);var types=Eligible(catalog).ToDictionary(t=>t.Code,StringComparer.Ordinal);
        var snapshot=root["reporting"]?["planningTypes"]?.AsObject()??throw new FormatException("The equipment type snapshot is missing.");
        var slots=Math.Max(1,RoutingInput.Orders(root).Count());var allowed=new Dictionary<string,EquipmentTypeDto>();
        foreach(var entry in snapshot)
        {
            if(!types.TryGetValue(entry.Key,out var type)||!JsonNode.DeepEquals(entry.Value,JsonSerializer.SerializeToNode(type)))
                throw new FormatException($"Equipment type {entry.Key} changed. Start a new plan with its current capacity and costs.");
            for(var i=1;i<=slots;i++)allowed.Add(Slot(type.Code,i),type);
        }
        var seen=new HashSet<string>();var rebuilt=new JsonArray();var reports=new JsonObject();
        var locations=RoutingInput.Items(root["locations"]).Select(l=>RoutingInput.Text(l["id"])).ToHashSet();
        foreach(var vehicle in RoutingInput.Items(root["vehicles"]))
        {
            var id=RoutingInput.Text(vehicle["id"])??"";
            if(!seen.Add(id)||!allowed.TryGetValue(id,out var type))throw new FormatException("Select valid equipment types from this plan.");
            var start=RoutingInput.Text(vehicle["start"]?["locationId"])!;var end=RoutingInput.Text(vehicle["end"]?["locationId"])!;
            if(!locations.Contains(start)||!locations.Contains(end))throw new FormatException("Choose valid start and return locations.");
            var fresh=EquipmentPlanning.Vehicle(type,id,start,RoutingInput.Text(vehicle["start"]?["earliestStartTime"])!,RoutingInput.Text(vehicle["end"]?["latestEndTime"])!);
            fresh["end"]!["locationId"]=end;rebuilt.Add(fresh);reports[id]=new JsonObject{["equipmentType"]=type.Code,["gvwrLb"]=type.GvwrLb};
        }
        if(rebuilt.Count==0)throw new FormatException("Select at least one equipment type.");
        if(rebuilt.Count>MaximumRouteSlots)throw new FormatException("This plan exceeds the optimizer's 1,000 route limit. Select fewer equipment types or plan a smaller batch.");
        root["vehicles"]=rebuilt;root["reporting"]!["vehicles"]=reports;
        return root.ToJsonString();
    }

    public static string? LimitWarning(JsonObject root,IEnumerable<string> usedRoutes)
    {
        if(!Enabled(root))return null;
        var used=usedRoutes.ToHashSet(StringComparer.Ordinal);
        var orders=RoutingInput.Orders(root).Count();
        var exhausted=RoutingInput.Items(root["vehicles"]).GroupBy(v=>Requirement(root,RoutingInput.Text(v["id"])!)?.Code)
            .Where(g=>g.Key is not null && g.Count()<orders && g.All(v=>used.Contains(RoutingInput.Text(v["id"])!))).Select(g=>g.Key).ToArray();
        return exhausted.Length==0?null:$"The optimizer reached its route allocation for {string.Join(", ",exhausted)}. Select fewer equipment types or plan a smaller batch to allow more routes of these types. This is an optimizer limit, not a shortage of actual equipment.";
    }

    public static EquipmentTypeDto FromTemplate(EquipmentTypeTemplate t) => new()
    {
        Code=t.Code,Description=t.Description,Weight=(double?)t.Payload,Cubes=(double?)t.Cubes,
        InteriorLength=(double?)t.InteriorLength,InteriorWidth=(double?)t.InteriorWidth,InteriorHeight=(double?)t.InteriorHeight,
        ExteriorLength=(double?)t.ExteriorLength,ExteriorWidth=(double?)t.ExteriorWidth,ExteriorHeight=(double?)t.ExteriorHeight,
        LengthWithPower=(double?)t.LengthWithPower,Axles=t.Axles,CargoType=t.FreightType,LoadPosition=t.LoadingAccess,
        PerHour=0,PerKilometer=(double?)t.PerMile/1.609344,
        RoutingProfile=t.Profile(),GvwrLb=t.GvwrLb
    };

    public static string? Incompatible(EquipmentTypeDto required,EquipmentTypeDto actual)
    {
        if((actual.PlanningTypeCode??actual.Code)!=(required.PlanningTypeCode??required.Code))return $"Requires {required.PlanningTypeCode??required.Code}. Set the matching equipment type in Fleet Management.";
        if(required.GvwrLb is {} rating && (actual.GvwrLb is null || actual.GvwrLb>rating))return "Verify the truck GVWR and replan for the heavier vehicle.";
        if(actual.PowerOnly||actual.RoutingProfile!=required.RoutingProfile)return "The routing profile differs from the planned equipment type. Replan before assigning this unit.";
        if(!(actual.Weight>=required.Weight)||!(actual.Cubes>=required.Cubes))return "This unit has less capacity than the planned equipment type. Replan with its actual capacity.";
        if(required.Pallets is not null && !(actual.Pallets>=required.Pallets))return "This unit has fewer pallet positions than the planned equipment type.";
        if(actual.MaximumStops is {} limit && (required.MaximumStops is null || limit<required.MaximumStops))return "This unit has a lower stop limit than the planned equipment type.";
        if(required.Categories!=actual.Categories||required.CargoType!=actual.CargoType||required.LoadPosition!=actual.LoadPosition||required.Accessories!=actual.Accessories)return "The unit's freight capabilities differ from the planned equipment type.";
        foreach(var (planned,unit) in new[]{(required.InteriorLength,actual.InteriorLength),(required.InteriorWidth,actual.InteriorWidth),(required.InteriorHeight,actual.InteriorHeight)})
            if(planned is not null && !(unit>=planned))return "Verify the unit's interior dimensions against the planned equipment type.";
        foreach(var (planned,unit) in new[]{(required.ExteriorLength,actual.ExteriorLength),(required.ExteriorWidth,actual.ExteriorWidth),(required.ExteriorHeight,actual.ExteriorHeight),(required.LengthWithPower,actual.LengthWithPower)})
            if(planned is not null && !(unit<=planned))return "The unit's road dimensions exceed or have not been verified against the planned type. Replan before assigning it.";
        return null;
    }
}
