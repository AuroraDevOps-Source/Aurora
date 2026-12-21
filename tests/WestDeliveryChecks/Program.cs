using Microsoft.AspNetCore.DataProtection;
using System.IO.Compression;
using System.Security.Claims;
using System.Xml.Linq;
using Aurora.Api.Features.Routing;
using Aurora.Infrastructure.Data;
using Aurora.Infrastructure.Tenancy;

using Dapper;
using Npgsql;

// Run against an empty disposable local PostgreSQL database only.
var tenant=Guid.NewGuid();
var token=Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
var start=new System.Diagnostics.ProcessStartInfo("dotnet")
{
    RedirectStandardInput=true, RedirectStandardOutput=true, UseShellExecute=false,
    ArgumentList={Environment.GetEnvironmentVariable("WEST_TEST_HOST") ?? throw new Exception("Set WEST_TEST_HOST to FreightOpsSyncChecks.dll"),"--west-http"}
};
start.Environment["WEST_TEST_TENANT"]=tenant.ToString();
start.Environment["WEST_TEST_TOKEN"]=token;
using var native=System.Diagnostics.Process.Start(start)!;
try
{
var url=await native.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60));
if (!Uri.TryCreate(url,UriKind.Absolute,out var address) || !address.IsLoopback) throw new Exception("Local fixture did not start.");
async Task Verify(string action)
{
    await native.StandardInput.WriteLineAsync(action);
    if(await native.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30))!="ok")throw new Exception(action);
    Console.WriteLine("PASS native "+action);
}
var builder=WebApplication.CreateBuilder();
builder.Logging.ClearProviders();
builder.WebHost.UseUrls("http://127.0.0.1:0");
var config=builder.Configuration;
config["Synchronization:LocalWorkspace"]="false";
config["WestDelivery:Enabled"]="true";
config["WestDelivery:TenantId"]=tenant.ToString();
config["WestDelivery:Token"]=token;
config["WestDelivery:ApiUrl"]=url;
builder.Services.AddAuthorization();
builder.Services.AddAuthentication("test").AddCookie("test", options =>
    options.Events.OnRedirectToAccessDenied=ctx=>{ctx.Response.StatusCode=403;return Task.CompletedTask;});
builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
builder.Services.AddHttpClient("WestDelivery").ConfigurePrimaryHttpMessageHandler(()=>new HttpClientHandler { AllowAutoRedirect=false });
builder.Services.AddSingleton<ITenantContext>(new Context(tenant,Guid.NewGuid()));
builder.Services.AddSingleton<NpgsqlConnectionFactory>();
builder.Services.AddScoped<FreightOpsDocumentGateway>();
builder.Services.AddScoped<OrderImportHistoryStore>();
await using var pool=NpgsqlDataSource.Create("Host=127.0.0.1;Port=55873;Database=west_test;Username=tester");
builder.Services.AddSingleton(pool);
await using var db=await pool.OpenConnectionAsync();
await db.ExecuteAsync("""
    CREATE FUNCTION public.aurora_tenant_data_entry_configuration() RETURNS text LANGUAGE sql AS
        $$SELECT '{"Enabled":true,"HasNova":true,"FreightOps":{"ApiUrl":"https://dashboard.invalid"}}'::text$$;
    """);
await using var app=builder.Build();
app.UseRouting();
var role="aurora:Admin";
app.Use((ctx,next)=>{
    ctx.User=new(new ClaimsIdentity([new Claim(ClaimTypes.Role,role)],"test"));
    return next();
});
app.UseAuthorization();
app.MapFreightOpsManifests();
app.MapFreightOpsDocuments();
await app.StartAsync();
using var http=new HttpClient{BaseAddress=new Uri(app.Urls.Single())};
using (var direct=new HttpClient{BaseAddress=address})
{
    direct.DefaultRequestHeaders.Authorization=new("Bearer",token);
    using var wrong=await direct.PostAsJsonAsync("/api/shipscribe/v1/west-delivery/preview",
        new { TenantId=Guid.NewGuid(), UserId=Guid.NewGuid(), Date=new DateOnly(2026,12,18), Rows=Array.Empty<object>() });
    if((int)wrong.StatusCode!=403)throw new Exception("FreightOps accepted a different tenant.");
    Console.WriteLine("PASS native tenant binding");
}
const string path="/api/v1/order-imports/west-delivery";
foreach (var operation in new[]{"enabled","preview","commit"})
{
    if (!DocumentDestinationGuard.IndependentOfNova(path+"/"+operation) ||
        DocumentDestinationGuard.LegacyDocumentPath(path+"/"+operation))
        throw new Exception("Delivery import should not open the saved Nova connection.");
}
if (DocumentDestinationGuard.IndependentOfNova("/api/v1/aurora/firebird/orders/import"))
    throw new Exception("Ordinary Nova imports still require the tenant connection.");
Console.WriteLine("PASS delivery ignores Nova credentials while ordinary imports still use them");
async Task Destination(bool enabled)
{
    var destination=await http.GetFromJsonAsync<Aurora.Contracts.DataEntryDestination>("/api/v1/order-imports/destination");
    if(destination?.Provider!="nova" || await http.GetFromJsonAsync<bool>(path+"/enabled")!=enabled)
        throw new Exception("Order routing or capability changed");
    Console.WriteLine("PASS Nova destination, independent capability "+enabled);
}
async Task Check(string rows,string expected,bool ok=false)
{
    using var stream=new MemoryStream();
    using (var zip=new ZipArchive(stream,ZipArchiveMode.Create,true))
    {
        XNamespace n="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        using var sheet=zip.CreateEntry("xl/worksheets/sheet1.xml").Open();
        new XElement(n+"worksheet",new XElement(n+"sheetData",("OrgTrm Stop Pro;"+rows).Split(';').Select((r,i)=>
            new XElement(n+"row",new XAttribute("r",i+1),r.Split(' ').Select((v,j)=>
                new XElement(n+"c",new XAttribute("r",$"{(char)('A'+j)}{i+1}"),new XAttribute("t","inlineStr"),new XElement(n+"is",new XElement(n+"t",v)))))))).Save(sheet);
    }
    await Upload(stream.ToArray(),"test.xlsx",expected,ok);
}

