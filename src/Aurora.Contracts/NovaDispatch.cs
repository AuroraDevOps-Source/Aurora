namespace Aurora.Contracts;

public sealed record NovaDispatchEdit(string Revision, long DriverId, long TruckId);
public sealed record NovaManifestNotesEdit(string Revision, string Notes);
public sealed record NovaManifestStatusEdit(string Revision, string StatusCode, long DriverId, long TruckId, DateTime? OccurredAt);
public sealed record NovaManifestHistory(DateTime? RecordedAt, DateTime? OccurredAt, string Operator, string PreviousStatus, string Status);
public sealed record NovaDispatchOption(long Id, string Name, string Terminal, string? Unavailable)
{
    public long? AssignedTruckId { get; init; }
    public long? DefaultDriverId { get; init; }
}
public sealed record NovaDispatchDocument(long ManifestId, string Revision, string Status, DateTime? Date,
    string Terminal, long? DriverId, long? TruckId, long? PlannedTruckId, string? PlannedTruck,
    bool CanEdit, bool Dispatched, DateTime? DispatchedAt, NovaDispatchOption[] Drivers,
    NovaDispatchOption[] Trucks, string[] Issues)
{
    public EquipmentTypeDto? RequiredEquipmentType {get;init;}
    public long? PlannedDriverId {get;init;}
    public ConsolidationProgress? Consolidation {get;init;}
    public string StatusCode { get; init; } = "";
    public string ManifestType { get; init; } = "Delivery";
    public string Origin { get; init; } = "";
    public string Destination { get; init; } = "";
    public string Notes { get; init; } = "";
    public bool CanEditNotes { get; init; }
    public bool OptimizationLocked { get; init; }
    public int OrderCount { get; init; }
    public RouteSummaryDto? PlannedRoute { get; init; }
    public string[] AllowedStatuses { get; init; } = [];
    public DateTime? DepartedAt { get; init; }
    public DateTime? ClosedAt { get; init; }
    public string TimeZone { get; init; } = "";
    public string? CloseIssue { get; init; }
    public NovaManifestHistory[] History { get; init; } = [];

    // These are suggestions only. Dispatch revalidates the chosen pair under lock on save.
    public long? SuggestedTruck(long driverId)
    {
        var driver = Drivers.FirstOrDefault(d => d.Id == driverId);
        if (!CanEdit || driver is not { Unavailable: null } || !SameTerminal(driver)) return null;
        var matches = Trucks.Where(t => t.Unavailable is null && SameTerminal(t) &&
            (PlannedTruckId is null || t.Id == PlannedTruckId) &&
            (t.Id == driver.AssignedTruckId || t.DefaultDriverId == driver.Id)).Take(2).ToArray();
        if (matches is not [var truck] ||
            driver.AssignedTruckId is > 0 && driver.AssignedTruckId != truck.Id ||
            truck.DefaultDriverId is > 0 && truck.DefaultDriverId != driver.Id) return null;
        return truck.Id;
    }

    public long? SuggestedDriver(long truckId)
    {
        var truck = Trucks.FirstOrDefault(t => t.Id == truckId);
        if (!CanEdit || truck is not { Unavailable: null } || !SameTerminal(truck)) return null;
        var matches = Drivers.Where(d => d.Unavailable is null && SameTerminal(d) &&
            (PlannedDriverId is null || d.Id == PlannedDriverId) &&
            (d.Id == truck.DefaultDriverId || d.AssignedTruckId == truck.Id)).Take(2).ToArray();
        if (matches is not [var driver] ||
            truck.DefaultDriverId is > 0 && truck.DefaultDriverId != driver.Id ||
            driver.AssignedTruckId is > 0 && driver.AssignedTruckId != truck.Id) return null;
        return driver.Id;
    }

    private bool SameTerminal(NovaDispatchOption option) =>
        !string.IsNullOrWhiteSpace(Terminal) && string.Equals(option.Terminal, Terminal, StringComparison.OrdinalIgnoreCase);

    public bool CanAssign(long driverId, long truckId) => CanEdit && AllowedStatuses.Contains("ASG") &&
        Issues.Length == 0 && driverId > 0 && truckId > 0 &&
        (PlannedTruckId is null || PlannedTruckId == truckId) &&
        (PlannedDriverId is null || PlannedDriverId == driverId) &&
        Drivers.Any(d => d.Id == driverId && d.Unavailable is null) &&
        Trucks.Any(t => t.Id == truckId && t.Unavailable is null);
}
