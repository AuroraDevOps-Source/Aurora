using Aurora.Contracts;
using Aurora.Modules.Routing;
using System.Text.Json;
using System.Text.Json.Nodes;

internal static class TerminalLegChecks
{
    public static void Run(Action<bool,string> check,Action<Action,string> reject)
    {
        NovaTerminalLane[] lanes=[new("LAX","TAC","SFO",null),new("SFO","TAC",null,null),new("LAX","DFW",null,null),new("LAX","CLT","DFW",null),new("DFW","CLT",null,null)];
        check(NovaTerminalLeg.Next("LAX","TAC",lanes)=="SFO","Nova VIA selects next terminal");
        check(NovaTerminalLeg.Next("SFO","TAC",lanes)=="TAC","Nova routing is evaluated again at the next leg");
        check(NovaTerminalLeg.Next("TAC","TAC",lanes) is null,"arrival enables final delivery or consolidation");
        check(NovaTerminalLeg.Next("LAX","DFW",lanes)=="DFW","blank VIA routes direct");
        check(NovaTerminalLeg.Next(" lax ","clt",lanes)=="DFW","terminal codes are normalized");
        check(NovaTerminalLeg.Next("LAX",null,lanes) is null,"missing service terminal preserves local legacy orders");
        reject(()=>NovaTerminalLeg.Next("LAX","TAC",[new("LAX","TAC","SFO",null),new("SFO","TAC","LAX",null)]),"cyclic VIA routing is rejected");
        reject(()=>NovaTerminalLeg.Next("LAX","TAC",[lanes[0],lanes[0]]),"ambiguous Nova lanes require review");
        var request=JsonNode.Parse("""{"orders":{"deliveries":[{"id":"A"}]},"vehicles":[{"start":{"earliestStartTime":"2030-01-03T08:00:00Z"}}],"reporting":{}}""")!;
        request["reporting"]!["replanManifests"]=JsonSerializer.SerializeToNode(new[]{new ReplanManifest(1,"rev",["A"],new(2030,1,1))});
        var delivery=request.ToJsonString();
        reject(()=>ManifestReplanning.Protect(delivery,delivery),"delivery manifests retain planning date restriction");
        request["reporting"]!["lineHaulTo"]="TAC";
        var transfer=request.ToJsonString();
        check(ManifestReplanning.Included(ManifestReplanning.Protect(transfer,transfer)).Length==1,"linehaul keeps existing manifest across planning dates");
        var forged=RoutingInput.Parse(delivery);forged["reporting"]!["lineHaulTo"]="TAC";
        reject(()=>ManifestReplanning.Protect(delivery,forged.ToJsonString()),"client cannot bypass delivery dates by claiming linehaul");
        var metadata=new CustomerConsolidation("C","ADDR","VAN",100,10,true,[]){BillTo="B"};
        check(ManifestNotes.Consolidation(ManifestNotes.WithConsolidation("",metadata))?.BillTo=="B","consolidation metadata retains Bill To separately from consignee");
    }
}
