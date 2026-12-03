using System.Net;
using System.Text;
using System.Text.Json;
using Aurora.Api.Features.Auth;
using Aurora.Api.Features.Routing;
using Aurora.Contracts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;

int checks=0;
void Check(bool ok,string text){if(!ok)throw new Exception(text);checks++;Console.WriteLine("PASS "+text);}
async Task Reject(Func<Task> action,int status,string text){try{await action();}catch(FreightOpsDocumentException ex) when(ex.Status==status){Check(true,text);return;}throw new Exception(text);}
var protector=new EphemeralDataProtectionProvider();
var secret=protector.CreateProtector("Aurora.TenantFreightOpsPassword.v1").Protect("test-password");
var settings=new TenantSettingsService.FreightOpsSecret("https://covan.example.invalid/","test-user",secret);
Check(new DataEntryConfiguration(true,false,settings).Destination(false).Provider=="freightops","Covan with only a FreightOps connection selects FreightOps automatically");
Check(new DataEntryConfiguration(true,true,settings).Destination(false).Provider=="nova","existing Nova tenant retains its destination");
Check(new DataEntryConfiguration(true,true,settings with{UseForDataEntry=true}).Destination(false).Provider=="freightops","explicit FreightOps selection wins when both connections exist");
Check(new DataEntryConfiguration(true,false,settings with{UseForDataEntry=false}).Destination(false).SetupMessage is not null,"explicit unconfigured Nova choice is explained instead of queried");
Check(new DataEntryConfiguration(false,false,settings).Destination(false) is{Provider:"disabled",Enabled:false},"tenant switch disables the workspace");
Check(new DataEntryConfiguration(true,false,settings with{ProtectedPassword=null}).Destination(false) is{Provider:"freightops",SetupMessage:not null},"missing FreightOps password never falls back to Nova");
Check(new DataEntryConfiguration(true,false,null).Destination(true).Provider=="aurora","local workspace remains available");
Check(FreightOpsDocumentGateway.ConnectionIssue(settings) is null,"complete saved connection is ready");
foreach(var url in new[]{"http://covan.example.invalid/","https://user:pwd@covan.example.invalid/","https://covan.example.invalid/?password=bad","https://covan.example.invalid/#fragment"})
 Check(FreightOpsDocumentGateway.ConnectionIssue(settings with{ApiUrl=url}) is not null,"unsafe connection shape is rejected");
foreach(var path in new[]{"/api/v1/order-imports/destination","/api/v1/order-imports/freightops/convert","/api/v1/order-imports/freightops/create","/api/v1/tms/orders/import/history"})
 Check(DocumentDestinationGuard.IndependentOfNova(path),"FreightOps startup and history skip Nova initialization");
Check(!DocumentDestinationGuard.IndependentOfNova("/api/v1/aurora/firebird/record-options"),"native Nova pages still resolve their connection");
foreach(var path in new[]{"/api/v1/tms/orders/convert-document","/api/v1/tms/orders/import","/api/v1/aurora/firebird/orders/import","/api/v1/order-imports/123/orders/456"})
 Check(DocumentDestinationGuard.LegacyDocumentPath(path),"old document clients are blocked when the destination changed");
