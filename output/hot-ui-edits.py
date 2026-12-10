exec(open('output/hot-edits.py').read().split("edit('src/Aurora.Api/")[0])

edit('src/Aurora.Client/Pages/Shared/EditGridRow.razor', [('class="editable-grid-row"', 'class="editable-grid-row @Class"'), ('[Parameter] public bool Disabled', '[Parameter] public string? Class { get; set; }\n    [Parameter] public bool Disabled')])
edit('src/Aurora.Client/Pages/Orders/TmsOrders.razor', [
 ('<EditGridRow Disabled=', '<EditGridRow Class="@(o.Hot ? "hot-order" : null)" Disabled='),
 ('<strong>@o.Id</strong></td>', '<strong>@o.Id</strong>@if(o.Hot){<span class="hot-badge">Hot</span>}</td>'),
 ('<span>Hold</span></label>', '<span>Hold</span></label>\n<label class="line-haul-toggle"><input type="checkbox" @bind="e.Hot" /><span>Hot</span></label><span class="field-hint">Hot orders must ship in the selected plan. Hold still blocks routing.</span>')])
edit('src/Aurora.Client/Pages/Shared/NovaRecords.razor', [
 ('<EditGridRow Disabled=', '<EditGridRow Class="@(row.Hot ? "hot-order" : null)" Disabled='),
 ('<strong>@row.Number</strong></td>', '<strong>@row.Number</strong>@if(row.Hot){<span class="hot-badge">Hot</span>}</td>'),
 ('<span>Hold</span></label>', '<span>Hold</span></label>\n            <label class="line-haul-toggle"><input type="checkbox" @bind="_hot" disabled="@(_busy || !_routingLoaded)" /><span>Hot</span></label>\n            <p class="record-hint">Hot orders must ship in the selected plan. Hold still blocks routing.</p>'),
 ('_hold!=_orderRouting.Hold)', '_hold!=_orderRouting.Hold || _hot!=_orderRouting.Hot)'),
 ('{Hold=_hold}', '{Hold=_hold,Hot=_hot}'),
 ('including Hold)', 'including Hold and Hot)')])
edit('src/Aurora.Client/Pages/Shared/NovaRecords.OrderRouting.cs', [
 ('_routingLoaded, _hold;', '_routingLoaded, _hold, _hot;'),
 ('_hold=false;', '_hold=false;_hot=false;'),
 ('_hold=_orderRouting.Hold;', '_hold=_orderRouting.Hold;_hot=_orderRouting.Hot;')])
edit('src/Aurora.Client/Pages/Optimization/PlanOrderControl.razor', [
 ('title="Remove from plan" aria-label="Remove @OrderId from plan" disabled="@Disabled"', 'title="@(_hot ? "Hot orders must ship" : "Remove from plan")" aria-label="Remove @OrderId from plan" disabled="@(Disabled || _hot)"'),
 ('private bool _choosing;', 'private bool _choosing, _hot;'),
 ('Decision = PlanOrderDecisions.Get(root, OrderId);', 'Decision = PlanOrderDecisions.Get(root, OrderId);\n        _hot = OrderHot.IsHot(root, OrderId);')])
edit('src/Aurora.Client/Pages/Optimization/Routing.Review.cs', [
 ('IReadOnlyList<string> UnscheduledPins);', 'IReadOnlyList<string> UnscheduledPins, IReadOnlyList<string> MissingHotOrders);'),
 ('PlanOrderDecisions.UnscheduledPins(_sourceJson, _result));', 'PlanOrderDecisions.UnscheduledPins(_sourceJson, _result),\n                    _sourceJson is null || _result is null ? [] : OrderHot.Missing(_sourceJson, _result.Routes));')])
edit('src/Aurora.Client/Pages/Optimization/Routing.Planning.cs', [
 ('private int AcceptedRoutes =>', 'private IReadOnlyList<string> MissingHotOrders => ReviewData.MissingHotOrders;\n    private bool IsHot(string id) => _sourceJson is not null && OrderHot.IsHot(PlanRoot,id);\n    private int AcceptedRoutes =>'),
 ('if (best is null) { _error = "The search finished without a usable route distance. Reconnect to retry retrieving the result."; return false; }', '''if (best is null)
                    {
                        if (_session.Result is { } incomplete && _session.Candidates.Any(c => c.MissingHotOrders.Length > 0))
                        {
                            await UsePlan(incomplete,id);
                            _completedSessionId=null;
                            _error=OrderHot.Message(MissingHotOrders);
                        }
                        else _error = "The search finished without a usable route distance. Reconnect to retry retrieving the result.";
                        return false;
                    }''')])
edit('src/Aurora.Client/Pages/Optimization/Routing.razor', [
 ('UnscheduledPins.Count > 0 ||', 'MissingHotOrders.Count > 0 || UnscheduledPins.Count > 0 ||'),
 ('disabled="@_accepting" @onclick="()=>AcceptCandidate(candidate.Id)"', 'disabled="@(_accepting || candidate.MissingHotOrders.Length > 0)" title="@(candidate.MissingHotOrders.Length > 0 ? OrderHot.Message(candidate.MissingHotOrders) : null)" @onclick="()=>AcceptCandidate(candidate.Id)"'),
 ('Accept</button></td></tr>', 'Accept</button>@if(candidate.MissingHotOrders.Length > 0){<span class="hot-badge">Hot orders missing: @string.Join(", ",candidate.MissingHotOrders)</span>}</td></tr>'),
 ('@if (UnscheduledPins.Count > 0)', '@if (MissingHotOrders.Count > 0)\n{\n    <p class="alert" role="alert">@OrderHot.Message(MissingHotOrders)</p>\n}\n@if (UnscheduledPins.Count > 0)'),
 ('{ <tr><td>@order.Id</td><td>@order.Name</td></tr> }', '{ <tr class="@(IsHot(order.Id) ? "hot-order" : null)"><td>@order.Id @if(IsHot(order.Id)){<span class="hot-badge">Hot</span>}</td><td>@order.Name</td></tr> }'),
 ('<tr @key="pro.ProNumber">', '<tr @key="pro.ProNumber" class="@(IsHot(pro.ProNumber) ? "hot-order" : null)">'),
 ('@pro.ProNumber</button></td>', '@pro.ProNumber</button>@if(IsHot(pro.ProNumber)){<span class="hot-badge">Hot</span>}</td>'),
 ('<tr @key="order.OrderId">', '<tr @key="order.OrderId" class="@(IsHot(order.OrderId) ? "hot-order" : null)">'),
 ('@order.OrderId</button></td>', '@order.OrderId</button>@if(IsHot(order.OrderId)){<span class="hot-badge">Hot · must ship</span>}</td>')])
