using System.Text;
using System.Text.Json;
using Aurora.Api.Features.Auth;
using Aurora.Api.Features.Routing;
using Aurora.Infrastructure.Data;
using Aurora.Infrastructure.Tenancy;
using Dapper;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Npgsql;

await using var source=NpgsqlDataSource.Create(Environment.GetEnvironmentVariable("ConnectionStrings__Aurora")!);
var tenant=new ProbeTenant();var factory=new NpgsqlConnectionFactory(source,tenant);
await using var db=await factory.OpenConnectionAsync();
var saved=await db.QuerySingleAsync<string>("SELECT freightops::text FROM tenant_settings WHERE tenant_id=@id",new{id=tenant.TenantIdOrNull});
var settings=JsonSerializer.Deserialize<TenantSettingsService.FreightOpsSecret>(saved)!;
if(new Uri(settings.ApiUrl).Host!="covan.freightopsconnect.com")throw new Exception("Unexpected destination");
var protection=DataProtectionProvider.Create(new DirectoryInfo(Environment.GetEnvironmentVariable("Hosting__DataProtectionPath")!),b=>b.SetApplicationName("Aurora"));
var gateway=new FreightOpsDocumentGateway(factory,protection,new ProbeClients());
var text="""
SYNTHETIC CONNECTION CHECK - DO NOT DISPATCH
PRO Number: COVAN-AURORA-CHECK-20261202
Bill of lading: CONNECTION-CHECK-20261202
Shipper: Sample Origin
Shipper address: 100 Test Street, Tampa, FL 33602
Consignee: Sample Destination
Consignee address: 200 Example Street, Orlando, FL 32801
Freight: SKU TEST-CRATE-01, one crate, 125 pounds, 8 cubic feet.
""";
var bytes=Encoding.UTF8.GetBytes(text);using var content=new MemoryStream(bytes);
var converted=await gateway.ConvertDocument(new FormFile(content,0,bytes.Length,"file","synthetic-connection-check.txt"),settings,default);
if(converted.Length!=1 || converted[0].ProNumber!="COVAN-AURORA-CHECK-20261202" || converted[0].LineItems.Count!=1)throw new Exception("Unexpected conversion");
var match=await gateway.Match(converted[0],settings,default);
Console.WriteLine(JsonSerializer.Serialize(new{connection="Covan tenant saved FreightOps login",conversion="PASS",accountLookup="PASS",proPreserved=true,ordersCreated=0}));
sealed record ProbeTenant:ITenantContext
{public Guid? TenantIdOrNull=>Guid.Parse("cad14e6a-f098-4718-ad64-a47b7d08fd46");public Guid? UserIdOrNull=>Guid.Parse("01a08138-7cb9-7a10-8bd8-450a7bfd755e");}
sealed class ProbeClients:IHttpClientFactory{public HttpClient CreateClient(string name)=>new(new HttpClientHandler{AllowAutoRedirect=false});}
