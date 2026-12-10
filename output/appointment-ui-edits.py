exec(open('output/appointment-edits.py').read().split("for folder")[0])
edit('src/Aurora.Client/Pages/Orders/TmsOrders.razor',[
 ('@if(o.Hold){<span class="status-badge">Hold</span>}', '@if(o.Hold){<span class="status-badge">Hold</span>}@if(o.AppointmentRequired){<span class="appointment-required-badge">@(OrderAppointment.Missing(o)?"Awaiting appointment":"Appointment required")</span>}'),
 ('<label class="field">Scheduled date/time', '<label class="line-haul-toggle"><input type="checkbox" @bind="e.AppointmentRequired" /><span>Appointment Required</span></label><span class="field-hint">Orders without a confirmed appointment stay off routes, including Hot orders.</span>\n<label class="field">Scheduled date/time')])
edit('src/Aurora.Client/Pages/Shared/NovaRecords.razor',[
 ('@if(row.Hold){<span class="status-badge">Hold</span>}', '@if(row.Hold){<span class="status-badge">Hold</span>}@if(row.AppointmentRequired){<span class="appointment-required-badge">@(OrderAppointment.Missing(row)?"Awaiting appointment":"Appointment required")</span>}'),
 ('<p class="record-hint">Hot orders must ship', '<label class="line-haul-toggle"><input type="checkbox" @bind="_appointmentRequired" disabled="@(_busy || !_routingLoaded)" /><span>Appointment Required</span></label>\n            <p class="record-hint">Orders without a confirmed appointment stay off routes, including Hot orders.</p>\n            <p class="record-hint">Hot orders must ship'),
 ('_hot!=_orderRouting.Hot)', '_hot!=_orderRouting.Hot || _appointmentRequired!=_orderRouting.AppointmentRequired)'),
 ('Hot=_hot}', 'Hot=_hot,AppointmentRequired=_appointmentRequired}'),
 ('including Hold and Hot)', 'including Hold, Hot, and Appointment Required)')])
edit('src/Aurora.Client/Pages/Shared/NovaRecords.OrderRouting.cs',[
 ('_hold, _hot;', '_hold, _hot, _appointmentRequired;'),
 ('_hot=false;', '_hot=false;_appointmentRequired=false;'),
 ('_hot=_orderRouting.Hot;', '_hot=_orderRouting.Hot;_appointmentRequired=_orderRouting.AppointmentRequired;')])
edit('src/Aurora.Client/Pages/Optimization/Routing.razor',[
 ('candidate.MissingHotOrders.Length > 0)" title=', 'candidate.MissingHotOrders.Length > 0 || candidate.MissingAppointments.Length > 0)" title='),
 ('Hot orders missing: @string.Join(", ",candidate.MissingHotOrders)</span>}', 'Hot orders missing: @string.Join(", ",candidate.MissingHotOrders)</span>}@if(candidate.MissingAppointments.Length>0){<span class="appointment-required-badge">Required appointments missing: @string.Join(", ",candidate.MissingAppointments)</span>}'),
 ('@order.Id @if(IsHot(order.Id))', '@order.Id @if(AppointmentIssue(order.Id) is not null){<span class="appointment-required-badge">Awaiting appointment</span>} @if(IsHot(order.Id))')])
edit('src/Aurora.Client/Pages/Optimization/Routing.Planning.cs',[
 ('private bool IsHot(string id)', 'private string? AppointmentIssue(string id)=>_sourceJson is null?null:OrderAppointment.Issue(PlanRoot,id);\n    private bool IsHot(string id)'),
 ('_session.Candidates.Any(c => c.MissingHotOrders.Length > 0)', '_session.Candidates.Any(c => c.MissingHotOrders.Length > 0 || c.MissingAppointments.Length > 0)'),
 ('_error=OrderHot.Message(MissingHotOrders);', '_error=MissingHotOrders.Count>0?OrderHot.Message(MissingHotOrders):"A required appointment is missing. Add the appointment and re-optimize before accepting this plan.";')])
edit('src/Aurora.Client/wwwroot/css/app.css',[('.hot-badge {', '.appointment-required-badge { display:inline-block; margin-left:6px; padding:2px 6px; border-radius:4px; background:#fff3cd; color:#713f12; font-size:11px; font-weight:700; }\n.hot-badge {')])
