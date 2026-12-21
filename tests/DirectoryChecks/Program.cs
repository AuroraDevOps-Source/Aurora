using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Aurora.Api.Features.Auth;
using Aurora.Api.Controllers;
using Aurora.Api.Features.Launcher;
using Aurora.Api.Middleware;
using Aurora.Contracts;
using Aurora.Infrastructure.Data;
using Aurora.Infrastructure.Entities;
using Aurora.Infrastructure.Tenancy;
using Aurora.Modules.Routing;
using Aurora.Integrations.Nova;
using Dapper;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Server.AspNetCore;
using SignInResult = Microsoft.AspNetCore.Mvc.SignInResult;

var connection=Environment.GetEnvironmentVariable("DIRECTORY_TEST_CONNECTION")??throw new Exception("Set DIRECTORY_TEST_CONNECTION to an empty disposable local aurora_directory_check_* database.");
var cs=new NpgsqlConnectionStringBuilder(connection);
if(cs.Host is not ("127.0.0.1" or "localhost") || cs.Database?.StartsWith("aurora_directory_check_")!=true)
    throw new Exception("Only a disposable local directory-check database is allowed.");
await using var owner=new NpgsqlConnection(connection);await owner.OpenAsync();
if(await owner.ExecuteScalarAsync<bool>("SELECT to_regclass('public.tenant') IS NOT NULL"))throw new Exception("Use an empty test database so the migration upgrade is tested.");
var companyA=Guid.NewGuid();var companyB=Guid.NewGuid();var platform=Guid.NewGuid();var adminA=Guid.NewGuid();var adminB=Guid.NewGuid();var power=Guid.NewGuid();var regular=Guid.NewGuid();
var root=Directory.GetCurrentDirectory();
foreach(var file in Directory.GetFiles(Path.Combine(root,"src/Aurora.Migrations/Scripts"),"*.sql").Order())
{
    if(Path.GetFileName(file)=="0084_shared_directory.sql")
    {
        await owner.ExecuteAsync("INSERT INTO tenant(id,name,slug) VALUES(@companyA,'Directory A',@a),(@companyB,'Directory B',@b)",new{companyA,companyB,a=companyA.ToString(),b=companyB.ToString()});
        foreach(var seed in new[]{(platform,"platform",companyA,"aurora:Admin",true),(adminA,"admin-a",companyA,"aurora:Admin",false),(adminB,"admin-b",companyB,"aurora:Admin",false),(power,"power",companyA,"aurora:PowerUser",false),(regular,"regular",companyA,"aurora:User",false)})
        {
            await owner.ExecuteAsync("""
                INSERT INTO "AspNetUsers"("Id","UserName","NormalizedUserName","Email","NormalizedEmail","EmailConfirmed","SecurityStamp","ConcurrencyStamp","PhoneNumberConfirmed","TwoFactorEnabled","LockoutEnabled","AccessFailedCount","Aurora_User","ManagementTenantId")
                VALUES(@id,@name,upper(@name),@email,upper(@email),true,@stamp,@stamp,false,false,true,0,@staff,@company);
                INSERT INTO user_tenant(tenant_id,user_id,is_default) VALUES(@company,@id,true);
                INSERT INTO "AspNetUserRoles"("TenantId","UserId","RoleId") SELECT @company,@id,"Id" FROM "AspNetRoles" WHERE "Name"=@role;
                """,new{id=seed.Item1,name=seed.Item2,company=seed.Item3,role=seed.Item4,staff=seed.Item5,email=seed.Item2+"@example.invalid",stamp=Guid.NewGuid().ToString()});
        }
        await owner.ExecuteAsync("INSERT INTO tenant_product(tenant_id,product_code) SELECT t,code FROM unnest(@ids) t CROSS JOIN product WHERE code IN ('aurora','hub')",new{ids=new[]{companyA,companyB}});
    }
    await owner.ExecuteAsync(await File.ReadAllTextAsync(file),commandTimeout:60);
}
int checks=0;
void Check(bool condition,string label){if(!condition)throw new Exception(label);checks++;Console.WriteLine("PASS "+label);}
Check(await owner.ExecuteScalarAsync<bool>("SELECT \"IsAuroraAdmin\" FROM \"AspNetUsers\" WHERE \"Id\"=@platform",new{platform}),"existing staff administrator migrates to AuroraAdmin");
Check(!await owner.ExecuteScalarAsync<bool>("SELECT \"IsAuroraAdmin\" FROM \"AspNetUsers\" WHERE \"Id\"=@adminA",new{adminA}),"customer administrator is never promoted to platform administrator");
Check(await owner.ExecuteScalarAsync<string>("SELECT access_level FROM user_tenant WHERE user_id=@power",new{power})==DirectoryLevels.TenantPowerUser,"existing power-user membership migrates correctly");
Check(await owner.ExecuteScalarAsync<int>("SELECT count(*) FROM user_product WHERE user_id=@regular AND is_allowed",new{regular})==1,"migration preserves existing app grants without granting every company app");

