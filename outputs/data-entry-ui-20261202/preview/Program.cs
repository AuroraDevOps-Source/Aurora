using System.Net;
using System.Net.Http.Json;
using Aurora.Contracts;
using EntryPreview;
var builder=WebApplication.CreateBuilder(args);
builder.WebHost.UseStaticWebAssets();
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddSingleton<PreviewRequests>();
builder.Services.AddSingleton<IHttpClientFactory,PreviewFactory>();
var app=builder.Build();app.UseAntiforgery();app.MapStaticAssets();app.MapRazorComponents<App>().AddInteractiveServerRenderMode();app.Run();
sealed class PreviewFactory(PreviewRequests handler):IHttpClientFactory {public HttpClient CreateClient(string name)=>new(handler,false){BaseAddress=new Uri("http://preview.invalid/")};}
sealed class PreviewRequests:HttpMessageHandler
{
 readonly Guid id=Guid.NewGuid();int converted,created;
 protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
 {
  object result;var path=request.RequestUri!.AbsolutePath;
  if(path=="/api/v1/tms/orders/import/history")result=new[]{new OrderImportHistory(id,"preview.txt",DateTime.UtcNow,created>0?"Orders created":"Converted",converted,created){SkippedCount=0,FailedCount=0}};
  else if(path=="/api/v1/order-imports/freightops/convert")
  {
   await Task.Delay(600,ct);converted=1;created=0;
   result=new FreightOpsDocumentBatch(id,[new(){ProNumber="PREVIEW-001",Shipper=new(){Code="SHIP",Name="Sample origin",Address=new(){City="Tampa",State="FL"}},CarrierConsignee=new(){Code="RECV",Name="Sample destination",Address=new(){City="Orlando",State="FL"}},LineItems=[new(){Quantity=2,Sku=new(){Sku="TEST-CRATE"},Weight=25,Cubes=2}]}]);
  }
  else if(path=="/api/v1/order-imports/freightops/accounts")result=new FreightOpsAccountMatches(new("SHIP","matched",[]),new("RECV","matched",[]));
  else if(path=="/api/v1/order-imports/freightops/create"){created=1;result=new FreightOpsDocumentCreated("PREVIEW-001",[]);}
  else throw new Exception("Unexpected preview request: "+path);
  return new(HttpStatusCode.OK){Content=JsonContent.Create(result)};
 }
}
