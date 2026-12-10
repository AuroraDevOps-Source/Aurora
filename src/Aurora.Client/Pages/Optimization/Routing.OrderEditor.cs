using Aurora.Contracts;
using System.Net.Http.Json;

namespace Aurora.Client.Pages.Optimization;

public partial class Routing
{
    private string? _editingOrder, _editingNativeOrder;
    private bool _localOrderEditor;

    async Task OpenOrderEditor(string id)
    {
        try
        {
            _localOrderEditor = (await Http.GetFromJsonAsync<WorkspaceMode>("api/v1/synchronization/mode"))!.Local;
            _editingNativeOrder = PlanRoot["reporting"]?["orders"]?[id]?["nativeOrderId"]?.ToString();
            _editingOrder = id;
        }
        catch (Exception ex) { _error = "Could not open the order editor. " + ex.Message; }
    }

    private async Task CloseOrderEditor()
    {
        _editingOrder = _editingNativeOrder = null;
        if (WorkspaceDraftId is not { } draft || _sourceJson is null || _workspaceFinished || _planCancelled) return;
        try
        {
            var current = await Http.GetFromJsonAsync<OrderDraftDto>($"api/v1/aurora/drafts/{draft}");
            if (current is null) return;
            var latest = RoutingInput.Parse(current.RequestJson); var root = RoutingInput.Parse(_sourceJson);
            var changed = false;
            foreach (var order in RoutingInput.Orders(root))
            {
                var id = RoutingInput.Text(order["id"])!;
                foreach(var flag in new[]{"hot","appointmentRequired"})
                {
                    var value=RoutingInput.ReportOrder(latest,id)?[flag]?.GetValue<bool>()??false;
                    if(value==(RoutingInput.ReportOrder(root,id)?[flag]?.GetValue<bool>()??false))continue;
                    RoutingInput.ReportOrder(root,id)![flag]=value;changed=true;
                }
            }
            if (changed)
            {
                SetInput(root.ToJsonString(),_sourceName,preserveResult:true);
                _setupMessage = "Order routing requirements updated. Re-optimize before creating manifests.";
            }
        }
        catch (Exception ex) { _error = "Could not refresh order flags. Reopen this plan before continuing. " + ex.Message; _completedSessionId=null; }
    }
}
