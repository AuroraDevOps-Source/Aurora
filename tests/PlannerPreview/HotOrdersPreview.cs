using System.Net;
using System.Net.Http.Json;
using Aurora.Contracts;

public sealed partial class PreviewHttp
{
    private readonly Dictionary<long,NovaOrderRouting> hotFlags=new(){[91001]=new(null,1){Hot=true,AppointmentRequired=true},[91002]=new(null,1),[91003]=new(null,1){Hot=true,Hold=true}};
    private readonly Dictionary<long,NovaRecordDocument> hotDocuments=[];
    private async Task<HttpResponseMessage?> HotOrdersPreview(HttpRequestMessage request,CancellationToken ct)
    {
        if(!request.Headers.Contains("X-Preview-Hot"))return null;
        var path=request.RequestUri!.AbsolutePath;
        HttpResponseMessage Ok(object value)=>new(HttpStatusCode.OK){Content=JsonContent.Create(value)};
        DateTime? AppointmentTime(long id,string key)=>DateTime.TryParse(hotDocuments.GetValueOrDefault(id)?.Parts.SelectMany(p=>p.Fields).FirstOrDefault(f=>f.Key==key)?.Value,out var time)?time:null;
        if(path=="/api/v1/tms/orders")return Ok(hotFlags.Select(p=>new TmsOrder{Id=$"FB-{p.Key}",SourceId=SourceId,Customer=$"Customer {p.Key}",TerminalCode="KC",Hot=p.Value.Hot,Hold=p.Value.Hold,AppointmentRequired=p.Value.AppointmentRequired,Latitude=39.1,Longitude=-94.5,Weight=100,Cube=10,Pieces=1}).ToArray());
        if(path=="/api/v1/aurora/firebird/records/orders")
        {
            var query=Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(request.RequestUri.Query);
            var rows=hotFlags.Select(p=>new NovaRecordSummary(p.Key,p.Key.ToString(),p.Key==91001?"Priority freight":p.Key==91002?"Standard freight":"Waiting for release","KC","Ready"){Hot=p.Value.Hot,Hold=p.Value.Hold,AppointmentRequired=p.Value.AppointmentRequired,AppointmentFrom=AppointmentTime(p.Key,"OPS_APPT_LOW"),AppointmentTo=AppointmentTime(p.Key,"OPS_APPT_HIGH"),TimeZone="America/Chicago"});
            rows=query.GetValueOrDefault("workQueue").ToString() switch
            {
                "held"=>rows.Where(r=>r.Hold),
                "appointments"=>rows.Where(r=>!r.Hold && OrderAppointment.Missing(r)),
                _ when query.GetValueOrDefault("readyOnly")=="true"=>rows.Where(r=>!r.Hold && !OrderAppointment.Missing(r)),
                _=>rows
            };
            return Ok(new NovaRecordPage(rows.ToArray(),false));
        }
        if(path.Split('/',StringSplitOptions.RemoveEmptyEntries) is ["api","v1","aurora","firebird","orders",var routingId,"routing"] && long.TryParse(routingId,out var id) && hotFlags.ContainsKey(id))
        {
            if(request.Method==HttpMethod.Put)
            {
                var input=(await request.Content!.ReadFromJsonAsync<NovaOrderRoutingEdit>(ct))!;var saved=hotFlags[id];
                if(input.Revision!=saved.Revision)return new(HttpStatusCode.Conflict){Content=JsonContent.Create(new ApiErrorDto("Reload this order."))};
                hotFlags[id]=new(input.ReceivingTerminal,saved.Revision+1){Hot=input.Hot??saved.Hot,Hold=input.Hold??saved.Hold,AppointmentRequired=input.AppointmentRequired??saved.AppointmentRequired};
            }
            return Ok(hotFlags[id]);
        }
        if(path.Split('/',StringSplitOptions.RemoveEmptyEntries) is ["api","v1","aurora","firebird","records","orders",var recordId] && long.TryParse(recordId,out var orderId) && hotFlags.ContainsKey(orderId))
        {
            if(!hotDocuments.TryGetValue(orderId,out var doc))doc=new(orderId,$"Order {orderId}","preview-1",[
                new("header","Order",[new("PBNUM","PRO","text",20,true,orderId.ToString()),new("PB_LOCATION","Terminal","text",12,true,"KC")]),
                new("stop-1","Consignee / delivery",[new("OPS_NAME","Name","text",100,false,$"Customer {orderId}"),new("OPS_ADDR1","Address","text",100,false,"1200 Commerce Drive"),new("OPS_CITY","City","text",100,false,"Kansas City"),new("OPS_STATE","State","text",2,false,"MO"),new("OPS_ZIP","ZIP","text",12,false,"64101"),new("OPS_COUNTRY","Country","text",2,false,"US"),new("OPS_APPT_LOW","Appointment start","datetime-local",30,false,null),new("OPS_APPT_HIGH","Appointment end","datetime-local",30,false,null)])]);
            if(request.Method==HttpMethod.Put)
            {
                var edit=(await request.Content!.ReadFromJsonAsync<NovaRecordEdit>(ct))!;
                doc=doc with {Revision=Guid.NewGuid().ToString(),Parts=doc.Parts.Select(p=>p with {Fields=p.Fields.Select(f=>f with {Value=edit.Values[p.Key][f.Key]}).ToArray()}).ToArray()};
            }
            hotDocuments[orderId]=doc;return Ok(doc);
        }
        return null;
    }
}
