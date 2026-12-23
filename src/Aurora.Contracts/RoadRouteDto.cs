namespace Aurora.Contracts;

public sealed record RoadPointDto(double Latitude, double Longitude);
public sealed record RoadRouteRequestDto(List<RoadPointDto> Points, string Profile, int? GvwrLb=null)
{
    public static string WeightQuery(int? pounds)
    {
        if(pounds is null)return "";
        if(pounds is <=0 or >2000000)throw new FormatException("Invalid GVWR in pounds.");
        var kg=(int)Math.Ceiling(pounds.Value*0.45359237m);
        return FormattableString.Invariant($"&vehicle[totalPermittedWeight]={kg}&vehicle[totalTechnicallyPermittedWeight]={kg}");
    }
}
public sealed record RoadDirectionDto(string Description, double Latitude, double Longitude);
public sealed record RoadRestrictionDto(string Description, double Latitude, double Longitude, List<RoadPointDto> Points)
{
    public int? FromWaypointIndex { get; init; }
}
public sealed record RoadRouteDto(List<RoadPointDto> Points, List<RoadDirectionDto> Directions)
{
    public bool Violated { get; init; }
    public List<RoadRestrictionDto> Restrictions { get; init; } = [];
}
