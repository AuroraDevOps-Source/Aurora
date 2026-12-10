using System.Net.Http.Json;
using Aurora.Contracts;

namespace Aurora.Client.Pages.Shared;

public partial class NovaRecords
{
    bool _lineHaul, _routingLoaded, _hold, _hot, _appointmentRequired;
    string _receivingTerminal = "";
    NovaOrderRouting _orderRouting = new(null, 0);
    TerminalDto[] _routingTerminals = [];
    long[] _bulkOrderIds = [];
    DockAddress DockAddressFor(string key)
    {
        var values=_values[key];
        return new(){Address=values.GetValueOrDefault("OPS_ADDR1")??"",Address2=values.GetValueOrDefault("OPS_ADDR2")??"",Address3=values.GetValueOrDefault("OPS_ADDR3")??"",City=values.GetValueOrDefault("OPS_CITY")??"",State=values.GetValueOrDefault("OPS_STATE")??"",PostalCode=values.GetValueOrDefault("OPS_ZIP")??"",Country=values.GetValueOrDefault("OPS_COUNTRY")??""};
    }

    async Task LoadOrderRouting()
    {
        _routingLoaded=false;_lineHaul=false;_hold=false;_hot=false;_appointmentRequired=false;_receivingTerminal="";_orderRouting=new(null,0);
        if(Kind!="orders")return;
        using var nodes=await Http.GetAsync("api/v1/aurora/firebird/terminals");
        await Check(nodes);_routingTerminals=await nodes.Content.ReadFromJsonAsync<TerminalDto[]>() ?? [];
        if(!_new)
        {
            using var routing=await Http.GetAsync($"api/v1/aurora/firebird/orders/{_record!.Id}/routing");
            await Check(routing);_orderRouting=(await routing.Content.ReadFromJsonAsync<NovaOrderRouting>())!;
        }
        _lineHaul=_orderRouting.ReceivingTerminal is not null;
        _hold=_orderRouting.Hold;_hot=_orderRouting.Hot;_appointmentRequired=_orderRouting.AppointmentRequired;
        _receivingTerminal=_orderRouting.ReceivingTerminal ?? "";
        _routingLoaded=true;
    }
    void OpenBulkConsignee()=>_bulkOrderIds=_selectedOrders.Order().ToArray();
    async Task CloseBulkConsignee()
    {
        _bulkOrderIds=[];ClearOrderSelection();await Load();
    }
}
