using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aurora.Contracts;

public sealed record DwellInput
{
    public string Kind { get; init; } = "Delivery";
    public string Shipment { get; set; } = "Unknown";
    public string Service { get; set; } = "";
    public string Product { get; set; } = "";
    public double? ProductMinutes { get; set; }
    public int? Pallets { get; set; }
    public decimal? Pieces { get; init; }
    public decimal? Cubes { get; init; }
    public int? CustomerSeconds { get; init; }
    public int? SetupSeconds { get; init; }
    public int FallbackSeconds { get; init; } = 900;
    public bool Liftgate { get; set; }
    public bool Inside { get; set; }
    public bool HaulAway { get; set; }
    public bool Elevator { get; set; }
    public bool LongCarry { get; set; }
    public bool Sort { get; set; }
    public int Flights { get; set; }
    public int ExtraHeavyUnits { get; set; }
}

public record DwellEstimate(string Rule, int SetupSeconds, int TaskSeconds, string Basis)
{
    public double Minutes => (SetupSeconds + TaskSeconds) / 60d;
}

public static class StopDwell
{
    // Aurora Standard Truck Dwell Time Allocations v1.1, sections 2–5 and 7.
    public static readonly Dictionary<string,double> Delivery = new()
    {
        ["Parcel residential"]=5.5, ["Parcel signature"]=10, ["Parcel multiple"]=20,
        ["Simple LTL"]=22.5, ["Dock"]=30, ["Palletized"]=45, ["Heavy dock"]=67.5,
        ["Inside"]=45, ["Hand unload"]=67.5, ["Liftgate"]=90, ["Live unload"]=90,
        ["Reefer"]=135, ["Drop and hook"]=30,
        ["WG1 Threshold"]=15, ["WG2 Room of choice"]=30, ["WG3 Unpack"]=40,
        ["WG4 Assembly"]=60, ["WG5 Installation"]=90, ["WG6 Installation and haul-away"]=120,
        ["WG7 Room setup"]=150, ["WG8 Major installation"]=210
    };
    public static readonly Dictionary<string,double> Pickup = new()
    {
        ["Simple LTL"]=25, ["Dock"]=30, ["Live load"]=90, ["Drop and hook"]=22.5, ["Non-dock"]=75
    };
    public static readonly Dictionary<string,double> Terminal = new()
    {
        ["Quick turn"]=30, ["Active cross-dock"]=45, ["Terminal transfer"]=105,
        ["Interline"]=105, ["Cartage node"]=480, ["Relay"]=1080, ["Bonded warehouse"]=270, ["Drayage"]=75
    };
    public static readonly Dictionary<string,double> Products = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Mattress"]=20, ["Mattress with foundation"]=32.5, ["Chair"]=27.5, ["Recliner"]=27.5,
        ["Sofa"]=37.5, ["TV"]=37.5, ["Wall mounted TV"]=90, ["Sectional"]=60,
        ["Dining set"]=45, ["Appliance"]=60, ["Gym equipment"]=90, ["Bedroom suite"]=90,
        ["Pool table"]=135, ["Kitchen"]=180
    };
    public static Dictionary<string,double> Standards(string kind) => kind switch
    {
        "Pickup"=>Pickup, "Delivery"=>Delivery, "Terminal"=>Terminal,
        _=>throw new FormatException("Choose a valid stop type.")
    };
    public static bool Allowed(string kind,string shipment,string service)
    {
        if(service=="")return true;
        if(!Standards(kind).ContainsKey(service))return false;
        if(kind=="Terminal" || shipment=="Unknown")return true;
        if(service.StartsWith("WG"))return shipment is "White Glove" or "LTL" or "FTL";
        if(shipment=="White Glove" && kind=="Delivery")return false;
        if(service.StartsWith("Parcel"))return shipment=="Small Parcel";
        if(service is "Live load" or "Live unload" or "Reefer" or "Drop and hook")return shipment=="FTL";
        return shipment!="Small Parcel" && (shipment!="FTL" || service=="Non-dock");
    }
    public static DwellEstimate Calculate(DwellInput input)
    {
        var standards=Standards(input.Kind);
        if(input.Pallets is <0 || input.Flights<0 || input.ExtraHeavyUnits<0 ||
           input.SetupSeconds is <0 || input.CustomerSeconds is <0 || input.FallbackSeconds<0)
            throw new FormatException("Dwell quantities and times cannot be negative.");
        if(!Allowed(input.Kind,input.Shipment,input.Service))
            throw new FormatException("Choose a service compatible with this shipment and stop.");
        var pickup=input.Kind=="Pickup";
        var terminal=input.Kind=="Terminal";
        var service=input.Service;
        if(service=="")
            service=terminal ? "Terminal transfer" : input.Shipment switch
            {
                "FTL"=>pickup?"Live load":"Live unload",
                "Small Parcel" when !pickup=>input.Pieces>1?"Parcel multiple":"Parcel signature",
                "White Glove" when !pickup=>"WG1 Threshold",
                _=> "Dock"
            };
        var wg=service.StartsWith("WG");
        var minutes=standards[service];
        var basis=new List<string>();
        if(!terminal && input.Service=="" && input.CustomerSeconds is int customer)
        {
            service="Customer rate";
            minutes=customer/60d;
            wg=false;
        }
        else if(service=="Dock" && input.Pallets is >0)
            minutes=input.Pallets switch { <=2=>30, <=6=>45, _=>60 };
        else if(input.Service=="" && input.Shipment=="Unknown" && input.Pallets is not >0 && !terminal)
        {
            service="Unclassified fallback";
            minutes=input.FallbackSeconds/60d;
        }
        basis.Add($"{service} {minutes:0.##}");
        if(input.ProductMinutes is {} overrideMinutes && (!double.IsFinite(overrideMinutes) || overrideMinutes<0 || overrideMinutes>1440))
            throw new FormatException("Product time must be between 0 and 1440 minutes.");
        var product=input.ProductMinutes??Products.GetValueOrDefault(input.Product);
        if(wg && product>minutes)
        {
            basis.Add($"{input.Product} minimum {product}");
            minutes=product;
        }
        // A per-piece or cube estimate describes the same work as the standard.
        // Use the longer estimate rather than billing the same handling twice.
        if(!terminal && input.Service!="" && input.CustomerSeconds is int rate && rate>minutes*60)
        {
            minutes=rate/60d;
            basis.Add($"Customer minimum {minutes:0.##}");
        }
        // Split out common dock overhead. A complete customer setup replaces the standard allowance.
        var setup=terminal ? minutes : service is "Dock" or "Palletized" or "Heavy dock" or "Simple LTL" ? 20 : 0;
        var task=minutes-setup;
        void Add(string label,double value)
        {
            if(value<=0)return;
            task+=value;
            basis.Add($"{label} +{value}");
        }
        if(!terminal)
        {
            if(input.Liftgate && service is not ("Liftgate" or "Non-dock"))Add("Liftgate",17.5);
            if(input.Inside && !wg && service is not ("Inside" or "Non-dock"))Add("Inside",25);
            if(input.HaulAway && !service.StartsWith("WG6"))Add("Haul-away",22.5);
            if(input.Sort)Add("Sort",22.5);
            if(input.Elevator)Add("Elevator",7.5);
            if(input.LongCarry)Add("Long carry",15);
            Add("Stairs",12.5*input.Flights);
            Add("Extra heavy units",15d*input.ExtraHeavyUnits);
            if(input.SetupSeconds is int custom)
            {
                basis.Add($"Setup {custom/60d:0.##} replaces {setup}");
                setup=custom/60d;
            }
        }
        if(setup+task>1440)throw new FormatException("Planned dwell exceeds 24 hours.");
        return new(service,(int)Math.Round(setup*60),(int)Math.Round(task*60),string.Join(", ",basis));
    }

    public static string Edit(string json,string id,DwellInput input)
    {
        var root=RoutingInput.Parse(json);
        DockHoursPlanning.Restore(root);
        var report=RoutingInput.ReportOrder(root,id) ?? throw new FormatException("Order unavailable.");
        var tasks=RoutingInput.Orders(root).Select(o=>RoutingInput.CustomerTask(o)!).ToList();
        var order=RoutingInput.Orders(root).Single(o=>RoutingInput.Text(o["id"])==id);
        var task=RoutingInput.CustomerTask(order)!;
        var key=RoutingInput.Text(task["locationId"]);
        var location=RoutingInput.Items(root["locations"]).Single(l=>RoutingInput.Text(l["id"])==key);
        if(input.Kind=="Terminal" && RoutingInput.Text(root["reporting"]?["lineHaulEndLocation"])==key)
        {
            foreach(var other in RoutingInput.Orders(root))
            {
                var member=RoutingInput.ReportOrder(root,RoutingInput.Text(other["id"])!);
                if(member?["dwellInput"]?.Deserialize<DwellInput>() is not {Kind:"Terminal"} original)continue;
                Apply(location,RoutingInput.CustomerTask(other)!,member,original with {Service=input.Service});
            }
            return root.ToJsonString();
        }
        if(tasks.Count(t=>RoutingInput.Text(t["locationId"])==key)>1)
        {
            location=(JsonObject)location.DeepClone();
            var isolated="DWELL_"+Guid.NewGuid().ToString("N");
            location["id"]=isolated;
            task["locationId"]=isolated;
            root["locations"]!.AsArray().Add(location);
        }
        Apply(location,task,report,input);
        return root.ToJsonString();
    }

    public static void Apply(JsonObject location, JsonObject task, JsonObject report, DwellInput input)
    {
        var estimate=Calculate(input);
        location["stopProperties"]??=new JsonObject();
        location["stopProperties"]!["preparationDuration"]=estimate.SetupSeconds;
        task["duration"]=estimate.TaskSeconds;
        report["dwellInput"]=JsonSerializer.SerializeToNode(input);
        report["dwellEstimate"]=JsonSerializer.SerializeToNode(estimate);
        report["billType"]=input.Shipment;
    }
}
