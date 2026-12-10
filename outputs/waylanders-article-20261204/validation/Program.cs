using System.Text.Json;
using Aurora.Api.Features.Auth;
using Aurora.Contracts;
using Aurora.Infrastructure.Data;
using Aurora.Infrastructure.Tenancy;
using Aurora.Integrations.Nova;
using Dapper;
using FirebirdSql.Data.FirebirdClient;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Npgsql;

if(args is not ["verify"] && args is not ["verify-read"] && args is not ["inspect-location"])throw new Exception("Explicit verification mode required");
var tenant=new Tenant(Guid.Parse("56db9a70-6e6c-46df-8205-e5259e614567"),Guid.Parse("01a08138-7cb9-7a10-8bd8-450a7bfd755e"));
var config=new ConfigurationBuilder().AddEnvironmentVariables().Build();
await using var ds=NpgsqlDataSource.Create(config["ConnectionStrings:Aurora"]!);
var factory=new NpgsqlConnectionFactory(ds,tenant);
await using var pg=await factory.OpenConnectionAsync();
var saved=JsonSerializer.Deserialize<StoredNovaConnection>((await pg.ExecuteScalarAsync<string>("SELECT public.aurora_tenant_nova_connection()"))!)!;
if(saved.Host!="172.23.0.7" || saved.Database!=@"D:\db\ilog\OPERATIONS.FDB" || saved.UserName!="AURORA_WAYLANDERS")throw new Exception("Unexpected production target");
var protection=DataProtectionProvider.Create(new DirectoryInfo(config["Hosting:DataProtectionPath"]!),b=>b.SetApplicationName("Aurora"));
var connections=new NovaUserConnections(protection,new Monitor<FirebirdRoutingOptions>(config.GetSection("FirebirdRouting").Get<FirebirdRoutingOptions>()??new()));
var options=connections.Resolve(saved,tenant.TenantIdOrNull!.Value);
var source=new FirebirdRoutingSource(factory,tenant,Options.Create(options));
await using var fb=new FbConnection(options.ConnectionString);await fb.OpenAsync();
if(args[0]=="inspect-location")
{
    Console.WriteLine(JsonSerializer.Serialize(await fb.QueryAsync("SELECT rf.RDB$FIELD_NAME AS FieldName,rf.RDB$NULL_FLAG AS NotNull,f.RDB$NULL_FLAG AS DomainNotNull,rf.RDB$DEFAULT_SOURCE AS FieldDefault,f.RDB$DEFAULT_SOURCE AS DomainDefault,f.RDB$VALIDATION_SOURCE AS DomainCheck FROM RDB$RELATION_FIELDS rf JOIN RDB$FIELDS f ON f.RDB$FIELD_NAME=rf.RDB$FIELD_SOURCE WHERE rf.RDB$RELATION_NAME='OPS_HEADER' AND rf.RDB$FIELD_NAME='PB_LOCATION'")));
    Console.WriteLine("Existing blank-location orders: "+await fb.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM OPS_HEADER WHERE PB_LOCATION='' AND PB_TYPE='O'"));
    return;
}
var originals=JsonSerializer.Deserialize<List<OrderDocumentDraft>>(File.ReadAllText("/tmp/Atlas.pdf.review.json"),new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
if(originals.Count!=6 || originals.Any(r=>r.ImportId!=Guid.Parse("d07943d6-fc18-450c-8f87-990c3300a061")))throw new Exception("Wrong test review");
var expected=new Dictionary<string,(int Pieces,double Weight)>{{"3860024",(1,202.83)},{"3861707",(3,381.60)},{"3833862",(9,859.89)},{"3864685",(1,114.64)},{"3866972",(2,238)},{"3861689",(2,310.85)}};
foreach(var row in originals)
{
    if(!expected.TryGetValue(row.BillOfLading,out var e) || row.Order.Pieces!=e.Pieces || Math.Abs((double)row.Order.Weight-e.Weight)>0.02)throw new Exception("Atlas quantities/weight differ from reference for "+row.BillOfLading);
}
Console.WriteLine("PASS Atlas: six orders, source BOLs, quantities and total weights, including the two-page order.");
foreach(var (terminal,shipper,address) in new[]{("JAX","ARTICLEJAX","3333 N Canal St"),("TLH","ARTICLETLH","122 Hamilton Park Dr"),("","","")})
{
    var rows=JsonSerializer.Deserialize<List<OrderDocumentDraft>>(JsonSerializer.Serialize(originals))!;
    foreach(var row in rows){row.Order.TerminalCode=terminal;row.Order.TerminalId=null;}
    await source.ResolveDocumentAddresses(rows,default);
    foreach(var row in rows)
    {
        var original=originals.Single(r=>r.BillOfLading==row.BillOfLading);
        if(row.ShipperAccountId!=shipper || row.BillToAccountId!="ARTICLE" || row.Order.OriginAddress!=address || row.Order.BillToAddress!="1010 Raymur Avenue" || row.Order.Customer!=original.Order.Customer || row.Order.Address!=original.Order.Address || row.AddressLookupMessages.Any(m=>m.Contains("unavailable",StringComparison.OrdinalIgnoreCase)))throw new Exception("Live address verification failed: "+terminal);
    }
    Console.WriteLine(JsonSerializer.Serialize(new{Terminal=terminal==""?"(optional/blank)":terminal,Shipper=shipper,BillTo="ARTICLE",AddressesResolved=true,ConsigneesPreserved=true,Orders=rows.Count}));
}
var choices=await source.RecordOptions(default);
if(!new[]{"JAX","TLH"}.All(choices.Terminals.Contains))throw new Exception("Missing terminals");
Console.WriteLine(JsonSerializer.Serialize(new{Dropdown=choices.Terminals.Where(t=>t is "JAX" or "TLH").Select(t=>new{Code=t,Name=choices.TerminalNames[t]})}));
if(args[0]=="verify-read")
{
    var testRef="aurora-document:56db9a706e6c46df8205e5259e614567:b76908f5c3a54e94981898979655dce3";
    var remaining=await fb.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM OPS_HEADER WHERE PB_EXTERNAL_REF=@testRef OR PBBOL IN ('SAMPLE-ARTICLE-20261204','SAMPLE-ARTICLE-20261204-RB')",new{testRef});
    if(remaining!=0)throw new Exception("A sample order exists; inspect ownership before cleanup");
    var history=await pg.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM order_import_history WHERE id IN ('2fc684a5-2724-4b39-8a6d-6a592f983cc2','d07943d6-fc18-450c-8f87-990c3300a061')");
    if(history!=0)throw new Exception("Test history remains");
    Console.WriteLine("PASS Published address fix; zero test orders and zero task import-history entries remain.");
    return;
}
var testRow=Guid.Parse("b76908f5-c3a5-4e94-9818-98979655dce3");
var synthetic=new OrderDocumentDraft {ImportRowId=testRow,MappingSender="Article",MappingForm="Delivery Ticket",BillOfLading="SAMPLE-ARTICLE-20261204-RB",NativeStatusId=110,Order=new(){Shipper="Article",Customer="Sample Conversion Recipient",Address="100 Example Street",City="Jacksonville",State="FL",PostalCode="32202",Country="US",Pieces=1,Weight=25.5m,Notes="SAMPLE - TEST ONLY - DO NOT DISPATCH. ROLLBACK VALIDATION."}};
var marker=$"aurora-document:{tenant.TenantIdOrNull:N}:{testRow:N}";
if(await fb.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM OPS_HEADER WHERE PB_EXTERNAL_REF=@marker",new{marker})!=0)throw new Exception("Test marker already exists");
synthetic.FreightLines=[new(){Pieces=1,WeightLb=25.5m,Description="SAMPLE01 - Sample side table - test item",Length=20,Width=16,Height=18,DimensionUnit="in"}];
foreach(var terminal in new[]{"","JAX","TLH"})
{
    synthetic.Order.TerminalCode=terminal;
    var created=await source.ImportDocument(synthetic,default,rollbackOnly:true);
    var header=created.Parts.Single(p=>p.Key=="header");
    if((header.Fields.Single(f=>f.Key=="PB_LOCATION").Value??"")!=terminal || header.Fields.Single(f=>f.Key=="PB_BILL_ID").Value!="ARTICLE")throw new Exception("Created header mapping mismatch");
    if(await fb.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM OPS_HEADER WHERE PB_EXTERNAL_REF=@marker OR PB_ID=@id",new{marker,id=created.Id})!=0 || await fb.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM OPS_STOP_REC WHERE OPS_ORDER_ID=@id",new{id=created.Id})!=0)throw new Exception("Rollback left a test shipment or stop");
    Console.WriteLine("PASS Native sample creation with "+(terminal==""?"blank origin":terminal)+" rolled back; zero persisted test orders or stops.");
}
Console.WriteLine("PASS All live address and import checks.");
sealed record Tenant(Guid? TenantIdOrNull,Guid? UserIdOrNull):ITenantContext;
sealed class Monitor<T>(T value):IOptionsMonitor<T>{public T CurrentValue=>value;public T Get(string? name)=>value;public IDisposable? OnChange(Action<T,string?> listener)=>null;}
