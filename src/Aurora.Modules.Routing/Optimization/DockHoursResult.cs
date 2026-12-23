using System.Text.Json.Nodes;
using Aurora.Contracts;

namespace Aurora.Modules.Routing.Optimization;

public static class DockHoursResult
{
    public static PtvRun EmptyRun() => new(null,"SUCCEEDED",new(200,"Routing eligibility checked locally","""
        {"status":"SUCCEEDED","routes":[],"unscheduledOrders":[],"metrics":{"numberOfRoutes":0,"numberOfScheduledOrders":0,"numberOfUnscheduledOrders":0}}
        """),TimeSpan.Zero);
    // Enrich the display copy only. The raw provider response remains unchanged.
    public static string IncludeBlocked(string responseJson,string requestJson)
    {
        var request=RoutingInput.Parse(requestJson);var response=RoutingInput.Parse(responseJson);
        var blocked=RoutingInput.Orders(request).Select(o=>RoutingInput.Text(o["id"])!).Where(id=>PlanningEligibility.Issue(request,id) is not null).ToArray();
        if(blocked.Length==0)return responseJson;
        response["unscheduledOrders"]??=new JsonArray();var missing=response["unscheduledOrders"]!.AsArray();
        var existing=RoutingInput.Items(missing).Select(o=>RoutingInput.Text(o["id"])).ToHashSet();var added=0;
        foreach(var id in blocked)
            if(existing.Add(id)) { missing.Add(new JsonObject{["id"]=id,["schedulability"]=OrderAppointment.Issue(request,id) is not null ? "APPOINTMENT_REQUIRED" : PlanningEligibility.RoadIssue(request,id) is not null ? "RESTRICTED_ROAD_ACCESS" : "DOCK_HOURS",["details"]=new JsonArray(new JsonObject{["reason"]=PlanningEligibility.Issue(request,id)})});added++; }
        response["metrics"]??=new JsonObject();
        response["metrics"]!["numberOfUnscheduledOrders"]=(response["metrics"]!["numberOfUnscheduledOrders"]?.GetValue<int>()??0)+added;
        return response.ToJsonString();
    }
}
