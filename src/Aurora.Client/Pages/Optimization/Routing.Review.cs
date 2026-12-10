using Aurora.Contracts;

namespace Aurora.Client.Pages.Optimization;

public partial class Routing
{
    private sealed record ReviewSnapshot(string? SourceJson, OptimizationResultDto? Result,
        ReplanManifest[] IncludedManifests, IReadOnlyList<DroppedOrderDto> LeftOffOrders,
        IReadOnlyList<string> UnscheduledPins, IReadOnlyList<string> MissingHotOrders);

    private ReviewSnapshot? _reviewData;
    private ReviewSnapshot ReviewData
    {
        get
        {
            // Draft edits and accepted results replace these values. Expanding a route,
            // selecting a tab or opening a dialog must reuse the same derived data.
            if (_reviewData is null || _reviewData.SourceJson != _sourceJson || !ReferenceEquals(_reviewData.Result, _result))
                _reviewData = new(_sourceJson, _result,
                    _sourceJson is null ? [] : ManifestReplanning.Included(_sourceJson),
                    _sourceJson is null || _result is null ? [] : PlannerLeftOff.Read(_sourceJson, _result),
                    _sourceJson is null || _result is null ? [] : PlanOrderDecisions.UnscheduledPins(_sourceJson, _result),
                    _sourceJson is null || _result is null ? [] : OrderHot.Missing(_sourceJson, _result.Routes));
            return _reviewData;
        }
    }

    private string? _fleetWarningJson, _fleetWarning;
    private OptimizationResultDto? _fleetWarningResult;
    private string? FleetLimitWarning
    {
        get
        {
            if (_fleetWarningJson != _resultInputJson || !ReferenceEquals(_fleetWarningResult, _result))
            {
                _fleetWarningJson = _resultInputJson;
                _fleetWarningResult = _result;
                _fleetWarning = _resultInputJson is null || _result is null ? null
                    : TypeFleetPlanning.LimitWarning(_resultInputJson == _sourceJson ? PlanRoot : RoutingInput.Parse(_resultInputJson), _result.Routes.Select(r => r.Vehicle));
            }
            return _fleetWarning;
        }
    }
}
