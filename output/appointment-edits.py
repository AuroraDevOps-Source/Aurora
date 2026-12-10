from pathlib import Path
def edit(path, changes):
    p=Path(path);s=p.read_text(encoding='utf-8-sig')
    for old,new in changes:
        assert old in s,(path,old)
        s=s.replace(old,new)
    p.write_text(s,encoding='utf-8')

for folder in ('src','tests'):
    for p in Path(folder).rglob('*.cs'):
        if 'obj' in p.parts or 'bin' in p.parts: continue
        s=p.read_bytes()
        if b'OrderHotStore' in s:p.write_bytes(s.replace(b'OrderHotStore',b'OrderRoutingFlagsStore'))

edit('src/Aurora.Contracts/Tms.cs',[('public bool Hot {get;set;}','public bool Hot {get;set;}\n    public bool AppointmentRequired {get;set;}')])
edit('src/Aurora.Contracts/NovaRecords.cs',[
 ('public bool Hot { get; init; }','public bool Hot { get; init; }\n    public bool AppointmentRequired { get; init; }'),
 ('public bool Hot {get;init;}','public bool Hot {get;init;}\n    public bool AppointmentRequired {get;init;}'),
 ('public bool? Hot {get;init;}','public bool? Hot {get;init;}\n    public bool? AppointmentRequired {get;init;}')])
edit('src/Aurora.Modules.Routing/TmsStore.cs',[
 ("ELSE o.routing_hot END,","ELSE o.routing_hot END,\n      'AppointmentRequired',CASE WHEN s.request#>>'{reporting,firebirdSource}' IS NOT NULL THEN COALESCE((SELECT r.appointment_required FROM aurora_order_routing r WHERE r.tenant_id=o.tenant_id\n          AND r.source_key=s.request#>>'{reporting,firebirdSource}' AND o.id IN ('FB-' || r.order_id::text,'FB-P-' || r.order_id::text)),false) ELSE o.routing_appointment_required END,"),
 ('details,routing_hold,routing_hot)','details,routing_hold,routing_hot,routing_appointment_required)'),
 ('CAST(@json AS jsonb),@Hold,@Hot)','CAST(@json AS jsonb),@Hold,@Hot,@AppointmentRequired)'),
 ('routing_hot=@Hot,revision=','routing_hot=@Hot,routing_appointment_required=@AppointmentRequired,revision='),
 ('item.Hot,json=','item.Hot,item.AppointmentRequired,json='),
 ('details.Remove(nameof(TmsOrder.Hot));','details.Remove(nameof(TmsOrder.Hot));\n        details.Remove(nameof(TmsOrder.AppointmentRequired));'),
 ('throw new FormatException(OrderHold.Message(key.Id));','throw new FormatException(OrderHold.Message(key.Id));\n                var order=JsonSerializer.Deserialize<TmsOrder>((await db.QuerySingleAsync<string>(new CommandDefinition(OrderSql+" AND o.source_id=@SourceId AND o.id=@Id",new{tenant.TenantId,key.SourceId,key.Id},tx,cancellationToken:ct))))!;\n                if(OrderAppointment.Missing(order))throw new FormatException(OrderAppointment.Message(key.Id));')])
edit('src/Aurora.Modules.Routing/OrderSyncEntities.cs',[("- 'Hot')","- 'Hot' - 'AppointmentRequired')"),('"Hold","Hot"','"Hold","Hot","AppointmentRequired"')])
edit('src/Aurora.Api/Features/Routing/OrderDocumentImport.cs',[('o.Hot = false;','o.Hot = false; o.AppointmentRequired = false;')])
edit('src/Aurora.Integrations.Nova/FirebirdRoutingSource.OrderRouting.cs',[
 ('bool Hold, bool Hot)','bool Hold, bool Hot, bool AppointmentRequired)'),
 ('revision, hold, hot\n','revision, hold, hot, appointment_required AS AppointmentRequired\n'),
 ('saved?.Hot??false);','saved?.Hot??false,saved?.AppointmentRequired??false);'),
 ('Hot=row.Hot}','Hot=row.Hot,AppointmentRequired=row.AppointmentRequired}'),
 ('var hot=input.Hot??savedRouting?.Hot??false;','var hot=input.Hot??savedRouting?.Hot??false;\n        var appointmentRequired=input.AppointmentRequired??savedRouting?.AppointmentRequired??false;'),
 ('revision,hold,hot)','revision,hold,hot,appointment_required)'),
 ('@receiving,1,@hold,@hot WHERE','@receiving,1,@hold,@hot,@appointmentRequired WHERE'),
 ('input.Revision, hold, hot }','input.Revision, hold, hot, appointmentRequired }'),
 ('hot=@hot,revision=','hot=@hot,appointment_required=@appointmentRequired,revision='),
 ('Hot=hot}','Hot=hot,AppointmentRequired=appointmentRequired}')])
