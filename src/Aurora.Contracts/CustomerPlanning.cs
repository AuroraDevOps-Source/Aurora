using System.Text.Json.Nodes;

namespace Aurora.Contracts;

public sealed class CustomerPlanning
{
    public int Revision { get; set; }
    public string ShipmentType { get; set; } = "";
    public string DeliveryService { get; set; } = "";
    public string PickupService { get; set; } = "";
    public bool Consolidation { get; set; }
    public string EquipmentType { get; set; } = "";
    public decimal? MaximumWeight { get; set; }
    public decimal? MaximumCubes { get; set; }
    public bool KeepDeliveriesTogether { get; set; }
    public decimal? EstimatedCubesPerPiece { get; set; }
    public double? FixedServiceMinutes {get;set;}
    public string? LearningBasis {get;set;}
    public bool RequireTwic {get;set;}
    public bool RequireDoc {get;set;}
    public bool RequireNcic {get;set;}
    public bool RequireHazmat {get;set;}
    public IEnumerable<string> RequiredCredentials()
    {
        if(RequireTwic)yield return "TWIC";
        if(RequireDoc)yield return "DOC";
        if(RequireNcic)yield return "NCIC";
        if(RequireHazmat)yield return "Hazmat";
    }
    public double? SetupMinutes { get; set; }
    public double? MinutesPerPiece { get; set; }
    public double? MinutesPerCube { get; set; }
    public int ServiceSeconds(int fallback,decimal? pieces,decimal? pounds,decimal? cubes,double? learnedRate)
    {
        var quantity=LearningBasis switch {"piece"=>pieces,"lb"=>pounds,_=>null};
        double? handling=null;
        if(learnedRate is >0 && quantity is >0)handling=learnedRate.Value*(double)quantity;
        else if((MinutesPerPiece is not null || MinutesPerCube is not null)
            && (MinutesPerCube is not >0 || cubes is >0) && (MinutesPerPiece is not >0 || pieces is >0))
            handling=(MinutesPerPiece??0)*(double)(pieces??0)+(MinutesPerCube??0)*(double)(cubes??0);
        if(handling is null && FixedServiceMinutes is null)return fallback;
        var minutes=(FixedServiceMinutes??0)+(handling??0);
        if(!double.IsFinite(minutes)||minutes>1440)throw new FormatException("Check the customer service estimate. It exceeds 24 hours.");
        return (int)Math.Ceiling(minutes*60);
    }
    public double? LearnRate(IEnumerable<(double Minutes,double Quantity)> visits)
    {
        var fixedPart=(FixedServiceMinutes??0)+(SetupMinutes??0);
        var rates=visits.Where(v=>v.Quantity>0 && v.Minutes>fixedPart && v.Minutes<=1440)
            .Select(v=>(v.Minutes-fixedPart)/v.Quantity).Order().ToArray();
        return rates.Length<3?null:(rates[(rates.Length-1)/2]+rates[rates.Length/2])/2;
    }
    public void Validate()
    {
        var shipment=string.IsNullOrEmpty(ShipmentType)?"Unknown":ShipmentType;
        if((shipment!="Unknown" && !FreightVocabulary.BillTypes.Contains(shipment))
            || !StopDwell.Allowed("Delivery",shipment,DeliveryService)
            || !StopDwell.Allowed("Pickup",shipment,PickupService))
            throw new FormatException("Choose compatible shipment and service defaults.");
        if (new[]{MaximumWeight,MaximumCubes,EstimatedCubesPerPiece}.Any(v=>v is <=0))
            throw new FormatException("Capacities and cube estimates must be greater than zero when provided.");
        if(LearningBasis is not (null or "" or "piece" or "lb"))throw new FormatException("Choose a service time basis.");
        if (new[]{FixedServiceMinutes,SetupMinutes,MinutesPerPiece,MinutesPerCube}.Any(v=>v is {} n && (!double.IsFinite(n)||n<0||n>1440)))
            throw new FormatException("Service times must be between zero and 1,440 minutes.");
        if(Consolidation && (string.IsNullOrWhiteSpace(EquipmentType)||MaximumWeight is null||MaximumCubes is null))
            throw new FormatException("Choose consolidation equipment with weight and cubic capacities.");
    }
    public decimal? PlanningCubes(decimal? actual,decimal? pieces) => actual is >0 ? actual : EstimatedCubesPerPiece is {} estimate && pieces is >0 ? estimate*pieces : null;
}

public static class CustomerPlanningRequest
{
    // Run after appointment preparation: group only locations whose complete visit
    // restrictions match, preserving separate tasks and original order identities.
    public static string GroupLocations(string json)
    {
        var root=RoutingInput.Parse(json);
        var locations=RoutingInput.Items(root["locations"]).ToDictionary(l=>RoutingInput.Text(l["id"])!);
        var groups=new Dictionary<string,JsonObject>(StringComparer.Ordinal);
        foreach(var order in RoutingInput.Orders(root))
        {
            var id=RoutingInput.Text(order["id"])!;
            var report=RoutingInput.ReportOrder(root,id);
            if(RoutingInput.Text(report?["destinationKey"]) is not {} key)continue;
            var task=RoutingInput.CustomerTask(order)!;
            if(!locations.TryGetValue(RoutingInput.Text(task["locationId"])!,out var location))continue;
            var signature=(JsonObject)location.DeepClone();signature.Remove("id");
            // Task-specific slot references are meaningful only within their location.
            var groupKey=key+":"+signature.ToJsonString()+":"+task["timeSlotIds"]?.ToJsonString();
            if(!groups.TryGetValue(groupKey,out var shared)){groups[groupKey]=location;shared=location;}
            task["locationId"]=RoutingInput.Text(shared["id"]);
            if(report?["keepTogether"]?.GetValue<bool>()==true)
            {
                shared["stopProperties"]??=new JsonObject();
                shared["stopProperties"]!["taskAggregation"]="REQUIRED";
            }
        }
        PlannerEdits.RemoveUnusedLocations(root);
        return root.ToJsonString();
    }
}