await using(var transaction=await owner.BeginTransactionAsync())
{
    var future=Guid.NewGuid();
    await owner.ExecuteAsync("""
        UPDATE "AspNetUsers" SET "Aurora_User"=true WHERE "Id"=@power;
        UPDATE tenant_product SET is_active=false WHERE tenant_id=@companyB AND product_code='aurora';
        INSERT INTO tenant(id,name,slug) VALUES(@future,'Future staff test','future-staff-test');
        INSERT INTO tenant_product(tenant_id,product_code) VALUES(@future,'aurora'),(@future,'hub');
        SET LOCAL ROLE aurora_app;
        """,new{power,future,companyB},transaction);
    async Task Actor(Guid id)=>await owner.ExecuteAsync("SELECT set_config('app.user_id',@actor,true)",new{actor=id.ToString()},transaction);
    Task<bool> Enter(Guid id)=>owner.ExecuteScalarAsync<bool>("SELECT aurora_select_login_tenant(@id)",new{id},transaction);
    await Actor(adminA);
    Check(!await Enter(future),"customer admin cannot enter an unrelated company");
    await Actor(power);
    Check(await owner.ExecuteScalarAsync<int>("SELECT count(*) FROM aurora_login_tenants() WHERE id IN (@companyB,@future)",new{companyB,future},transaction)==2,"staff chooser includes existing and future companies");
    Check(await Enter(companyB) && await Enter(future) && await Enter(future),"staff selection works repeatedly");
    await owner.ExecuteAsync("SELECT set_config('app.tenant_id',@tenant,true)",new{tenant=future.ToString()},transaction);
    Check((await owner.QueryAsync<string>("SELECT code FROM aurora_tenant_applications()",transaction:transaction)).SequenceEqual(["aurora"]),"staff receives Aurora without unrelated app grants");
    Check(!await owner.ExecuteScalarAsync<bool>("SELECT aurora_can_manage_users() OR aurora_is_platform_admin()",transaction:transaction),"staff power user remains non-admin");
    await owner.ExecuteAsync("RESET ROLE",transaction:transaction);
    Check(await owner.ExecuteScalarAsync<bool>("SELECT EXISTS(SELECT FROM user_product WHERE user_id=@power AND tenant_id=@companyB AND product_code='hub' AND is_allowed)",new{power,companyB},transaction),"staff can open a company with only Hub enabled");
    Check(await owner.ExecuteScalarAsync<string>("SELECT access_level FROM user_tenant WHERE user_id=@power AND tenant_id=@future",new{power,future},transaction)=="TenantPowerUser","staff retains power user level");
    await owner.ExecuteAsync("UPDATE tenant SET is_active=false WHERE id=@future",new{future},transaction);
    Check(!await Enter(future),"inactive company cannot be selected by staff");
    await owner.ExecuteAsync("UPDATE \"AspNetUsers\" SET \"Aurora_User\"=false WHERE \"Id\"=@power",new{power},transaction);
    Check(!await Enter(companyB) && await Enter(companyA),"staff revocation preserves only independent membership");
    await transaction.RollbackAsync();
}
cs.Options="-c role=aurora_app";
var builder=WebApplication.CreateBuilder();builder.WebHost.UseUrls("http://127.0.0.1:0");builder.Logging.ClearProviders();
builder.Configuration["Synchronization:LocalWorkspace"]="true";
builder.Services.AddSingleton(NpgsqlDataSource.Create(cs.ConnectionString));
builder.Services.AddHttpContextAccessor();builder.Services.AddScoped<ITenantContext,HttpTenantContext>();
builder.Services.AddScoped<NpgsqlConnectionFactory>();builder.Services.AddScoped<TenantConnectionInterceptor>();
builder.Services.AddDbContext<AuroraDbContext>((sp,o)=>{o.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>());o.AddInterceptors(sp.GetRequiredService<TenantConnectionInterceptor>());});
builder.Services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
builder.Services.AddOpenIddict().AddCore(o=>o.UseEntityFrameworkCore().UseDbContext<AuroraDbContext>().ReplaceDefaultEntities<Guid>());
builder.Services.AddIdentityCore<ApplicationUser>(o=>{LoginPasswordPolicy.Configure(o.Password);o.User.RequireUniqueEmail=true;}).AddRoles<ApplicationRole>().AddEntityFrameworkStores<AuroraDbContext>().AddSignInManager().AddDefaultTokenProviders();
builder.Services.AddAuthentication("check").AddScheme<AuthenticationSchemeOptions,CheckAuthentication>("check",_=>{})
    .AddScheme<AuthenticationSchemeOptions,CheckAuthentication>(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme,_=>{})
    .AddCookie(IdentityConstants.ApplicationScheme);