async Task<Aurora.Contracts.WestDeliveryResult?> Upload(byte[] bytes,string name,string expected,bool ok=false,
    string? preview=null,string date="2026-12-18",int? status=null)
{
    using var form=new MultipartFormDataContent();
    form.Add(new ByteArrayContent(bytes),"file",name);
    if(preview!=null)form.Add(new StringContent(preview),"preview");
    var op=preview==null?"preview":"commit";
    using var response=await http.PostAsync($"{path}/{op}?date={date}",form);
    var body=await response.Content.ReadAsStringAsync();
    if(!body.Contains(expected)||response.IsSuccessStatusCode!=ok||status!=null&&(int)response.StatusCode!=status)
        throw new Exception($"Expected {expected}, got {response.StatusCode}");
    Console.WriteLine("PASS "+(status?.ToString()??"")+" "+expected);
    return ok?await response.Content.ReadFromJsonAsync<Aurora.Contracts.WestDeliveryResult>():null;
}
await Destination(true);
config["WestDelivery:Enabled"]="false";
await Destination(false);
await Upload([1],"test.csv","",status:404);
config["WestDelivery:Enabled"]="true";
config["WestDelivery:TenantId"]=Guid.NewGuid().ToString();
await Destination(false);
await Upload([1],"test.csv","",status:404);
config["WestDelivery:TenantId"]=tenant.ToString();
role="aurora:Viewer";
await Destination(false);
await Upload([1],"test.csv","",status:403);
role="aurora:PowerUser";
await Destination(true);
await Check("T 1 001;T 2 missing","Row 3");
await Check("T 1 004","delivered");
await Check("T 1 foreign","not found");
await Check("T 1 001","preview",true);
await Check("U 1 001","authorized origin terminal");
await Check("T 1 001;U 2 002","one origin");
await Check("T 1 001;T 1 001","repeats");
await Check("T 1 ","original Pro");
await Check("T 0 001","positive Stop");
Task Csv(string content,string expected,bool ok=false) =>
    Upload(System.Text.Encoding.UTF8.GetBytes("STOP,OrigTrm,Pro,Note,Pro,Pcs\r\n"+content),"test.csv",expected,ok);
await Csv("1,T,001,,002,1","Pro columns disagree");
await Csv("1,T,001,,001,1\r\n2,T,missing,,missing,1","Row 3");
await Csv("1,T,001,,001,1\r\nTOTAL,,001,,001,1","positive Stop");
await Csv("1,T,001,,001","column count");
await Csv("1,T,001,,001,1\r\n2,T,001,,001,1","repeats");

var tiny=System.Text.Encoding.UTF8.GetBytes("STOP,OrigTrm,Pro\n1,T,001");
config["WestDelivery:Token"]=new string('Z',64);
await Upload(tiny,"test.csv","did not confirm",status:502);
config["WestDelivery:Token"]=token;
var first=await Upload(tiny,"test.csv","preview",true);
// A modified file must not assign the valid first PRO when a later row fails.
var incomplete=System.Text.Encoding.UTF8.GetBytes("STOP,OrigTrm,Pro\n1,T,001\n2,T,missing");
await Upload(incomplete,"test.csv","Row 3: PRO not found",preview:first!.Preview,status:400);
await Verify("clean");
await Upload(tiny,"test.csv","Preview the delivery",preview:"");
await Verify("change");
await Upload(tiny,"test.csv","changed",preview:first!.Preview,status:409);
var file=Environment.GetEnvironmentVariable("WEST_TEST_CSV") is {} sample ? await File.ReadAllBytesAsync(sample) :
    System.Text.Encoding.UTF8.GetBytes("STOP,OrigTrm,Pro\n"+string.Join("\n",new[]{1,2,2,3,3,3,4,5,5,5,6,7,8,9,10}.Select((stop,i)=>$"{stop},T,X{i:D3}")));
var plan=await Upload(file,"test.csv","preview",true);
if(string.IsNullOrEmpty(plan!.Origin) || plan.Shipments!=15 || plan.Stops!=10)throw new Exception("Wrong plan");
await Upload(file,"test.csv","changed",preview:plan.Preview,date:"2026-12-19",status:409);
await Verify("clean");
await Verify("fail");
await Upload(file,"test.csv","did not confirm",preview:plan.Preview,status:502);
await Verify("restore");
await Verify("clean");
var result=await Upload(file,"test.csv","created",true,plan.Preview);
var retry=await Upload(file,"test.csv","existing",true,plan.Preview);
if(result!.Number!=retry!.Number)throw new Exception("Duplicate");
await Upload(file,"test.csv","different details",date:"2026-12-19",status:409);
await Verify("verify");
await Destination(true);
await app.StopAsync();
}
finally
{
    if(!native.HasExited) await native.StandardInput.WriteLineAsync("stop");
    await native.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
}
record Context(Guid? TenantIdOrNull, Guid? UserIdOrNull):ITenantContext;
