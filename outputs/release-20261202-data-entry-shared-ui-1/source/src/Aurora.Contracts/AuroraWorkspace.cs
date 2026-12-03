namespace Aurora.Contracts;

public sealed record OrderSourceDto(Guid Id, string Name);
public sealed record OpenOrderDraftDto(Guid Id, string Name, int OrderCount);
public sealed record WorkspaceOrderDto(string Id, DateTimeOffset ScheduledAt, string Customer, string City, string Status);
// ShipDate with DepartAt/ReturnBy ("HH:mm") replaces every truck's shift in the new draft.
public sealed record CreateOrderDraftDto(Guid SourceId, string[] OrderIds, DateOnly? ShipDate = null, string? DepartAt = null, string? ReturnBy = null, string? Batch = null, Guid? ToTerminalId = null, DateOnly? ReturnDate = null, TripRestRules? RestRules = null, string? DriverCostBasis = null);
public sealed record OrderDraftDto(Guid Id, Guid SourceId, string FileName, string RequestJson, bool Finished, string Batch = PlanningBatch.General, bool Cancelled = false);
// Vehicles limits which optimized routes become manifests; the rest return to Ready to Route.
public sealed record FinishOrderDraftDto(Guid SessionId, string[]? Vehicles = null);
public sealed record SavedManifestDto(Guid Id, Guid DraftId, string Vehicle, DateTimeOffset CreatedAt, RouteSummaryDto Route, ManifestDetailsDto? Details = null, int Revision = 0)
{
    public string? Number { get; init; }
}
public sealed record SeedOrdersDto(string Name, string RequestJson);

public sealed record WorkspaceTenantDto(Guid Id, string Name);

public sealed class ManifestDetailsDto
{
    public EquipmentTypeDto? RequiredEquipmentType {get;set;}
    public string? PlanningRouteId {get;set;}
    public string BillToCode { get; set; } = "";
    public string BillToName { get; set; } = "";
    public string Carrier { get; set; } = "";
    public string Driver { get; set; } = "";
    public long? DriverId {get;set;}
    public DateTime? StatusOccurredAt {get;set;}
    public string? SourceReadOnlyReason {get;set;}
    public DateOnly? ReturnDate {get;set;}
    public bool OptimizationLocked {get;set;}
    public string Trailer { get; set; } = "";
    public string OriginTerminal { get; set; } = "";
    public string DestinationTerminal { get; set; } = "";
    public string Direction { get; set; } = "Outbound";
    public DateOnly? ManifestDate { get; set; }
    public string Notes { get; set; } = "";
    public void Validate()
    {
        if (Direction is not ("Outbound" or "Inbound")) throw new FormatException("Choose Inbound or Outbound.");
        if (new[] { BillToCode, BillToName, Carrier, Driver, Trailer, OriginTerminal, DestinationTerminal }.Any(s => s is null || s.Length > 200) || Notes is null || Notes.Length > 4000)
            throw new FormatException("Fields allow up to 200 characters; notes allow 4,000.");
    }
}
public sealed record UpdateManifestDto(ManifestDetailsDto Details, int Revision);