const string orderJson="""
{"proNumber":"00COVAN-123","shipper":{"code":"SHIP","name":"Test Origin","address":{"address1":"100 Test St","city":"Tampa","state":"FL","postalCode":"33602"}},"carrierConsignee":{"code":"RECV","name":"Test Destination","address":{"address1":"200 Example St","city":"Orlando","state":"FL","postalCode":"32801"}},"lineItems":[{"quantity":2,"sku":{"sku":"SKU-A","description":"Crate"},"weight":125,"cubes":8}],"overrideLineItemQuantityCheck":true,"trackingId":"not-allowed"}
""";
var orders=FreightOpsDocumentGateway.ParseOrders(orderJson);orders[0].Validate();
Check(orders[0].ProNumber=="00COVAN-123","alphanumeric PRO and leading zeroes are preserved");
Check(orders[0].LineItems[0] is{Quantity:2,Weight:125,Cubes:8},"quantity and per-unit measurements are preserved");
Check(!JsonSerializer.Serialize(orders[0],FreightOpsDocumentGateway.Json).Contains("overrideLineItemQuantityCheck"),"extracted workflow override is not forwarded");
foreach(var json in new[]{"[]","null","{\"lineItems\":[]}","{\"shipper\":null,\"lineItems\":[{}]}"})
{try{FreightOpsDocumentGateway.ParseOrders(json);throw new Exception("Incomplete conversion accepted");}catch(FormatException){Check(true,"incomplete extracted order is rejected");}}
var handler=new FakeFreightOps(orderJson);var gateway=new FreightOpsDocumentGateway(null!,protector,new Clients(handler));
var bytes=Encoding.UTF8.GetBytes("Synthetic test document");
using var stream=new MemoryStream(bytes);var file=new FormFile(stream,0,bytes.Length,"file","test.txt");
var converted=await gateway.ConvertDocument(file,settings,default);
var matches=await gateway.Match(converted[0],settings,default);
var created=await gateway.Create(converted[0],settings,default);
Check(handler.Paths.SequenceEqual(new[]{"/api/Authenticate/login","/api/ProDocument/Convert","/api/ProDocument/MatchAccounts","/api/ProDocument/Create"}),"only the configured FreightOps login, extraction, lookup and create endpoints are used");
Check(handler.Authenticated==3,"all business requests carry the FreightOps token");
Check(created.ProNumber=="00COVAN-123" && matches.Shipper.Code=="SHIP","native response wrappers are read correctly");
Check(handler.CreateBody is {} body && !body.Contains("override",StringComparison.OrdinalIgnoreCase) && !body.Contains("trackingId"),"creation cannot set workflow override or tracking fields");
Check(handler.Hosts.All(h=>h=="covan.example.invalid"),"all requests remain on the tenant's configured host");
handler.CreateStatus=HttpStatusCode.Conflict;
await Reject(()=>gateway.Create(converted[0],settings,default),409,"duplicate native creation stays a conflict without upsert or retry");
Check(handler.Paths.Count(p=>p=="/api/ProDocument/Create")==2,"creation is not automatically retried");
var denied=new FakeFreightOps(orderJson){LoginStatus=HttpStatusCode.Unauthorized};
await Reject(()=>new FreightOpsDocumentGateway(null!,protector,new Clients(denied)).ConvertDocument(file,settings,default),503,"bad saved credentials produce a connection error");
Check(denied.Paths.SequenceEqual(new[]{"/api/Authenticate/login"}),"document bytes are not sent after rejected login");
using var bad=new HttpResponseMessage(HttpStatusCode.BadGateway){Content=new StringContent("[]",Encoding.UTF8,"application/json")};
await Reject(()=>FreightOpsDocumentGateway.Result(bad,default),502,"unexpected native response remains a controlled gateway error");
Console.WriteLine($"{checks} FreightOps document checks passed; no live orders created.");

sealed class Clients(HttpMessageHandler handler):IHttpClientFactory{public HttpClient CreateClient(string name)=>new(handler,false);}
sealed class FakeFreightOps(string document):HttpMessageHandler
{
 public readonly List<string> Paths=[];public readonly List<string> Hosts=[];public int Authenticated;public string? CreateBody;
 public HttpStatusCode LoginStatus=HttpStatusCode.OK,CreateStatus=HttpStatusCode.OK;
 protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct)
 {
  var path=r.RequestUri!.AbsolutePath;Paths.Add(path);Hosts.Add(r.RequestUri.Host);
  if(path!="/api/Authenticate/login")
  {if(r.Headers.Authorization?.ToString()!="Bearer fixture-token")throw new Exception("Missing native authorization");Authenticated++;}
  object result;var status=HttpStatusCode.OK;
  switch(path)
  {
   case "/api/Authenticate/login":result=new{token="fixture-token"};status=LoginStatus;break;
   case "/api/ProDocument/Convert":result=new{json=document};break;
   case "/api/ProDocument/MatchAccounts":result=new{shipper=new{code="SHIP",status="matched",candidates=Array.Empty<object>()},consignee=new{code="RECV",status="matched",candidates=Array.Empty<object>()}};break;
   case "/api/ProDocument/Create":CreateBody=await r.Content!.ReadAsStringAsync(ct);result=new{proNumber="00COVAN-123",warnings=Array.Empty<object>()};status=CreateStatus;break;
   default:throw new Exception("Unexpected native endpoint");
  }
  var payload=JsonSerializer.Serialize(new{isError=(int)status>=400,result,responseException=new{exceptionMessage="This Pro number was already created."}});
  return new(status){Content=new StringContent(payload,Encoding.UTF8,"application/json")};
 }
}