builder.Services.AddAuthorization();
builder.Services.Configure<FirebirdRoutingOptions>(_=>{});builder.Services.AddScoped<NovaUserConnections>();builder.Services.AddScoped<AdminUsers>();builder.Services.AddScoped<DirectoryTenants>();builder.Services.AddScoped<PersonalApplications>();
var invitations=new RecordingInvitation();builder.Services.AddSingleton<IInvitationEmail>(invitations);
await using var app=builder.Build();app.UseAuthentication();app.UseMiddleware<TenantResolutionMiddleware>();app.UseMiddleware<UserAccessMiddleware>();app.UseAuthorization();
app.MapAdminUserEndpoints();app.MapDirectoryTenantEndpoints();app.MapPersonalApplicationEndpoints();app.MapLoginEndpoints();app.MapLauncherEndpoints();
app.MapGet("/api/v1/routing/check",()=>Results.Ok()).RequireAuthorization();
await app.StartAsync();using var client=new HttpClient{BaseAddress=new Uri(app.Urls.Single())};
void As(Guid user,Guid company,string? forgedRole=null){client.DefaultRequestHeaders.Clear();client.DefaultRequestHeaders.Add("X-Check-User",user.ToString());client.DefaultRequestHeaders.Add("X-Check-Tenant",company.ToString());if(forgedRole is not null)client.DefaultRequestHeaders.Add("X-Check-Role",forgedRole);}
async Task Status(HttpResponseMessage response,HttpStatusCode expected,string label){var body=await response.Content.ReadAsStringAsync();Check(response.StatusCode==expected,label+" ["+(int)response.StatusCode+"]"+(response.StatusCode==expected?"":" "+body));response.Dispose();}
async Task<AdminUserDto> ReadUser(Guid id)=>(await client.GetFromJsonAsync<AdminUserDto[]>("/api/v1/directory/users"))!.Single(u=>u.Id==id);
AdminUserEdit Edit(AdminUserDto u)=>new(u.UserName,u.Email,u.Level,null,u.Revision,IsActive:u.IsActive,Applications:u.Applications);
async Task<DirectoryIdentity?> Access(Guid user,Guid company)
{
    await using var c=new NpgsqlConnection(cs.ConnectionString);await c.OpenAsync();await c.ExecuteAsync("SELECT set_config('app.tenant_id',@company,false),set_config('app.user_id',@user,false)",new{company=company.ToString(),user=user.ToString()});
    Check(await c.ExecuteScalarAsync<string>("SELECT current_user")=="aurora_app","access calculation runs under restricted database role");
    return await DirectoryIdentity.Load(c,company,user,default);
}
async Task<IActionResult> Refresh(Guid user,Guid company)
{
    await using var scope=app.Services.CreateAsyncScope();
    var context=new DefaultHttpContext{RequestServices=scope.ServiceProvider};
    context.Request.Headers["X-Check-User"]=user.ToString();context.Request.Headers["X-Check-Tenant"]=company.ToString();
    context.Request.Headers["X-Check-Role"]="AuroraAdmin";
    context.Features.Set(new OpenIddictServerAspNetCoreFeature{Transaction=new OpenIddictServerTransaction{Request=new OpenIddictRequest{GrantType=OpenIddictConstants.GrantTypes.RefreshToken}}});
    scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>().HttpContext=context;
    var controller=ActivatorUtilities.CreateInstance<AuthorizationController>(scope.ServiceProvider);
    controller.ControllerContext=new ControllerContext{HttpContext=context};
    return await controller.Exchange();
}
try
{
    await Status(await client.GetAsync("/api/v1/directory/users"),HttpStatusCode.Unauthorized,"anonymous directory requests are rejected");
    As(power,companyA,"AuroraAdmin");await Status(await client.GetAsync("/api/v1/directory/users"),HttpStatusCode.Forbidden,"stored power-user level overrides forged or stale administrator claims");
    As(regular,companyA);await Status(await client.GetAsync("/api/v1/directory/users"),HttpStatusCode.Forbidden,"TenantUser cannot list or manage users");
    As(adminA,companyB);await Status(await client.GetAsync("/api/v1/directory/users"),HttpStatusCode.Unauthorized,"changing tenant without membership is rejected");
    As(adminA,companyA);
    await Status(await client.GetAsync("/api/v1/routing/check"),HttpStatusCode.OK,"assigned Aurora access still reaches business APIs");
    await Status(await client.GetAsync("/api/v1/admin/users"),HttpStatusCode.OK,"existing user-management route remains an alias");
    var list=await client.GetFromJsonAsync<AdminUserDto[]>("/api/v1/directory/users");Check(!list!.Any(u=>u.Id==adminB),"TenantAdmin cannot see another company's users");
    await Status(await client.DeleteAsync($"/api/v1/directory/users/{adminB}?revision=invalid"),HttpStatusCode.NotFound,"cross-company user removal is rejected");
    await Status(await client.GetAsync("/api/v1/directory/tenants"),HttpStatusCode.Forbidden,"TenantAdmin cannot enumerate all companies");
    const string globalUsers="/api/v1/directory/all-users";
    var remoteUrl=$"/api/v1/directory/tenants/{companyB}/users/{adminB}";
    As(adminA,companyA,"AuroraAdmin");
    await Status(await client.GetAsync(globalUsers),HttpStatusCode.Forbidden,"forged role cannot read the global directory");
    await Status(await client.PostAsync(remoteUrl+"/invitation",null),HttpStatusCode.Forbidden,"TenantAdmin cannot send invitations across companies");
    As(platform,companyA);
    var global=(await client.GetFromJsonAsync<CompanyDirectory[]>(globalUsers))!;
    Check(global.Length==1 && global[0].TenantId==companyA && global[0].Name=="Directory A" && global[0].Users.All(u=>u.Id!=adminB),"legacy directory returns only the signed-in company");
    await Status(await client.GetAsync($"/api/v1/directory/users/{adminB}"),HttpStatusCode.NotFound,"platform cannot fetch a different company's ordinary user");
    await Status(await client.DeleteAsync($"{remoteUrl}?revision=invalid"),HttpStatusCode.Forbidden,"company-qualified route cannot override signed tenant");
    await owner.ExecuteAsync("UPDATE \"AspNetUsers\" SET \"IsAuroraAdmin\"=true WHERE \"Id\"=@adminB",new{adminB});
    var remote=await ReadUser(adminB);
    Check(remote.IsAuroraAdmin && !remote.IsMember && remote.CanEditProfile && remote.Applications!.Length==0,"AuroraAdmin sees other AuroraAdmins without exposing their company grants");
    As(adminA,companyA);
    await Status(await client.GetAsync($"/api/v1/directory/users/{adminB}"),HttpStatusCode.NotFound,"TenantAdmin cannot see remote AuroraAdmins");
    As(platform,companyA);
    await Status(await client.PutAsJsonAsync($"/api/v1/directory/users/{adminB}",Edit(remote) with{UserName="remote-admin",LoginPassword=Guid.NewGuid().ToString("N")}),HttpStatusCode.OK,"platform-only profile and password can be saved together");
    Check(await owner.ExecuteScalarAsync<bool>("SELECT NOT EXISTS(SELECT FROM user_tenant WHERE tenant_id=@companyA AND user_id=@adminB)",new{companyA,adminB}),"platform-only edits never create a membership");
    await Status(await client.PutAsJsonAsync($"/api/v1/directory/users/{adminB}",Edit(await ReadUser(adminB)) with{AccountActive=false}),HttpStatusCode.BadRequest,"disable checkbox protects the last administrator in other companies");
    await owner.ExecuteAsync("UPDATE \"AspNetUsers\" SET \"IsAuroraAdmin\"=false WHERE \"Id\"=@adminB",new{adminB});
    As(adminA,companyA);
    var regularRow=await ReadUser(regular);
    await Status(await client.PutAsJsonAsync($"/api/v1/directory/users/{regular}",Edit(regularRow) with{UserName="regular-renamed"}),HttpStatusCode.OK,"profile owner can update a username centrally");
    Check(await owner.ExecuteScalarAsync<bool>("SELECT \"EmailConfirmed\" FROM \"AspNetUsers\" WHERE \"Id\"=@regular",new{regular}),"username edits preserve an unchanged confirmed email");
    regularRow=await ReadUser(regular);
    await Status(await client.PutAsJsonAsync($"/api/v1/directory/users/{regular}/platform-access",new PlatformAccessEdit(true,true,regularRow.Revision)),HttpStatusCode.Forbidden,"TenantAdmin cannot grant AuroraAdmin");
    await Status(await client.PutAsJsonAsync($"/api/v1/directory/users/{regular}",Edit(regularRow) with{IsAuroraAdmin=true}),HttpStatusCode.Forbidden,"user editor cannot let TenantAdmin grant AuroraAdmin");
    As(platform,companyA);
    await owner.ExecuteAsync("UPDATE \"AspNetUsers\" SET \"ManagementTenantId\"=@companyB WHERE \"Id\"=@regular",new{companyB,regular});
    regularRow=await ReadUser(regular);
    Check(regularRow.CanEdit && regularRow.CanEditProfile,"AuroraAdmin can open and edit a user owned by another company");
    await Status(await client.PutAsJsonAsync($"/api/v1/directory/users/{regular}",Edit(regularRow) with{UserName="shared-renamed",IsAuroraAdmin=true}),HttpStatusCode.OK,"user editor saves a shared profile and AuroraAdmin level together");
    regularRow=await ReadUser(regular);Check(regularRow.IsAuroraAdmin && regularRow.UserName=="shared-renamed","profile and platform level persist together");
    Check((await Access(regular,companyA))!.Roles.Contains("aurora:Admin"),"AuroraAdmin has administrator permissions in an enabled application regardless of company level");
    await Status(await client.PutAsJsonAsync($"/api/v1/directory/users/{regular}",Edit(regularRow) with{IsAuroraAdmin=false}),HttpStatusCode.OK,"user editor can return another AuroraAdmin to a tenant level");
    Check(!(await ReadUser(regular)).IsAuroraAdmin,"user editor persists platform demotion");
    var selfRow=await ReadUser(platform);
    await Status(await client.PutAsJsonAsync($"/api/v1/directory/users/{platform}",Edit(selfRow) with{UserName="must-not-save",IsAuroraAdmin=false}),HttpStatusCode.BadRequest,"user editor prevents self-demotion");
    Check((await ReadUser(platform)).UserName==selfRow.UserName,"failed platform changes roll back profile edits atomically");
    await owner.ExecuteAsync("UPDATE \"AspNetUsers\" SET \"ManagementTenantId\"=@companyA WHERE \"Id\"=@regular",new{companyA,regular});
    As(adminA,companyA);
    var invitation=new AdminUserEdit("invited","invited@example.invalid",DirectoryLevels.TenantUser,null,"",Applications:[new("hub",true)]);
    using var createdResponse=await client.PostAsJsonAsync("/api/v1/directory/users",invitation);
    Check(createdResponse.IsSuccessStatusCode,"TenantAdmin creates an invited user");
    var created=(await createdResponse.Content.ReadFromJsonAsync<AdminUserCreated>())!;var invited=created.Id;
    Check(created.Invitation.Sent && invitations.Calls==1,"invitation runs after account creation through the email service");
    var invitedRow=await ReadUser(invited);Check(invitedRow.InvitationPending && invitedRow.Applications!.Single(a=>a.Code=="hub").IsAllowed,"new membership has requested app access and pending password setup");
    await Status(await client.PutAsJsonAsync($"/api/v1/directory/users/{invited}",Edit(invitedRow) with{Level="AuroraAdmin"}),HttpStatusCode.BadRequest,"platform role cannot be smuggled into a tenant level");
    await Status(await client.PutAsJsonAsync($"/api/v1/directory/users/{invited}",Edit(invitedRow) with{Applications=[new("freightops",true)]}),HttpStatusCode.BadRequest,"company-disabled app cannot be granted");
    await Status(await client.PutAsJsonAsync($"/api/v1/directory/users/{invited}",Edit(invitedRow) with{Revision="stale"}),HttpStatusCode.Conflict,"stale user edits return a conflict");
    await Status(await client.PutAsJsonAsync($"/api/v1/directory/users/{invited}",Edit(invitedRow) with{LoginPassword="override"}),HttpStatusCode.Forbidden,"tenant endpoint cannot reset a shared password");
    // Complete the real invitation token flow without sending mail or using production credentials.
    await using(var scope=app.Services.CreateAsyncScope())
    {
        var manager=scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();var account=(await manager.FindByIdAsync(invited.ToString()))!;
        Check(account.PasswordHash is null,"invitation has no reusable default password hash");
        Check(!(await FirstLogin.Complete(manager,account,FirstLogin.TemporaryPassword,"invalid","personal-test-password")).Succeeded,"invalid invitation token is rejected");
        Check((await FirstLogin.Complete(manager,account,FirstLogin.TemporaryPassword,invitations.Token!,"personal-test-password")).Succeeded,"valid invitation sets the personal password");
        Check(account.EmailConfirmed,"email is confirmed only through the valid invitation");
        Check(!(await FirstLogin.Complete(manager,account,FirstLogin.TemporaryPassword,invitations.Token!,"another-password")).Succeeded,"invitation cannot be replayed");
    }
    As(invited,companyA);await Status(await client.GetAsync("/api/v1/directory/session"),HttpStatusCode.OK,"Hub-only user can access shared account API");
    Check((await client.GetFromJsonAsync<ProductDto[]>("/api/v1/me/products"))!.Select(p=>p.Code).SequenceEqual(["hub"]),"launcher exposes only the user's effective application grants");
    await Status(await client.GetAsync("/api/v1/routing/check"),HttpStatusCode.Forbidden,"Hub-only user cannot call Aurora business APIs");
    var access=await Access(invited,companyA);Check(access!.Audiences.Contains("hub-api") && access.Audiences.Contains(DirectoryIdentity.Audience) && !access.Audiences.Contains("aurora-api"),"token audiences follow effective app grants plus shared directory");
    Check(access.Roles.Contains("hub:User") && !access.Roles.Contains("hub:Admin"),"tenant level maps to least-privileged Hub role");
    await owner.ExecuteAsync("INSERT INTO \"AspNetUserRoles\"(\"TenantId\",\"UserId\",\"RoleId\") SELECT @companyA,@invited,\"Id\" FROM \"AspNetRoles\" WHERE \"Name\"='hub:Admin' ON CONFLICT DO NOTHING",new{companyA,invited});
    var refreshed=(SignInResult)await Refresh(invited,companyA);
    Check(refreshed.Principal.GetResources().Contains("hub-api") && !refreshed.Principal.IsInRole("AuroraAdmin") && !refreshed.Principal.IsInRole("hub:Admin"),"refresh replaces stale roles and audiences using the current membership level");
    await Status(await client.PutAsJsonAsync("/api/v1/me/apps/aurora",new MyAppSetting(true)),HttpStatusCode.Forbidden,"user cannot grant themselves an unassigned app");
    await Status(await client.PutAsJsonAsync("/api/v1/me/apps/hub",new MyAppSetting(false)),HttpStatusCode.NoContent,"user can turn off an assigned app");
    access=await Access(invited,companyA);Check(!access!.Audiences.Contains("hub-api") && !access.Roles.Any(r=>r.StartsWith("hub:")),"disabled app disappears from both audiences and roles");
    refreshed=(SignInResult)await Refresh(invited,companyA);
    Check(!refreshed.Principal.GetResources().Contains("hub-api") && refreshed.Principal.GetResources().Contains(DirectoryIdentity.Audience),"refresh drops a disabled app's audience and retains shared account access");
    await Status(await client.GetAsync("/api/v1/directory/session"),HttpStatusCode.OK,"account API remains available with every app off");
    Check((await client.GetFromJsonAsync<ProductDto[]>("/api/v1/me/products"))!.Length==0,"personal app switch removes its launcher entry");
    await Status(await client.PutAsJsonAsync("/api/v1/me/apps/hub",new MyAppSetting(true)),HttpStatusCode.NoContent,"user can re-enable an assigned app");
    // The same identity joins another company; no new login or password is created.
    As(adminB,companyB);using var linkedResponse=await client.PostAsJsonAsync("/api/v1/directory/users",invitation with{UserName="different-entered-name"});
    Check(linkedResponse.IsSuccessStatusCode,"another company can invite an existing Aurora identity");
    var linked=(await linkedResponse.Content.ReadFromJsonAsync<AdminUserCreated>())!;Check(linked.Id==invited,"email invitation reuses the permanent identity ID");
    var linkedRow=await ReadUser(invited);Check(linkedRow.UserName=="invited" && !linkedRow.CanEditProfile,"linking preserves the original profile and ownership");
    await Status(await client.PutAsJsonAsync($"/api/v1/directory/users/{invited}",Edit(linkedRow) with{Email="takeover@example.invalid"}),HttpStatusCode.BadRequest,"other-company admin cannot change the shared login email");
    await Status(await client.PutAsJsonAsync($"/api/v1/directory/users/{invited}",Edit(linkedRow) with{Level=DirectoryLevels.TenantPowerUser}),HttpStatusCode.OK,"other-company admin can manage their own membership level");
    client.DefaultRequestHeaders.Clear();
    await Status(await client.PostAsJsonAsync("/api/auth/login",new LoginRequest("invited","wrong-password")),HttpStatusCode.Unauthorized,"company choices require the correct password");
    using(var choices=await client.PostAsJsonAsync("/api/auth/login",new LoginRequest("invited","personal-test-password")))
    {
        Check(choices.StatusCode==HttpStatusCode.Accepted,"ordinary shared user receives the company chooser");
        Check((await choices.Content.ReadFromJsonAsync<LoginTenant[]>())!.Select(t=>t.Id).ToHashSet().SetEquals([companyA,companyB]),"company chooser contains only active memberships");
    }
    await Status(await client.PostAsJsonAsync("/api/auth/login",new LoginRequest("invited","personal-test-password",Guid.NewGuid())),HttpStatusCode.BadRequest,"login cannot select an unrelated company");
    await Status(await client.PostAsJsonAsync("/api/auth/login",new LoginRequest("invited","personal-test-password",companyB)),HttpStatusCode.OK,"shared user can sign in to a selected company");
    As(adminA,companyA);invitedRow=await ReadUser(invited);
    As(platform,companyA);
    global=(await client.GetFromJsonAsync<CompanyDirectory[]>(globalUsers))!;
    Check(global.Single().Users.Single(u=>u.Id==invited).Revision==invitedRow.Revision,"shared users appear once with current membership only");
    await Status(await client.PutAsJsonAsync($"/api/v1/directory/tenants/{companyB}/users/{invited}",Edit(invitedRow)),HttpStatusCode.Forbidden,"cannot edit another company through a shared user");
    As(adminA,companyA);
    await Status(await client.DeleteAsync($"/api/v1/directory/users/{invited}?revision={Uri.EscapeDataString(invitedRow.Revision)}"),HttpStatusCode.OK,"remove access disables only the selected membership");
    Check(await owner.ExecuteScalarAsync<bool>("SELECT EXISTS(SELECT FROM \"AspNetUsers\" WHERE \"Id\"=@invited)",new{invited}),"removal retains the shared identity and history references");
    As(invited,companyA);await Status(await client.GetAsync("/api/v1/directory/session"),HttpStatusCode.Unauthorized,"disabled membership rejects an existing session on next Aurora request");
    Check(await Refresh(invited,companyA) is ForbidResult,"disabled membership cannot refresh an old token");
    As(invited,companyB);await Status(await client.GetAsync("/api/v1/directory/session"),HttpStatusCode.OK,"other-company membership remains usable");
    As(platform,companyA);var adminRow=await ReadUser(adminA);
    // Platform has an independent administrative role; demote its local level to test the last customer admin.
    await owner.ExecuteAsync("UPDATE user_tenant SET access_level='TenantUser' WHERE user_id=@platform",new{platform});
    await Status(await client.DeleteAsync($"/api/v1/directory/users/{adminA}?revision={Uri.EscapeDataString(adminRow.Revision)}"),HttpStatusCode.BadRequest,"last active TenantAdmin is protected");
    var platformRow=await ReadUser(platform);
    await Status(await client.PutAsJsonAsync($"/api/v1/directory/users/{platform}/platform-access",new PlatformAccessEdit(false,true,platformRow.Revision)),HttpStatusCode.BadRequest,"AuroraAdmin cannot remove their own platform access");
    var tenantEdit=new DirectoryTenantEdit("New company","new-"+Guid.NewGuid().ToString("N"),true,0,[new("hub",true)]);
    using var tenantCreated=await client.PostAsJsonAsync("/api/v1/directory/tenants",tenantEdit);Check(tenantCreated.IsSuccessStatusCode,"AuroraAdmin can create a company centrally");
    var all=await client.GetFromJsonAsync<DirectoryTenant[]>("/api/v1/directory/tenants");var fresh=all!.Single(t=>t.Slug==tenantEdit.Slug);
    Check(fresh.Applications.Single(a=>a.Code=="hub").IsEnabled,"new company receives its selected app entitlement");
    await Status(await client.PutAsJsonAsync($"/api/v1/directory/tenants/{fresh.Id}",tenantEdit with{Revision=999}),HttpStatusCode.Conflict,"stale company edits are rejected");
    regularRow=await ReadUser(regular);
    await Status(await client.PutAsJsonAsync($"/api/v1/directory/users/{regular}/platform-access",new PlatformAccessEdit(true,true,regularRow.Revision)),HttpStatusCode.NoContent,"AuroraAdmin can explicitly appoint another platform administrator");
    As(regular,companyA);await Status(await client.GetAsync("/api/v1/directory/tenants"),HttpStatusCode.OK,"new platform role is effective without waiting for stale claims");
    await using(var selection=new NpgsqlConnection(cs.ConnectionString))
    {
        await selection.OpenAsync();await selection.ExecuteAsync("SELECT set_config('app.user_id',@user,false)",new{user=regular.ToString()});
        Check(await selection.ExecuteScalarAsync<bool>("SELECT public.aurora_select_login_tenant(@id)",new{fresh.Id}),"platform administrator can enter a new company");
    }
    As(regular,fresh.Id);await Status(await client.GetAsync("/api/v1/directory/users"),HttpStatusCode.OK,"new company can be administered without an Aurora app subscription");
    As(platform,companyA);regularRow=await ReadUser(regular);
    await Status(await client.PutAsJsonAsync($"/api/v1/directory/users/{regular}/platform-access",new PlatformAccessEdit(false,true,regularRow.Revision)),HttpStatusCode.BadRequest,"platform demotion protects the last administrator of an automatically joined company");
    await owner.ExecuteAsync("INSERT INTO user_tenant(tenant_id,user_id,access_level) VALUES(@tenant,@adminA,'TenantAdmin')",new{tenant=fresh.Id,adminA});
    await Status(await client.PutAsJsonAsync($"/api/v1/directory/users/{regular}/platform-access",new PlatformAccessEdit(false,true,regularRow.Revision)),HttpStatusCode.NoContent,"platform role can be revoked once another company administrator exists");
    As(regular,fresh.Id);await Status(await client.GetAsync("/api/v1/directory/session"),HttpStatusCode.Unauthorized,"revoking platform access also disables automatically joined staff memberships");
    As(regular,companyA);await Status(await client.GetAsync("/api/v1/directory/session"),HttpStatusCode.OK,"platform revocation preserves the original customer membership");
    await Status(await client.GetAsync("/api/v1/directory/tenants"),HttpStatusCode.Forbidden,"revoked platform role loses global company access immediately");
    As(platform,companyB);await owner.ExecuteAsync("INSERT INTO user_tenant(tenant_id,user_id,access_level) VALUES(@companyB,@platform,'TenantAdmin')",new{companyB,platform});
    var companyBRow=(await client.GetFromJsonAsync<DirectoryTenant[]>("/api/v1/directory/tenants"))!.Single(t=>t.Id==companyB);
    var disableHub=new DirectoryTenantEdit(companyBRow.Name,companyBRow.Slug,true,companyBRow.Revision,companyBRow.Applications.Select(a=>a with{IsEnabled=a.Code!="hub" && a.IsEnabled}).ToArray());
    await Status(await client.PutAsJsonAsync($"/api/v1/directory/tenants/{companyB}",disableHub),HttpStatusCode.OK,"company entitlement can be turned off centrally");
    Check(!(await Access(invited,companyB))!.Audiences.Contains("hub-api"),"company entitlement overrides an allowed and enabled user app");
    As(adminB,companyB);linkedRow=await ReadUser(invited);
    await Status(await client.PutAsJsonAsync($"/api/v1/directory/users/{invited}",Edit(linkedRow)),HttpStatusCode.OK,"editing a user preserves existing grants while a company app is disabled");
    As(platform,companyA);companyBRow=(await client.GetFromJsonAsync<DirectoryTenant[]>("/api/v1/directory/tenants"))!.Single(t=>t.Id==companyB);
    await Status(await client.PutAsJsonAsync($"/api/v1/directory/tenants/{companyB}",new DirectoryTenantEdit(companyBRow.Name,companyBRow.Slug,false,companyBRow.Revision,companyBRow.Applications)),HttpStatusCode.OK,"platform administrator can disable another company");
    As(invited,companyB);await Status(await client.GetAsync("/api/v1/directory/session"),HttpStatusCode.Unauthorized,"disabled company blocks its active memberships");
    Check(await Refresh(invited,companyB) is ForbidResult,"disabled company cannot refresh old tokens");
    As(platform,companyA);regularRow=await ReadUser(regular);
    await Status(await client.PutAsJsonAsync($"/api/v1/directory/users/{regular}/platform-access",new PlatformAccessEdit(false,false,regularRow.Revision)),HttpStatusCode.NoContent,"AuroraAdmin can disable a shared account");
    As(regular,companyA);await Status(await client.GetAsync("/api/v1/directory/session"),HttpStatusCode.Unauthorized,"globally disabled account loses its original company session");
    Check(await Refresh(regular,companyA) is ForbidResult,"globally disabled account cannot refresh a token");
    As(platform,companyA);regularRow=await ReadUser(regular);
    await Status(await client.PutAsJsonAsync($"/api/v1/directory/users/{regular}/platform-access",new PlatformAccessEdit(false,true,regularRow.Revision)),HttpStatusCode.NoContent,"AuroraAdmin can restore the shared account");
    As(regular,companyA);await Status(await client.GetAsync("/api/v1/directory/session"),HttpStatusCode.OK,"restoring an account retains its active company membership");
    Check(await owner.ExecuteScalarAsync<int>("SELECT count(*) FROM directory_audit WHERE tenant_id=ANY(@ids)",new{ids=new[]{companyA,companyB,fresh.Id}})>=7,"directory changes are audited without password or token payloads");
    var initial=Guid.NewGuid().ToString("N");
    var direct=new AdminUserEdit("new-admin","new-admin@example.invalid",DirectoryLevels.TenantUser,initial,"",IsAuroraAdmin:true);
    var sent=invitations.Calls;
    As(adminA,companyA,"AuroraAdmin");
    await Status(await client.PostAsJsonAsync("/api/v1/directory/users",direct with{IsAuroraAdmin=null}),HttpStatusCode.Forbidden,"TenantAdmin cannot supply initial passwords even with a forged role");
    As(platform,companyA);
    await Status(await client.PostAsJsonAsync("/api/v1/directory/users",direct with{LoginPassword="short"}),HttpStatusCode.BadRequest,"short password rejected");
    await Status(await client.PostAsJsonAsync("/api/v1/admin/users",direct with{Email="ADMIN-B@example.invalid"}),HttpStatusCode.Conflict,"existing email cannot be taken over through the legacy alias");
    using var response=await client.PostAsJsonAsync("/api/v1/directory/users",direct);
    Check(response.IsSuccessStatusCode,"platform administrator can create an AuroraAdmin with a password");
    var added=(await response.Content.ReadFromJsonAsync<AdminUserCreated>())!;
    var row=await ReadUser(added.Id);
    Check(row.IsAuroraAdmin && !row.InvitationPending && !added.Invitation.Sent && invitations.Calls==sent,"new account is active without sending email");
    var editUrl=$"/api/v1/directory/users/{row.Id}";
    await Status(await client.PutAsJsonAsync(editUrl,Edit(row) with{LoginPassword=""}),HttpStatusCode.OK,"empty inline password preserves credentials");
    row=await ReadUser(row.Id);
    As(adminA,companyA);
    await Status(await client.PutAsJsonAsync(editUrl,Edit(row) with{AccountActive=false}),HttpStatusCode.Forbidden,"TenantAdmin cannot disable accounts");
    As(platform,companyA);
    await Status(await client.PutAsJsonAsync(editUrl,Edit(row) with{AccountActive=false}),HttpStatusCode.OK,"disable checkbox saves");
    row=await ReadUser(row.Id);
    Check(!row.AccountActive && row.IsActive,"disable checkbox preserves membership");
    await Status(await client.PutAsJsonAsync(editUrl,Edit(row) with{AccountActive=true}),HttpStatusCode.OK,"unchecking enables account");
    row=await ReadUser(row.Id);
    await Status(await client.PutAsJsonAsync(editUrl,Edit(row) with{AccountActive=false,LoginPassword=Guid.NewGuid().ToString()}),HttpStatusCode.BadRequest,"conflicting password and disable edit is rejected");
    Check((await ReadUser(row.Id)).Revision==row.Revision,"failed multi-field save rolls back the account change");
    client.DefaultRequestHeaders.Clear();
    await Status(await client.PostAsJsonAsync("/api/auth/login",new LoginRequest(row.UserName,initial)),HttpStatusCode.Accepted,"new platform login reaches company selection with initial password");
    var replacement=Guid.NewGuid().ToString("N");
    ClaimsPrincipal oldCookie;
    await using(var scope=app.Services.CreateAsyncScope())
    {
        var manager=scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var signIn=scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
        oldCookie=await signIn.CreateUserPrincipalAsync((await manager.FindByIdAsync(row.Id.ToString()))!);
    }
    var resetUrl=$"/api/v1/directory/tenants/{companyA}/users/{row.Id}/reset-password";
    var reset=new AdminPasswordReset(row.Revision,replacement);
    var payload=System.Text.Json.JsonSerializer.SerializeToElement(reset,System.Text.Json.JsonSerializerOptions.Web);
    Check(payload.EnumerateObject().Select(p=>p.Name).ToHashSet().SetEquals(["revision","newPassword"]),"reset payload only contains the revision and new password");
    await Status(await client.PostAsJsonAsync(resetUrl,reset),HttpStatusCode.Unauthorized,"anonymous reset refused");
    As(adminA,companyA,"AuroraAdmin");
    await Status(await client.PostAsJsonAsync(resetUrl,reset),HttpStatusCode.Forbidden,"TenantAdmin cannot reset another account with a forged role");
    As(row.Id,companyA);
    await Status(await client.PostAsJsonAsync(resetUrl,reset),HttpStatusCode.BadRequest,"use normal change password for self");
    As(regular,companyA,"AuroraAdmin");
    await Status(await client.PostAsJsonAsync(resetUrl,reset),HttpStatusCode.Forbidden,"revoked platform access blocks a stale administrator session");
    As(platform,companyA);
    await Status(await client.PostAsJsonAsync(resetUrl,reset with{NewPassword="          "}),HttpStatusCode.BadRequest,"blank password rejected");
    await Status(await client.PostAsJsonAsync(resetUrl,reset with{NewPassword="short"}),HttpStatusCode.BadRequest,"rejects short reset password");
    await Status(await client.PostAsJsonAsync(resetUrl,reset with{Revision="old"}),HttpStatusCode.Conflict,"stale reset refused");
    await owner.ExecuteAsync("""
        INSERT INTO "OpenIddictTokens"("Id","Subject","Type","Status","ConcurrencyToken") VALUES(gen_random_uuid(),@subject,'refresh_token','valid',gen_random_uuid()::text)
        """,new{subject=row.Id.ToString()});
    await Status(await client.PutAsJsonAsync(editUrl,Edit(row) with{LoginPassword=replacement}),HttpStatusCode.OK,"inline password field resets a password on save");
    await Status(await client.PostAsJsonAsync(resetUrl,reset),HttpStatusCode.Conflict,"old reset request cannot be replayed");
    Check(await owner.ExecuteScalarAsync<bool>("SELECT EXISTS(SELECT FROM \"OpenIddictTokens\" WHERE \"Subject\"=@subject AND \"Status\"='revoked')",new{subject=row.Id.ToString()}),"previous refresh token revoked");
    Check(await owner.ExecuteScalarAsync<int>("SELECT count(*) FROM directory_audit WHERE tenant_id=@companyA AND actor_id=@platform AND subject_id=@id AND action='PasswordReset'",new{companyA,platform,row.Id})==1,"only successful reset recorded in directory audit");
    Check((await ReadUser(row.Id)).IsAuroraAdmin && invitations.Calls==sent,"reset preserves privileges and sends no email");
    await using(var scope=app.Services.CreateAsyncScope())
    {
        var signIn=scope.ServiceProvider.GetRequiredService<SignInManager<ApplicationUser>>();
        Check(await signIn.ValidateSecurityStampAsync(oldCookie) is null,"old sign-in cookie fails security stamp validation");
    }
    client.DefaultRequestHeaders.Clear();
    await Status(await client.PostAsJsonAsync("/api/auth/login",new LoginRequest(row.UserName,initial)),HttpStatusCode.Unauthorized,"old password no longer works");
    await Status(await client.PostAsJsonAsync("/api/auth/login",new LoginRequest(row.UserName,replacement)),HttpStatusCode.Accepted,"reset password signs in to the company chooser");
    Console.WriteLine($"{checks} shared-directory checks passed; no email or external app calls were made.");
}
finally{await app.StopAsync();}

sealed class RecordingInvitation : IInvitationEmail
{
    public int Calls;public string? Token;
    public Task<InvitationEmailResult> Send(Guid userId,string userName,string email,CancellationToken ct,string? password=null,string? invitationToken=null)
    {Calls++;Token=invitationToken;return Task.FromResult(new InvitationEmailResult(true,null));}
}
sealed class CheckAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,ILoggerFactory logger,UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options,logger,encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if(!Request.Headers.TryGetValue("X-Check-User",out var user))return Task.FromResult(AuthenticateResult.NoResult());
        var claims=new List<Claim>{new("sub",user.ToString()),new("tenant_id",Request.Headers["X-Check-Tenant"].ToString())};
        if(Request.Headers.TryGetValue("X-Check-Role",out var role))claims.Add(new("role",role.ToString()));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims,Scheme.Name,"name","role")),Scheme.Name)));
    }
}
