using Aurora.Contracts;
using Microsoft.Extensions.Options;

namespace Aurora.Modules.Routing.Optimization;

/// <summary>
/// Runs a PTV optimization and turns its raw response into the shape the Optimization
/// screen renders. Ported from the PTV tester: the parsing in RunSummary / RouteDetailExtractor /
/// ManifestReportExtractor is what makes PTV's output legible, and is kept intact deliberately.
/// </summary>
public sealed class OptimizationService(IOptions<PtvSettings> settings)
{
    private readonly PtvSettings _settings = settings.Value;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_settings.ApiKey);

    public async Task<OptimizationResultDto> OptimizeAsync(
        string fileName,
        string requestJson,
        CancellationToken cancellationToken,
        string? previousResult = null)
    {
        // A root-level reporting sidecar carries display fields PTV does not accept. Keep the
        // uploaded JSON for report enrichment and send only the canonical request to PTV.
        requestJson = CustomerPlanningRequest.GroupLocations(MultiDayPlanning.ApplyRest(RoutingInput.Prepare(PlanOrderDecisions.Prepare(requestJson))));
        if (previousResult is not null) requestJson = QuickUpdate.Prepare(requestJson, previousResult);
        requestJson = await RoadAccess.CheckAsync(requestJson, _settings, cancellationToken);
        var ptvRequestJson = ManifestReportExtractor.RemoveReportingSidecar(requestJson);

        if(PlanningEligibility.AllBlocked(requestJson))return Describe(fileName,requestJson,DockHoursResult.EmptyRun(),["No orders passed the routing checks. See Left off for details. No optimization was submitted."]);

        var log = new List<string>();
        if (previousResult is not null)
            log.Add($"Quick update: {RoutingInput.Items(RoutingInput.Parse(requestJson)["routes"]).Count()} previous routes seeded; {QuickUpdate.CalculationSeconds}s calculation budget.");
        using var client = new PtvClient(_settings);
        var run = await client.RunAsync(ptvRequestJson, line => log.Add(line), cancellationToken);

        return Describe(fileName, requestJson, run, log);
    }

    public static OptimizationResultDto Describe(string fileName, string requestJson, PtvRun run, IReadOnlyList<string>? messages = null)
    {
        var log = messages ?? [];
        var ptvRequestJson = ManifestReportExtractor.RemoveReportingSidecar(requestJson);
        RunSummaryDto? summary = null;
        IReadOnlyList<RouteSummaryDto> routeDtos = [];
        IReadOnlyList<DroppedOrderDto> droppedDtos = [];
        IReadOnlyList<string> notes = [];
        IReadOnlyList<string> requestFacts = [];
        IReadOnlyList<string> stopAudit = [];
        var optimizedAt = DateTimeOffset.UtcNow;
        var terminal = "Not provided";
        string? summaryError = null;
        string? detailWarning = null;

        try
        {
            var displayResponse=DockHoursResult.IncludeBlocked(run.Response.Body,requestJson);
            var parsed = RunSummary.Parse(displayResponse, requestJson, 1, $"PTV · {fileName}");
            var detail = RouteDetailExtractor.ExtractPtv(displayResponse, requestJson);
            var manifest = ManifestReportExtractor.ExtractPtv(displayResponse, requestJson);
            optimizedAt = manifest.OptimizedAt;
            terminal = manifest.Terminal;

            var detailsByVehicle = detail.Routes
                .GroupBy(route => route.Vehicle, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

            summary = new RunSummaryDto(
                parsed.Record.Status, parsed.Record.RoutesUsed, parsed.Record.VehiclesOffered,
                parsed.Record.Scheduled, parsed.Record.Unscheduled, parsed.Record.Km,
                parsed.Record.DriveSeconds, parsed.Record.Cost, parsed.Record.Violations,
                parsed.Record.Orders, parsed.Record.Locations, parsed.Record.CostPerOrder,
                parsed.Record.KmPerOrder, parsed.Record.OrdersPerRoute, parsed.Record.CapacityLabel);

            routeDtos = parsed.Routes.Select(route =>
            {
                manifest.Routes.TryGetValue(route.Vehicle, out var manifestRoute);
                return new RouteSummaryDto(
                    route.Vehicle, route.Orders, route.Stops, route.Km, route.DriveSeconds,
                    route.Cost, route.LoadUtil, route.TimeUtil,
                    terminal,
                    manifestRoute?.BudgetedSeconds,
                    manifestRoute?.EstimatedSeconds ?? route.DriveSeconds,
                    manifestRoute?.Stops ?? route.Stops,
                    manifestRoute?.Units,
                    manifestRoute?.Weight,
                    manifestRoute?.Cubes,
                    manifestRoute?.Pros.Select(pro => new ManifestProDto(
                        pro.ProNumber, pro.StopNumber, pro.ShipToName, pro.Address1, pro.City,
                        pro.State, pro.PostalCode, pro.Units, pro.Weight, pro.Cubes, pro.BillType,
                        pro.AllottedStopSeconds, pro.Latitude, pro.Longitude, pro.Appointment, pro.Arrival, pro.Departure) { WorkType=pro.WorkType }).ToList() ?? [],
                    detailsByVehicle.TryGetValue(route.Vehicle, out var detailRoute)
                        ? detailRoute.Stops.Select(stop => new RouteStopDto(
                            stop.LocationId, stop.Latitude, stop.Longitude, stop.Arrival, stop.Departure,
                            stop.IsDepot, stop.OrderIds)).ToList()
                        : [],
                    manifestRoute?.Departure,
                    manifestRoute?.Return);
            }).ToList();

            droppedDtos = detail.Dropped.Select(order =>
            {
                manifest.Dropped.TryGetValue(order.OrderId, out var pro);
                return new DroppedOrderDto(
                    order.OrderId,
                    pro?.Latitude ?? order.Latitude,
                    pro?.Longitude ?? order.Longitude,
                    pro?.Reason ?? order.Reason,
                    pro?.ShipToName ?? "Not provided",
                    pro?.Address1 ?? "Not provided",
                    pro?.City ?? string.Empty,
                    pro?.State ?? string.Empty,
                    pro?.PostalCode ?? string.Empty,
                    pro?.Units,
                    pro?.Weight,
                    pro?.Cubes,
                    pro?.BillType ?? "Not provided",
                    pro?.AllottedStopSeconds,
                    pro?.Appointment) { WorkType=pro?.WorkType??"Delivery" };
            }).ToList();

            notes = parsed.Notes;
            requestFacts = RunSummary.DescribeRequest(requestJson, "PTV");
            stopAudit = RunSummary.ReconcileStops(run.Response.Body, requestJson);
            detailWarning = detail.Unavailable;
            var roadCount = droppedDtos.Count(o => o.Reason.StartsWith("Restricted road access (", StringComparison.Ordinal));
            if (roadCount > 0)
                detailWarning = $"PTV reported restricted road access for {roadCount} {(roadCount == 1 ? "order" : "orders")}. See Left off for the affected stops and reasons. " + detailWarning;
        }
        catch (Exception ex)
        {
            // A result PTV returned is still worth showing even if the summary could not be read.
            summaryError = ex.Message;
        }

        return new OptimizationResultDto(
            fileName, run.OptimizationId, optimizedAt, terminal, run.Status ?? "UNKNOWN",
            run.Response.StatusCode, run.Response.StatusLine, run.Elapsed.TotalSeconds, run.TimedOut,
            summary, routeDtos, droppedDtos, notes, requestFacts, stopAudit, log,
            run.Response.Body, summaryError, detailWarning);
    }
}
