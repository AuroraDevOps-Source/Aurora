using System.Security.Claims;
using Aurora.Contracts;
using Aurora.Infrastructure.Data;
using Aurora.Infrastructure.Tenancy;
using Dapper;

namespace Aurora.Api.Features.Auth;

public sealed record DirectoryIdentity(string Level,bool IsAuroraAdmin,string[] Roles,string[] Audiences,string[] Applications)
{
    public const string Audience="aurora-directory-api";
    public static async Task<DirectoryIdentity?> Load(System.Data.Common.DbConnection connection,Guid tenantId,Guid userId,CancellationToken ct)
    {
        var member=await connection.QuerySingleOrDefaultAsync<Member>(new CommandDefinition("""
            SELECT m.access_level AS Level,u."IsAuroraAdmin" FROM user_tenant m
            JOIN "AspNetUsers" u ON u."Id"=m.user_id JOIN tenant t ON t.id=m.tenant_id
            WHERE m.tenant_id=@tenantId AND m.user_id=@userId AND m.is_active AND u."IsActive"
              AND NOT u."InvitationPending" AND t.is_active AND (NOT u."LockoutEnabled" OR u."LockoutEnd" IS NULL OR u."LockoutEnd"<=now())
            """,new{tenantId,userId},cancellationToken:ct));
        if(member is null)return null;
        var apps=(await connection.QueryAsync<App>(new CommandDefinition("""
            SELECT p.code,p.api_audience AS Audience FROM user_product up
            JOIN tenant_product tp ON tp.tenant_id=up.tenant_id AND tp.product_code=up.product_code AND tp.is_active
            JOIN product p ON p.code=up.product_code
            WHERE up.tenant_id=@tenantId AND up.user_id=@userId AND up.is_allowed AND up.is_enabled
            """,new{tenantId,userId},cancellationToken:ct))).ToArray();
        var roles=(await connection.QueryAsync<string>(new CommandDefinition("""
            SELECT r."Name" FROM "AspNetUserRoles" ur JOIN "AspNetRoles" r ON r."Id"=ur."RoleId"
            JOIN product p ON r."Name" LIKE p.role_prefix||':%'
            WHERE ur."TenantId"=@tenantId AND ur."UserId"=@userId AND p.code=ANY(@codes)
              AND p.code NOT IN ('aurora','freightops','hub')
            """,new{tenantId,userId,codes=apps.Select(a=>a.Code).ToArray()},cancellationToken:ct))).ToList();
        roles.AddRange(apps.Where(a=>a.Code is "aurora" or "freightops" or "hub")
            .Select(a=>DirectoryLevels.ProductRole(a.Code,member.IsAuroraAdmin?DirectoryLevels.TenantAdmin:member.Level)));
        roles.Add(member.Level);
        if(member.IsAuroraAdmin)roles.Add(DirectoryLevels.AuroraAdmin);
        return new(member.Level,member.IsAuroraAdmin,roles.Distinct().ToArray(),
            apps.Select(a=>a.Audience).Append(Audience).Distinct().ToArray(),apps.Select(a=>a.Code).ToArray());
    }
    public void ApplyRoles(ClaimsPrincipal principal)
    {
        foreach(var identity in principal.Identities)
            foreach(var claim in identity.Claims.Where(c=>c.Type==identity.RoleClaimType || c.Type=="role").ToArray())identity.RemoveClaim(claim);
        if(principal.Identity is ClaimsIdentity current)
            foreach(var role in Roles)current.AddClaim(new Claim(current.RoleClaimType,role));
    }
    private sealed record Member(string Level,bool IsAuroraAdmin);
    private sealed record App(string Code,string Audience);
}

public sealed class PersonalApplications(NpgsqlConnectionFactory factory,ITenantContext tenant)
{
    public async Task<UserAppAccess[]> List(CancellationToken ct)
    {
        await using var connection=await factory.OpenConnectionAsync(ct);
        if(await DirectoryIdentity.Load(connection,tenant.TenantId,tenant.UserId,ct) is null)throw new UnauthorizedAccessException();
        return (await connection.QueryAsync<UserAppAccess>("""
            SELECT p.code,COALESCE(up.is_allowed AND tp.is_active,false) AS IsAllowed,COALESCE(up.is_enabled,false) AS IsEnabled
            FROM product p LEFT JOIN tenant_product tp ON tp.product_code=p.code AND tp.tenant_id=@TenantId
            LEFT JOIN user_product up ON up.product_code=p.code AND up.tenant_id=@TenantId AND up.user_id=@UserId
            WHERE p.code IN ('aurora','freightops','hub') ORDER BY p.sort_order
            """,new{tenant.TenantId,tenant.UserId})).ToArray();
    }
    public async Task Save(string code,bool enabled,CancellationToken ct)
    {
        DirectoryLevels.ProductRole(code,DirectoryLevels.TenantUser);
        await using var connection=await factory.OpenConnectionAsync(ct);await using var tx=await connection.BeginTransactionAsync(ct);
        if(await DirectoryIdentity.Load(connection,tenant.TenantId,tenant.UserId,ct) is null)throw new UnauthorizedAccessException();
        var changed=await connection.ExecuteAsync("""
            UPDATE user_product up SET is_enabled=@enabled FROM tenant_product tp
            WHERE up.tenant_id=@TenantId AND up.user_id=@UserId AND up.product_code=@code AND up.is_allowed
              AND tp.tenant_id=up.tenant_id AND tp.product_code=up.product_code AND tp.is_active
            """,new{tenant.TenantId,tenant.UserId,code,enabled},tx);
        if(changed!=1)throw new UnauthorizedAccessException();
        await connection.ExecuteAsync("UPDATE user_tenant SET revision=gen_random_uuid() WHERE tenant_id=@TenantId AND user_id=@UserId",new{tenant.TenantId,tenant.UserId},tx);
        await connection.ExecuteAsync("INSERT INTO directory_audit(tenant_id,actor_id,subject_id,action) VALUES(@TenantId,@UserId,@UserId,@action)",new{tenant.TenantId,tenant.UserId,action=enabled?"ApplicationEnabled":"ApplicationDisabled"},tx);
        await tx.CommitAsync(ct);
    }
}

public static class PersonalApplicationEndpoints
{
    public static void MapPersonalApplicationEndpoints(this IEndpointRouteBuilder app)
    {
        var group=app.MapGroup("/api/v1/me/apps").RequireAuthorization();
        group.MapGet("",(PersonalApplications service,CancellationToken ct)=>AdminUserEndpoints.Guard(async()=>Results.Ok(await service.List(ct))));
        group.MapPut("/{code}",(string code,MyAppSetting input,PersonalApplications service,CancellationToken ct)=>AdminUserEndpoints.Guard(async()=>{await service.Save(code,input.IsEnabled,ct);return Results.NoContent();}));
    }
}
