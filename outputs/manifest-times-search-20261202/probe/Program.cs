using System.Text.Json;
using Aurora.Infrastructure.Data;
using Aurora.Infrastructure.Tenancy;
using Aurora.Integrations.Nova;
using Dapper;
using FirebirdSql.Data.FirebirdClient;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Npgsql;

if(args is not ["read-only"])throw new Exception("Read-only mode required");
var tenant=new Tenant(Guid.Parse("e96fd095-2186-4946-96c8-862f03264a92"),Guid.Parse("dfc0981c-e6a5-4252-9e28-dced19296853"));
var config=new ConfigurationBuilder().AddEnvironmentVariables().Build();
await using var ds=NpgsqlDataSource.Create(config["ConnectionStrings:Aurora"]!);
var factory=new NpgsqlConnectionFactory(ds,tenant);
await using var pg=await factory.OpenConnectionAsync();
var saved=JsonDocument.Parse(await pg.ExecuteScalarAsync<string>("SELECT public.aurora_tenant_nova_connection()")??throw new Exception("Missing connection"));
string Field(string name)=>saved.RootElement.GetProperty(name).GetString()!;
var protector=DataProtectionProvider.Create(new DirectoryInfo(config["Hosting:DataProtectionPath"]!),b=>b.SetApplicationName("Aurora")).CreateProtector("Aurora.NovaUserPassword.v1");
var cs=new FbConnectionStringBuilder{DataSource=Field("Host"),Port=saved.RootElement.GetProperty("Port").GetInt32(),Database=Field("Database"),UserID=Field("UserName"),Password=protector.Unprotect(Field("ProtectedPassword")),Charset="UTF8",ConnectionTimeout=10};
var options=new FirebirdRoutingOptions{Enabled=true,TenantId=tenant.TenantIdOrNull!.Value,ConnectionString=cs.ConnectionString,SourceKey=Field("SourceKey"),TimeZoneId=Field("TimeZoneId")};
var source=new FirebirdRoutingSource(factory,tenant,Options.Create(options));
foreach(var id in new long[]{11980,11981,11982})
{
    var orders=await source.ReadManifestOrders(id,default);
    var timed=orders.Count(o=>o.PlannedArrival is not null && o.PlannedDeparture is not null);
    if(orders.Length==0||timed!=orders.Length)throw new Exception($"Missing saved schedule for {id}: {timed}/{orders.Length}");
    if(orders.Any(o=>o.PlannedArrival!.Value.Offset!=TimeSpan.FromHours(-6)))throw new Exception("Incorrect local time offset");
    Console.WriteLine($"PASS Manifest {id}: {timed}/{orders.Length} stops have planned arrival/departure in Central time.");
    if(id==11982)
    {
        if(orders[0].PlannedArrival!=DateTimeOffset.Parse("2026-12-03T06:14:16-06:00") || orders[^1].PlannedArrival!=DateTimeOffset.Parse("2026-12-03T13:49:27-06:00"))throw new Exception("Unexpected saved route times");
        Console.WriteLine($"PASS Manifest 11982 saved times: first {orders[0].PlannedArrival:MM/dd h:mm tt}, last {orders[^1].PlannedArrival:MM/dd h:mm tt}.");
    }
}
var outside=new DateOnly(2020,1,1);
var filtered=await source.ReadManifests(outside,outside,null,true,default,true);
if(filtered.Manifests.Any(m=>m.Id==11982))throw new Exception("Date filter ignored without a search");
Console.WriteLine("PASS Date-only browsing still applies the date range.");
var found=await source.ReadManifests(outside,outside,null,false,default,true,search:" 11982 ");
if(found.Manifests.Length!=1 || found.Manifests[0].Id!=11982)throw new Exception("Manifest number search still depends on dates");
Console.WriteLine("PASS Search finds 11982 across dates and trims surrounding spaces.");
var mismatch=await source.ReadManifests(outside,outside,-999,true,default,true,search:"11982");
if(mismatch.Manifests.Length!=0)throw new Exception("Status filter ignored during search");
Console.WriteLine("PASS Status filtering remains active during search.");
var terminal=await source.ReadManifests(outside,outside,null,true,default,true,search:found.Manifests[0].Terminal.ToLowerInvariant());
if(!terminal.Manifests.Any(m=>m.Id==11982))throw new Exception("Terminal search failed");
Console.WriteLine("PASS Case-insensitive terminal search checks dates beyond the loaded list.");
var quoted=await source.ReadManifests(null,null,null,true,default,true,search:"' OR 1=1 --");
if(quoted.Manifests.Length!=0)throw new Exception("Search treated as SQL");
Console.WriteLine("PASS Search text remains a bound value.");
Console.WriteLine("PASS Read-only manifest regression checks; no business records changed.");
sealed record Tenant(Guid? TenantIdOrNull,Guid? UserIdOrNull):ITenantContext;
