using System.Text.Json.Nodes;

namespace Aurora.Contracts;

public static class OrderAppointment
{
    public static bool Required(JsonObject root,string id)=>RoutingInput.ReportOrder(root,id)?["appointmentRequired"]?.GetValue<bool>()==true;
    public static string Message(string id)=>$"Order {id} requires an appointment. Add a confirmed appointment with a valid start and end before routing it.";
    public static bool Valid(DateTimeOffset? start,DateTimeOffset? end)=>start is {Year:>1} && end is {Year:>1} && end>=start;
    public static bool Valid(DateTime? start,DateTime? end)=>start is {Year:>1} && end is {Year:>1} && end>=start;
    public static bool Missing(TmsOrder order)=>order.AppointmentRequired && !Valid(order.AppointmentFrom,order.AppointmentTo);
    // Nova historically uses a lone start timestamp for a fixed-time appointment.
    public static bool Missing(NovaRecordSummary order)=>order.AppointmentRequired && !Valid(order.AppointmentFrom,order.AppointmentTo??order.AppointmentFrom);
    public static string? Issue(JsonObject root,string id)
    {
        if(!Required(root,id))return null;
        var appointment=RoutingInput.Appointment(RoutingInput.ReportOrder(root,id));
        try
        {
            if(appointment is not null && RoutingInput.Confirmed(appointment)==true && Valid(
                RoutingInput.Time(RoutingInput.Get(appointment,"blockBegin")??RoutingInput.Get(appointment,"start")),
                RoutingInput.Time(RoutingInput.Get(appointment,"blockEnd")??RoutingInput.Get(appointment,"end"))))return null;
        }
        catch(FormatException){ /* Invalid or incomplete appointments cannot release required freight. */ }
        return Message(id);
    }
    public static string[] InvalidScheduled(string json,IEnumerable<RouteSummaryDto> routes)
    {
        var root=RoutingInput.Parse(json);
        return routes.SelectMany(r=>r.Pros).Select(p=>p.ProNumber).Distinct(StringComparer.Ordinal).Where(id=>Issue(root,id) is not null).ToArray();
    }
    public static void RequireRoutable(string json,IEnumerable<RouteSummaryDto> routes)
    {
        if(InvalidScheduled(json,routes).FirstOrDefault() is {} id)throw new FormatException(Message(id));
    }
}