edit('src/Aurora.Integrations.Nova/FirebirdRoutingSource.cs',[
 ('ReceivingTerminal,revision,hold,hot FROM','ReceivingTerminal,revision,hold,hot,appointment_required AS AppointmentRequired FROM'),
 ('ScheduledAt = row.AppointmentFrom is','AppointmentFrom=row.AppointmentFrom is {} apptFrom ? LocalTime(apptFrom) : null, AppointmentTo=row.AppointmentTo is {} apptTo ? LocalTime(apptTo) : null,\n                    ScheduledAt = row.AppointmentFrom is'),
 ('if (row.AppointmentFrom is { } start) report["appointment"]', 'if (row.AppointmentFrom is { } start) report["appointment"]'),
 ('LocalTime(row.AppointmentTo ?? start).ToString("O"), ["confirmed"] = true','row.AppointmentTo is {} end ? LocalTime(end).ToString("O") : null, ["confirmed"] = row.AppointmentTo is not null')])
edit('src/Aurora.Integrations.Nova/FirebirdRoutingSource.Records.cs',[('Hot=routing.GetValueOrDefault(r.Id)?.Hot??false,','Hot=routing.GetValueOrDefault(r.Id)?.Hot??false,AppointmentRequired=routing.GetValueOrDefault(r.Id)?.AppointmentRequired??false,')])
edit('src/Aurora.Modules.Routing/LocalPlanningSnapshot.cs',[('["localRevision"]=order.Revision,','["localRevision"]=order.Revision,["appointmentRequired"]=order.AppointmentRequired,')])

# Every solver path uses the same exclusion: full run, quick update, pinned routes, and all-blocked results.
for path in ['src/Aurora.Contracts/RoutingInput.cs','src/Aurora.Modules.Routing/Optimization/QuickUpdate.cs','src/Aurora.Modules.Routing/Optimization/PlanningRequest.cs','src/Aurora.Modules.Routing/Optimization/ManifestReport.cs','src/Aurora.Modules.Routing/Optimization/DockHoursResult.cs','src/Aurora.Modules.Routing/Optimization/OptimizationService.cs','src/Aurora.Api/Features/Routing/PlanningSessions.cs']:
    p=Path(path);s=p.read_text(encoding='utf-8-sig')
    for method in ['Issue','AllBlocked','RemoveBlocked']:s=s.replace('DockHoursPlanning.'+method,'PlanningEligibility.'+method)
    s=s.replace('No orders have a feasible dock window. No optimization was submitted.','No orders meet the appointment and dock-hour requirements. No optimization was submitted.')
    p.write_text(s,encoding='utf-8')
edit('src/Aurora.Contracts/DockHoursPlanning.cs',[('var report = RoutingInput.ReportOrder(root, id);\n            if (report?[SnapshotKey]', 'var report = RoutingInput.ReportOrder(root, id);\n            if (OrderAppointment.Issue(root,id) is not null) continue;\n            if (report?[SnapshotKey]')])
edit('src/Aurora.Modules.Routing/Optimization/DockHoursResult.cs',[
 ('"Dock hours checked locally"','"Routing eligibility checked locally"'),
 ('["schedulability"]="DOCK_HOURS"','["schedulability"]=OrderAppointment.Issue(request,id) is not null ? "APPOINTMENT_REQUIRED" : "DOCK_HOURS"')])
edit('src/Aurora.Contracts/RoutingInput.cs',[
 ('public DockHoursInfoDto? DockHours {get;init;}','public DockHoursInfoDto? DockHours {get;init;}\n    public bool Required {get;init;}\n    public string? RoutingIssue {get;init;}'),
 ('var appointment = Appointment(ReportOrder(root, orderId));','var appointment = Appointment(ReportOrder(root, orderId));\n        var required=OrderAppointment.Required(root,orderId);\n        if(OrderAppointment.Issue(root,orderId) is {} issue)return new([],false,"Appointment required",false){Required=true,RoutingIssue=issue,DockHours=DockHoursPlanning.Describe(root,orderId)};'),
 ('{DockHours=dock}', '{DockHours=dock,Required=required}')])

