using Aurora.Integrations.Nova;
using System.Security.Claims;
using System.Text.Json;
using Aurora.Contracts;
using Aurora.Infrastructure.Data;
using Aurora.Infrastructure.Tenancy;
using Aurora.Modules.Routing;
using Dapper;
using FirebirdSql.Data.FirebirdClient;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace Aurora.Api.Features.Auth;

public sealed record StoredNovaConnection(string Host,int Port,string Database,string UserName,string ProtectedPassword,string SourceKey)
{
    public string? TimeZoneId { get; init; }
}

public sealed class NovaUserConnections(IDataProtectionProvider protection,IOptionsMonitor<FirebirdRoutingOptions> defaults)
{
    public const string ItemsKey="Aurora.UserNovaOptions";
    private IDataProtector Protector=>protection.CreateProtector("Aurora.NovaUserPassword.v1");
    public FirebirdRoutingOptions Default=>defaults.CurrentValue;
    public StoredNovaConnection? Read(string? json)=>json is null?null:JsonSerializer.Deserialize<StoredNovaConnection>(json);
    public StoredNovaConnection Build(NovaConnectionSettings input,StoredNovaConnection? existing)
    {
        var host=input.Host?.Trim() ?? "";var database=input.Database?.Trim() ?? "";var user=input.UserName?.Trim() ?? "";
        if(host.Length is 0 or >255 || database.Length is 0 or >1000 || user.Length is 0 or >128 || input.Port is <1 or >65535)
            throw new FormatException("Enter a Nova server, port, database path, and username.");
        if(host.Any(char.IsWhiteSpace) || host.Contains('/') || host.Contains('\\'))throw new FormatException("Enter a server IP address or hostname without a URL or path.");
        var same=existing is not null && existing.Host.Equals(host,StringComparison.OrdinalIgnoreCase) && existing.Port==input.Port && existing.Database.Equals(database,StringComparison.OrdinalIgnoreCase);
        var credentialSame=same && existing!.UserName.Equals(user,StringComparison.OrdinalIgnoreCase);
        var password=string.IsNullOrEmpty(input.Password)?(credentialSame?existing!.ProtectedPassword:null):Protector.Protect(input.Password);
        if(password is null)throw new FormatException("Enter the Nova password for this connection.");
        // Keep the legacy source identity when editing the current connection; new databases get distinct snapshots.
        var baseline=string.IsNullOrWhiteSpace(Default.ConnectionString)?null:new FbConnectionStringBuilder(Default.ConnectionString);
        var matchesDefault=baseline is not null && baseline.DataSource.Equals(host,StringComparison.OrdinalIgnoreCase) && baseline.Port==input.Port && baseline.Database.Equals(database,StringComparison.OrdinalIgnoreCase);
        var key=same?existing!.SourceKey:matchesDefault?Default.SourceKey:"nova-"+FirebirdRoutingSource.StableId($"{host.ToLowerInvariant()}:{input.Port}:{database.ToLowerInvariant()}").ToString("N");
        return new(host,input.Port,database,user,password,key) { TimeZoneId = same ? existing!.TimeZoneId : null };
    }
    public FirebirdRoutingOptions Resolve(StoredNovaConnection? saved,Guid tenantId)
    {
        if(saved is null)return new(){Enabled=false};
        var cs=new FbConnectionStringBuilder{DataSource=saved.Host,Port=saved.Port,Database=saved.Database,UserID=saved.UserName,Password=Protector.Unprotect(saved.ProtectedPassword),Charset="UTF8",ConnectionTimeout=10};
        return new(){Enabled=true,TenantId=tenantId,ConnectionString=cs.ConnectionString,SourceKey=saved.SourceKey,ReadyStatus=Default.ReadyStatus,TimeZoneId=string.IsNullOrWhiteSpace(saved.TimeZoneId)?Default.TimeZoneId:TimeZoneInfo.FindSystemTimeZoneById(saved.TimeZoneId).Id,ServiceSeconds=Default.ServiceSeconds,LoadTypes=Default.TenantId==tenantId && Default.SourceKey==saved.SourceKey ? Default.LoadTypes : new(),Lykes=Default.LykesForSource(tenantId,saved.SourceKey)};
    }
}

public sealed class UserAccessMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context,NpgsqlConnectionFactory factory,ITenantContext tenant,NovaUserConnections connections,IConfiguration configuration)
    {
        if(context.Request.Path.StartsWithSegments("/api/v1") && context.User.Identity?.IsAuthenticated==true)
        {
            await using var db=await factory.OpenConnectionAsync(context.RequestAborted);
            var access=await DirectoryIdentity.Load(db,tenant.TenantId,tenant.UserId,context.RequestAborted);
            if(access is null){context.Response.StatusCode=401;return;}
            access.ApplyRoles(context.User);
            var shared=context.Request.Path.StartsWithSegments("/api/v1/directory") ||
                context.Request.Path.StartsWithSegments("/api/v1/me") || context.Request.Path.StartsWithSegments("/api/v1/admin/users");
            if(!shared && !access.Applications.Contains("aurora")){context.Response.StatusCode=403;return;}
            var membership=await db.QuerySingleOrDefaultAsync<Member>(new CommandDefinition("SELECT public.aurora_tenant_nova_connection() AS Json FROM user_tenant m JOIN tenant t ON t.id=m.tenant_id WHERE m.tenant_id=@TenantId AND m.user_id=@UserId AND (t.is_active OR NOT EXISTS (SELECT 1 FROM \"AspNetUsers\" u WHERE u.\"Id\"=@UserId AND u.\"Aurora_User\"))",new{tenant.TenantId,tenant.UserId},cancellationToken:context.RequestAborted));
            if(membership is null){context.Response.StatusCode=401;return;}
            if(Aurora.Api.Features.Routing.DocumentDestinationGuard.LegacyDocumentPath(context.Request.Path.Value??""))
            {
                var freightJson=await db.QuerySingleOrDefaultAsync<string>(new CommandDefinition("SELECT public.aurora_tenant_data_entry_configuration()",cancellationToken:context.RequestAborted));
                if(freightJson is not null && JsonSerializer.Deserialize<Aurora.Api.Features.Routing.DataEntryConfiguration>(freightJson) is {} destination && (!destination.Enabled || destination.UsesFreightOps))
                {
                    context.Response.StatusCode=409;
                    await context.Response.WriteAsJsonAsync(new ApiErrorDto("This company creates Data Entry orders in FreightOps. Reload Data Entry before continuing."));
                    return;
                }
            }
            if(!Aurora.Api.Features.Routing.DocumentDestinationGuard.IndependentOfNova(context.Request.Path.Value??"") && !configuration.GetValue<bool>("Synchronization:LocalWorkspace") && (context.Request.Path.StartsWithSegments("/api/v1/aurora") || context.Request.Path.StartsWithSegments("/api/v1/routing") || context.Request.Path.StartsWithSegments("/api/v1/tms") || context.Request.Path.StartsWithSegments("/api/v1/order-imports")))
            {
                try{context.Items[NovaUserConnections.ItemsKey]=connections.Resolve(connections.Read(membership.Json),tenant.TenantId);}
                catch(System.Security.Cryptography.CryptographicException){context.Response.StatusCode=503;await context.Response.WriteAsJsonAsync(new ApiErrorDto("The saved Nova password could not be opened. Ask an administrator to re-enter it."));return;}
            }
        }
        await next(context);
    }
    private sealed record Member(string? Json);
}
