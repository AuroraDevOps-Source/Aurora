namespace Aurora.Contracts;

public sealed record EquipmentRoutingProfile(string Profile = "USA_5_DELIVERY", int Revision = 0)
{
    public InteriorMeasurements? Interior {get;init;}
    public int? GvwrLb {get;init;}
    public long? DefaultDriverId {get;init;}
    public EquipmentTypeTemplate? EquipmentType {get;init;}
}
public sealed record EquipmentRoutingProfileEdit(string Profile, int Revision, string EquipmentRevision)
{
    public InteriorMeasurements? Interior {get;init;}
    public int? GvwrLb {get;init;}
    public long? DefaultDriverId {get;init;}
    public bool SetGvwr {get;init;}
    public bool SetDefaultDriver {get;init;}
    public EquipmentTypeTemplate? EquipmentType {get;init;}
}

public sealed record InteriorMeasurements(decimal? Length,decimal? Width,decimal? Height)
{
    public EquipmentTypeTemplate AsDimensions()=>new(){InteriorLength=Length,InteriorWidth=Width,InteriorHeight=Height};
    public void Restore(Dictionary<string,string?> fields)
    {
        var dimensions=AsDimensions();
        var native=dimensions.Fields(true);
        foreach(var pair in dimensions.Fields().Where(p=>p.Key.StartsWith("EH_INT_")))
            if(EquipmentTypeTemplate.SameNumber(fields.GetValueOrDefault(pair.Key),native[pair.Key]))fields[pair.Key]=pair.Value;
    }
}

public static class EquipmentRoutingProfiles
{
    public static readonly IReadOnlyDictionary<string,string> Choices = new Dictionary<string,string>
    {
        ["USA_1_PICKUP"] = "Pickup truck",
        ["USA_5_DELIVERY"] = "Delivery / box truck",
        ["USA_8_SEMITRAILER_5AXLE"] = "Tractor / trailer - 5 axles"
    };

    public static void Validate(string profile)
    {
        if (!Choices.ContainsKey(profile ?? "")) throw new FormatException("Select a valid routing profile.");
    }
}
