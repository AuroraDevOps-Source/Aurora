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

    private void CloseOrderEditor() { _editingOrder = _editingNativeOrder = null; }
}
