using System.Net;
using System.Net.Http.Json;
using Aurora.Contracts;

public sealed partial class PreviewHttp
{
    private CustomerDockHours? dockHours;
    private async Task<HttpResponseMessage?> DockHoursPreview(HttpRequestMessage request,CancellationToken ct)
    {
        if(request.RequestUri!.AbsolutePath!="/api/v1/aurora/customers/DOCK_PREVIEW/dock-hours")return null;
        if(dockHours is null)
        {
            var schedule=new DockHoursSchedule();
            foreach(var day in schedule.Week.Where(d=>d.Day is not (DayOfWeek.Saturday or DayOfWeek.Sunday)))
                day.Windows=day.Day==DayOfWeek.Friday?[new(){Open="08:00",Close="12:00"}]:[new(){Open="08:00",Close="12:00"},new(){Open="13:00",Close="16:00"}];
            schedule.Exceptions.Add(new(){Date=new(2026,12,25)});
            dockHours=new(){Revision=1,Locations=[new(){Address=new(){Address="1200 Commerce Drive",City="Pittsburgh",State="PA",PostalCode="15222",Country="US"},Schedule=schedule}]};
        }
        if(request.Method==HttpMethod.Put)
        {
            var edit=(await request.Content!.ReadFromJsonAsync<CustomerDockHours>(ct))!;
            try{edit.Validate();if(edit.Revision!=dockHours.Revision)throw new FormatException("Dock hours changed. Reload them.");}
            catch(FormatException e){return new(HttpStatusCode.BadRequest){Content=JsonContent.Create(new ApiErrorDto(e.Message))};}
            edit.Revision++;dockHours=edit;
        }
        return new(HttpStatusCode.OK){Content=JsonContent.Create(dockHours)};
    }
}
