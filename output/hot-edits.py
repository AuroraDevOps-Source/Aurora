from pathlib import Path

def edit(path, changes):
    p=Path(path)
    s=p.read_text(encoding='utf-8-sig')
    for old,new in changes:
        assert old in s, (path,old)
        s=s.replace(old,new)
    p.write_text(s,encoding='utf-8')

edit('src/Aurora.Api/Features/Routing/OrderDocumentImport.cs', [('o.Hold = false;', 'o.Hold = false;o.Hot=false;')])
edit('src/Aurora.Integrations.Nova/FirebirdRoutingSource.OrderRouting.cs', [
 ('int Revision, bool Hold)', 'int Revision, bool Hold, bool Hot)'),
 ('revision, hold\n', 'revision, hold, hot\n'),
 ('saved?.Hold??false);', 'saved?.Hold??false,saved?.Hot??false);'),
 ('{Hold=row.Hold}', '{Hold=row.Hold,Hot=row.Hot}'),
 ('var hold=input.Hold??savedRouting?.Hold??false;', 'var hold=input.Hold??savedRouting?.Hold??false;\n        var hot=input.Hot??savedRouting?.Hot??false;'),
 ('revision,hold)', 'revision,hold,hot)'),
 ('@receiving,1,@hold WHERE', '@receiving,1,@hold,@hot WHERE'),
 ('input.Revision, hold }', 'input.Revision, hold, hot }'),
 ('hold=@hold,revision=', 'hold=@hold,hot=@hot,revision='),
 ('{Hold=hold}', '{Hold=hold,Hot=hot}')])
edit('src/Aurora.Integrations.Nova/FirebirdRoutingSource.cs', [('ReceivingTerminal,revision,hold FROM', 'ReceivingTerminal,revision,hold,hot FROM')])
edit('src/Aurora.Integrations.Nova/FirebirdRoutingSource.Records.cs', [('Hold=routing.GetValueOrDefault(r.Id)?.Hold??false', 'Hold=routing.GetValueOrDefault(r.Id)?.Hold??false,Hot=routing.GetValueOrDefault(r.Id)?.Hot??false')])
edit('src/Aurora.Modules.Routing/OrderWorkspace.cs', [
 ('selected=await new DockHoursStore', 'selected=await new OrderHotStore(factory,tenant).Apply(selected,selected,input.SourceId,ct);\n        selected=await new DockHoursStore'),
 ('rebuilt=await new DockHoursStore(factory,tenant).Apply(rebuilt,draft.RequestJson,source,ct);', 'rebuilt=await new OrderHotStore(factory,tenant).Apply(rebuilt,draft.RequestJson,draft.SourceId,ct);\n            rebuilt=await new DockHoursStore(factory,tenant).Apply(rebuilt,draft.RequestJson,source,ct);'),
 ('rebuilt=await new DockHoursStore(factory,tenant).Apply(rebuilt,draft.RequestJson,firebird,ct);', 'rebuilt=await new OrderHotStore(factory,tenant).Apply(rebuilt,draft.RequestJson,draft.SourceId,ct);\n        rebuilt=await new DockHoursStore(factory,tenant).Apply(rebuilt,draft.RequestJson,firebird,ct);'),
 ('ManifestReplanning.ValidateResult(draft.RequestJson,assignments.Select(a=>a.Route));', 'var currentHot=await new OrderHotStore(factory,tenant).Apply(draft.RequestJson,draft.RequestJson,draft.SourceId,db,tx,ct);\n        OrderHot.RequireScheduled(currentHot,assignments.Select(a=>a.Route));\n        ManifestReplanning.ValidateResult(draft.RequestJson,assignments.Select(a=>a.Route));')])
edit('src/Aurora.Contracts/PlanOrderDecisions.cs', [
 ('if (!routed.Contains(id) && Get(root, id) == "")', 'if (!OrderHot.IsHot(root, id) && !routed.Contains(id) && Get(root, id) == "")'),
 ('root["reporting"] ??= new JsonObject();', 'OrderHot.RequireIncluded(root, orderId, decision);\n        root["reporting"] ??= new JsonObject();'),
 ('if (decision is Excluded or LeftOff)', 'OrderHot.RequireIncluded(root, id, decision);\n            if (decision is Excluded or LeftOff)')])
edit('src/Aurora.Modules.Routing/Optimization/ManifestReport.cs', [('DockHoursPlanning.RemoveBlocked(root);', 'OrderHot.ApplySolverPriority(root);\n        DockHoursPlanning.RemoveBlocked(root);')])
edit('src/Aurora.Contracts/PlanningSession.cs', [('public sealed record PlanningCandidateDto(string Id, DateTimeOffset Time, RunSummaryDto Summary);', 'public sealed record PlanningCandidateDto(string Id, DateTimeOffset Time, RunSummaryDto Summary)\n{\n    public string[] MissingHotOrders {get;init;} = [];\n}')])
edit('src/Aurora.Contracts/PlanningCandidateSelection.cs', [('.Where(c => double.IsFinite', '.Where(c => c.MissingHotOrders.Length == 0)\n        .Where(c => double.IsFinite')])
edit('src/Aurora.Api/Features/Routing/PlanningSessions.cs', [
 ('var unscheduledPins = PlanOrderDecisions.UnscheduledPins', 'OrderHot.RequireScheduled(saved.RequestJson, saved.Result.Routes);\n            var unscheduledPins = PlanOrderDecisions.UnscheduledPins'),
 ('if (!PtvClient.IsTerminal(saved.Status) && saved.ProviderId is not null)', 'var missingHot = OrderHot.Missing(saved.RequestJson, candidate.Result.Routes);\n            if (missingHot.Length > 0) return Error(409, OrderHot.Message(missingHot));\n            if (!PtvClient.IsTerminal(saved.Status) && saved.ProviderId is not null)'),
 ('new PlanningCandidateDto(c.Id,c.Time,c.Result.Summary!)', 'new PlanningCandidateDto(c.Id,c.Time,c.Result.Summary!){MissingHotOrders=OrderHot.Missing(s.RequestJson,c.Result.Routes)}')])