edit('src/Aurora.Modules.Routing/OrderWorkspace.cs',[
 ('ValidateHotResult(Guid draftId,string owner,OptimizationResultDto result,CancellationToken ct)','ValidateRoutingResult(Guid draftId,string owner,OptimizationResultDto result,CancellationToken ct,string? acceptedRequest=null)'),
 ('Apply(draft.RequestJson,draft.RequestJson,draft.SourceId,db,tx,ct);\n        OrderHot.RequireScheduled(current', 'Apply(acceptedRequest??draft.RequestJson,draft.RequestJson,draft.SourceId,db,tx,ct);\n        OrderAppointment.RequireRoutable(current,result.Routes);\n        OrderHot.RequireScheduled(current'),
 ('RoutingInput.ReportOrder(exportRoot,orderId)![DockHoursPlanning.SnapshotKey]=', 'foreach(var key in new[]{"appointment","appointmentDetail"})\n                    RoutingInput.ReportOrder(exportRoot,orderId)![key]=RoutingInput.ReportOrder(accepted,orderId)?[key]?.DeepClone();\n                RoutingInput.ReportOrder(exportRoot,orderId)![DockHoursPlanning.SnapshotKey]='),
 ('await new DockHoursStore(factory,tenant).ValidateCommit(draft.RequestJson,exportRequest,assignments.Select(a=>a.Route).ToArray(),firebird.DockHoursSourceKey,db,tx,ct);','var currentFlags=await new OrderRoutingFlagsStore(factory,tenant).Apply(exportRequest,draft.RequestJson,draft.SourceId,db,tx,ct);\n            OrderAppointment.RequireRoutable(currentFlags,assignments.Select(a=>a.Route));\n            await new DockHoursStore(factory,tenant).ValidateCommit(draft.RequestJson,exportRequest,assignments.Select(a=>a.Route).ToArray(),firebird.DockHoursSourceKey,db,tx,ct);')])
edit('src/Aurora.Integrations.Nova/FirebirdRoutingSource.Export.cs',[('OrderHot.RequireScheduled(currentHot,routes);','OrderHot.RequireScheduled(currentHot,routes);\n            OrderAppointment.RequireRoutable(currentHot,routes);')])
edit('src/Aurora.Api/Features/Routing/PlanningSessions.cs',[
 ('OrderHot.RequireScheduled(saved.RequestJson, saved.Result.Routes);','OrderHot.RequireScheduled(saved.RequestJson, saved.Result.Routes);\n            OrderAppointment.RequireRoutable(saved.RequestJson,saved.Result.Routes);'),
 ('Func<Guid,OptimizationResultDto,Task>? validateHot', 'Func<Guid,string,OptimizationResultDto,Task>? validateRouting'),
 ('if (saved.WorkspaceDraftId is { } draftId && validateHot is not null) await validateHot(draftId,candidate.Result);', 'OrderAppointment.RequireRoutable(saved.RequestJson,candidate.Result.Routes);\n            if (saved.WorkspaceDraftId is { } draftId && validateRouting is not null) await validateRouting(draftId,saved.RequestJson,candidate.Result);'),
 ('MissingHotOrders=OrderHot.Missing(s.RequestJson,c.Result.Routes)', 'MissingHotOrders=OrderHot.Missing(s.RequestJson,c.Result.Routes),MissingAppointments=OrderAppointment.InvalidScheduled(s.RequestJson,c.Result.Routes)')])
edit('src/Aurora.Api/Features/Routing/RoutingEndpoints.cs',[('(draft,result)=>workspace.ValidateHotResult(draft,PlanningSessions.Owner(context.User),result,ct)', '(draft,request,result)=>workspace.ValidateRoutingResult(draft,PlanningSessions.Owner(context.User),result,ct,request)')])
edit('src/Aurora.Contracts/PlanningSession.cs',[('public string[] MissingHotOrders {get;init;} = [];','public string[] MissingHotOrders {get;init;} = [];\n    public string[] MissingAppointments {get;init;} = [];')])
edit('src/Aurora.Contracts/PlanningCandidateSelection.cs',[('c.MissingHotOrders.Length == 0','c.MissingHotOrders.Length == 0 && c.MissingAppointments.Length == 0')])
edit('tests/OrderHotChecks/Program.cs',[('ValidateHotResult(', 'ValidateRoutingResult(')])
edit('tests/PlanningSessionChecks/Program.cs',[('(_,_)=>throw new FormatException("Hot changed', '(_,_,_)=>throw new FormatException("Hot changed')])
