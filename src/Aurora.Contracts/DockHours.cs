using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Aurora.Contracts;

public sealed class DockAddress
{
    public string Address { get; set; } = "";
    public string Address2 { get; set; } = "";
    public string Address3 { get; set; } = "";
    public string City { get; set; } = "";
    public string State { get; set; } = "";
    public string PostalCode { get; set; } = "";
    public string Country { get; set; } = "";
    public static string Normalize(string? value) => Regex.Replace(value?.Trim() ?? "", @"\s+", " ").ToUpperInvariant();
    public string Key => JsonSerializer.Serialize(new[] { Address, Address2, Address3, City, State, PostalCode, Country }.Select(Normalize));
    public string Label => string.Join(", ", new[] { Address, Address2, Address3, City, State, PostalCode, Country }.Where(s => !string.IsNullOrWhiteSpace(s)));
    public void Validate()
    {
        if (new[] { Address, Address2, Address3, City, State, PostalCode, Country }.Any(v => v is null || v.Length > 200)
            || string.IsNullOrWhiteSpace(Address) || string.IsNullOrWhiteSpace(City))
            throw new FormatException("Enter the delivery street address and city. Address fields allow up to 200 characters.");
    }
}

public sealed class DockTimeRange
{
    public string Open { get; set; } = "08:00";
    public string Close { get; set; } = "17:00";
    internal static int Minutes(string value, bool closing = false)
    {
        if (closing && value == "24:00") return 1440;
        if (!TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var clock))
            throw new FormatException("Enter dock hours as HH:mm. Use 24:00 for the end of a day.");
        return clock.Hour * 60 + clock.Minute;
    }
    internal static void Validate(IReadOnlyList<DockTimeRange> ranges)
    {
        if (ranges is null || ranges.Count > 8 || ranges.Any(r => r is null)) throw new FormatException("Use up to eight receiving windows per day.");
        var end = -1;
        foreach (var range in ranges.OrderBy(r => Minutes(r.Open)))
        {
            var start = Minutes(range.Open); var close = Minutes(range.Close, true);
            if (close <= start || start < end) throw new FormatException("Dock windows must end after opening and cannot overlap. Split overnight hours across the two days.");
            end = close;
        }
    }
}

public sealed class DockDay
{
    public DayOfWeek Day { get; set; }
    public List<DockTimeRange> Windows { get; set; } = [];
}
public sealed class DockDateException
{
    public DateOnly Date { get; set; }
    public List<DockTimeRange> Windows { get; set; } = [];
}
public sealed class DockHoursSchedule
{
    public string TimeZoneId { get; set; } = "America/New_York";
    public List<DockDay> Week { get; set; } = Enumerable.Range(0, 7).Select(d => new DockDay { Day = (DayOfWeek)d }).ToList();
    public List<DockDateException> Exceptions { get; set; } = [];
    public void Validate()
    {
        _ = Zone();
        if (Week is null || Week.Count != 7 || Week.Any(d => d is null || !Enum.IsDefined(d.Day)) || Week.Select(d => d.Day).Distinct().Count() != 7)
            throw new FormatException("Provide one dock-hours entry for each day of the week.");
        if (Exceptions is null || Exceptions.Count > 366 || Exceptions.Any(d => d is null || d.Date == default) || Exceptions.Select(d => d.Date).Distinct().Count() != Exceptions.Count)
            throw new FormatException("Use distinct dates for dock-hour exceptions (up to 366 dates).");
        foreach (var day in Week) DockTimeRange.Validate(day.Windows);
        foreach (var day in Exceptions) DockTimeRange.Validate(day.Windows);
    }
    public TimeZoneInfo Zone()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId); }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException)
        { throw new FormatException("Choose a valid time zone for this delivery location."); }
    }
    public IReadOnlyList<DockTimeRange> On(DateOnly date) => Exceptions.SingleOrDefault(e => e.Date == date)?.Windows
        ?? Week.Single(d => d.Day == date.DayOfWeek).Windows;
    public IReadOnlyList<AppointmentWindowDto> Expand(DateTimeOffset from, DateTimeOffset until)
    {
        Validate();
        if (until <= from || until - from > TimeSpan.FromDays(32)) throw new FormatException("Dock hours require a planning horizon of at most 32 days.");
        var zone = Zone();
        var first = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(from, zone).DateTime);
        var last = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(until, zone).DateTime);
        var result = new List<AppointmentWindowDto>();
        for (var day = first; day <= last; day = day.AddDays(1))
        foreach (var window in On(day))
        {
            var start = Boundary(day, DockTimeRange.Minutes(window.Open), zone, true);
            var end = Boundary(day, DockTimeRange.Minutes(window.Close, true), zone, false);
            if (start < from) start = from;
            if (end > until) end = until;
            if (end > start) result.Add(new(start, null, end));
        }
        var merged = new List<AppointmentWindowDto>();
        foreach (var window in result.OrderBy(w=>w.EarliestStart))
        {
            if(merged.Count>0 && merged[^1].LatestEnd==window.EarliestStart) merged[^1]=merged[^1] with {LatestEnd=window.LatestEnd};
            else merged.Add(window);
        }
        return merged;
    }
    private static DateTimeOffset Boundary(DateOnly day, int minutes, TimeZoneInfo zone, bool opening)
    {
        var local = DateTime.SpecifyKind(day.ToDateTime(TimeOnly.MinValue).AddMinutes(minutes), DateTimeKind.Unspecified);
        // A spring-forward boundary moves to the first real local minute. At a repeated
        // fall-back boundary choose the narrower interval, never silently widen access.
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(1);
        var offset = zone.IsAmbiguousTime(local) ? (opening ? zone.GetAmbiguousTimeOffsets(local).Min() : zone.GetAmbiguousTimeOffsets(local).Max()) : zone.GetUtcOffset(local);
        return new(local, offset);
    }
    public string Summary => string.Join("; ", Week.OrderBy(d => ((int)d.Day + 6) % 7).Select(d => $"{d.Day.ToString()[..3]}: {Format(d.Windows)}")) + $" ({TimeZoneId})";
    public static string Format(IEnumerable<DockTimeRange> windows) => windows.Any() ? string.Join(", ", windows.Select(w => $"{w.Open}–{w.Close}")) : "Closed";
}
public sealed class DockHoursLocation
{
    public DockAddress Address { get; set; } = new();
    public DockHoursSchedule Schedule { get; set; } = new();
}
public sealed class CustomerDockHours
{
    public int Revision { get; set; }
    public List<DockHoursLocation> Locations { get; set; } = [];
    public void Validate()
    {
        if (Revision < 0 || Locations is null || Locations.Count > 100 || Locations.Any(l => l?.Address is null || l.Schedule is null))
            throw new FormatException("Use up to 100 delivery locations per customer.");
        foreach (var location in Locations) { location.Address.Validate(); location.Schedule.Validate(); }
        if (Locations.Select(l => l.Address.Key).Distinct().Count() != Locations.Count) throw new FormatException("Each delivery address can have only one dock schedule.");
    }
}
public sealed record DockHoursSnapshot(string CustomerCode, string AddressKey, int Revision, DockHoursSchedule Schedule);
public sealed record DockHoursInfoDto(string Summary, string TimeZoneId, IReadOnlyList<AppointmentWindowDto> Windows, string? Issue);
