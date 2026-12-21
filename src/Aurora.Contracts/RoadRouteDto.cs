namespace Aurora.Contracts;

public sealed record RoadPointDto(double Latitude, double Longitude);
public sealed record RoadRouteRequestDto(List<RoadPointDto> Points, string Profile);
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
