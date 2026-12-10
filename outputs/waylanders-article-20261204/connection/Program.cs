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

if(args.Length!=1 || !new[]{"preflight","switch","native-credential","prepare-srp","native-candidate-credential","preflight-candidate","verify-conversion","verify-addresses"}.Contains(args[0]))throw new Exception("Choose an explicit operation");
var tenant=new Tenant(Guid.Parse("56db9a70-6e6c-46df-8205-e5259e614567"),Guid.Parse("01a08138-7cb9-7a10-8bd8-450a7bfd755e"));
var config=new ConfigurationBuilder().AddEnvironmentVariables().Build();
await using var ds=NpgsqlDataSource.Create(config["ConnectionStrings:Aurora"]!);
var factory=new NpgsqlConnectionFactory(ds,tenant);
await using var pg=await factory.OpenConnectionAsync();
var savedJson=await pg.ExecuteScalarAsync<string>("SELECT public.aurora_tenant_nova_connection()")??throw new Exception("Missing connection");
var saved=JsonSerializer.Deserialize<StoredNovaConnection>(savedJson)!;
var protection=DataProtectionProvider.Create(new DirectoryInfo(config["Hosting:DataProtectionPath"]!),b=>b.SetApplicationName("Aurora"));
var credentials=new NovaUserConnections(protection,new Monitor<FirebirdRoutingOptions>(config.GetSection("FirebirdRouting").Get<FirebirdRoutingOptions>()??new()));
var service=new TenantSettingsService(factory,tenant,credentials,protection);
var input=await service.Read(default);
if(input.CompanyName!="Waylanders")throw new Exception("Unexpected tenant");
input.Nova.Host="172.23.0.7";input.Nova.Database=@"D:\db\ilog\OPERATIONS.FDB";
input.Nova.Password=protection.CreateProtector("Aurora.NovaUserPassword.v1").Unprotect(saved.ProtectedPassword);
if(args[0]=="prepare-srp")
{
    input.Nova.UserName="AURORA_WAYLANDERS";
    input.Nova.Password=Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
    Console.Write(JsonSerializer.Serialize(credentials.Build(input.Nova,saved)));
    return;
}
if(args[0] is "native-candidate-credential" or "preflight-candidate" or "switch")
{
    var prepared=JsonSerializer.Deserialize<StoredNovaConnection>(File.ReadAllText("/tmp/waylanders-srp-candidate.json"))!;
    if(prepared.Host!="172.23.0.7" || prepared.Database!=input.Nova.Database || prepared.UserName!="AURORA_WAYLANDERS")throw new Exception("Unexpected candidate");
    input.Nova.UserName=prepared.UserName;
    input.Nova.Password=protection.CreateProtector("Aurora.NovaUserPassword.v1").Unprotect(prepared.ProtectedPassword);
}
if(args[0] is "native-credential" or "native-candidate-credential")
{
    // Consumed only by the task-local encrypted SSH/WinRM bridge; never logged.
    Console.Write(JsonSerializer.Serialize(new{input.Nova.UserName,input.Nova.Password}));
    return;
}
await service.TestNovaConnection(input.Nova,default);
var candidate=credentials.Build(input.Nova,saved);
var options=credentials.Resolve(candidate,tenant.TenantIdOrNull!.Value);
var source=new FirebirdRoutingSource(factory,tenant,Options.Create(options));
if(args[0]=="verify-addresses")
{
    var rows=JsonSerializer.Deserialize<List<OrderDocumentDraft>>(File.ReadAllText("/tmp/Atlas.pdf.review.json"),new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    foreach(var row in rows)row.Order.TerminalCode="JAX";
    await source.ResolveDocumentAddresses(rows,default);
    Console.WriteLine(JsonSerializer.Serialize(rows.Select(r=>new{r.ShipperAccountId,r.BillToAccountId,r.AddressLookupMessages,r.Order.OriginAddress})));
    var names=rows.SelectMany(d=>new[]{d.Order.Shipper,d.Order.Customer,d.Order.BillTo,d.BillToAccountId,d.ShipperAccountId,d.ConsigneeAccountId}).Where(n=>!string.IsNullOrWhiteSpace(n)).Select(n=>n.Trim().ToUpperInvariant()).Distinct().ToArray();
    await using var debug=new FbConnection(options.ConnectionString);await debug.OpenAsync();
    var accountsDebug=await debug.QueryAsync<NovaImportAddress>("SELECT AC_CUST AS Code,AC_NAME AS Name,AC_ADDR1 AS Address,AC_ADDR2 AS Address2,AC_ADDR3 AS Address3,AC_CITY AS City,AC_STATE AS State,AC_ZIP AS Zip,AC_COUNTRY_CD AS Country,AC_LATITUDE AS Latitude,AC_LONGITUDE AS Longitude FROM ACCOUNT WHERE CAST(UPPER(TRIM(AC_NAME)) AS VARCHAR(256) CHARACTER SET NONE) IN @names OR CAST(UPPER(TRIM(AC_CUST)) AS VARCHAR(256) CHARACTER SET NONE) IN @names",new{names});
    Console.WriteLine("Direct lookup matches: "+accountsDebug.Count());
    return;
}
if(args[0]=="verify-conversion")
{
    if(saved.Host!="172.23.0.7" || saved.UserName!="AURORA_WAYLANDERS")throw new Exception("Saved connection mismatch");
    await ImportVerify.Run(tenant,config,factory,source,options);
    return;
}
var choices=await source.RecordOptions(default);
Console.WriteLine(JsonSerializer.Serialize(new{Target=input.Nova.Host,Database=input.Nova.Database,Terminals=choices.Terminals.Select(code=>new{Code=code,Name=choices.TerminalNames.GetValueOrDefault(code)})}));
await using var db=new FbConnection(options.ConnectionString);await db.OpenAsync();
var accounts=(await db.QueryAsync("SELECT TRIM(AC_CUST) AS Code,TRIM(AC_NAME) AS Name,TRIM(AC_CITY) AS City FROM ACCOUNT WHERE AC_CUST IN ('ARTICLE','ARTICLEJAX','ARTICLETLH')")).ToArray();
Console.WriteLine(JsonSerializer.Serialize(new{Accounts=accounts}));
if(!new[]{"JAX","TLH"}.All(choices.Terminals.Contains))throw new Exception("Missing Article terminal choices");
if(accounts.Length!=3)throw new Exception("Missing Article accounts");
Console.WriteLine(JsonSerializer.Serialize(await db.QuerySingleAsync("SELECT CURRENT_USER AS LoginName,MON$AUTH_METHOD AS AuthMethod,MON$WIRE_ENCRYPTED AS Encrypted FROM MON$ATTACHMENTS WHERE MON$ATTACHMENT_ID=CURRENT_CONNECTION")));
if(args[0]=="switch")
{
    if(saved.Host!="172.23.0.4" || !saved.Database.Equals(@"D:\db\ilog\OPERATIONS.FDB",StringComparison.OrdinalIgnoreCase))throw new Exception("Connection changed since inspection");
    await service.Save(input,default);
    var after=await service.Read(default);
    if(after.Nova.Host!=input.Nova.Host || after.Nova.Database!=input.Nova.Database || after.Revision!=input.Revision+1)throw new Exception("Saved connection verification failed");
    Console.WriteLine(JsonSerializer.Serialize(new{Saved=true,Company=after.CompanyName,after.Nova.Host,after.Nova.Database,after.Revision,SourceKey=credentials.Build(input.Nova,saved).SourceKey}));
}
Console.WriteLine("PASS Target database connection, JAX/TLH dropdown choices and all three Article accounts.");
sealed record Tenant(Guid? TenantIdOrNull,Guid? UserIdOrNull):ITenantContext;
sealed class Monitor<T>(T value):IOptionsMonitor<T>
{
    public T CurrentValue=>value;
    public T Get(string? name)=>value;
    public IDisposable? OnChange(Action<T,string?> listener)=>null;
}
