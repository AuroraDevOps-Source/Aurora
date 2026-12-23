using System.Data.Common;
using Aurora.Contracts;
using Aurora.Infrastructure.Data;
using Aurora.Infrastructure.Entities;
using Aurora.Infrastructure.Tenancy;
using Dapper;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using OpenIddict.Abstractions;

namespace Aurora.Api.Features.Auth;

public sealed class DirectoryConflictException(string message) : Exception(message);

/// <summary>Company data is scoped to the signed-in tenant. Platform admins also see other platform logins.</summary>
public sealed class AdminUsers(AuroraDbContext db, UserManager<ApplicationUser> users,
    NpgsqlConnectionFactory factory, ITenantContext tenant, IOpenIddictTokenManager tokens)
{
    // Older clients use company-qualified paths. Never switch the request to another tenant.
    internal async Task RequireCurrentCompany(Guid companyId,CancellationToken ct)
    {
        if(companyId!=tenant.TenantId)throw new UnauthorizedAccessException();
        await using var connection=await factory.OpenConnectionAsync(ct);
        await RequirePlatform(connection);
    }

    public async Task<CompanyDirectory[]> CurrentDirectory(CancellationToken ct)
    {
        await RequireCurrentCompany(tenant.TenantId,ct);
        var session=await Session(ct);
        return [new CompanyDirectory(session.TenantId,session.CompanyName,true,await Applications(ct),await List(ct))];
    }

    const string UserSql = """
        SELECT u."Id",u."UserName",u."Email",COALESCE(m.access_level,'TenantUser') AS Level,
          u."ConcurrencyStamp" || ':' || COALESCE(m.revision::text,'platform') AS Revision,
          u."ManagementTenantId" AS Owner,u."IsAuroraAdmin",u."InvitationPending",
          COALESCE(m.is_active,false) AS IsActive,u."IsActive" AS AccountActive,m.user_id IS NOT NULL AS IsMember
        FROM "AspNetUsers" u LEFT JOIN user_tenant m ON m.user_id=u."Id" AND m.tenant_id=@TenantId
        WHERE (m.user_id IS NOT NULL OR (u."IsAuroraAdmin" AND public.aurora_is_platform_admin()))
        """;
    internal static void Check(IdentityResult result)
    { if (!result.Succeeded) throw new FormatException(string.Join(" ", result.Errors.Select(e => e.Description))); }

    internal static async Task RequireManager(DbConnection connection, DbTransaction? tx = null)
    {
        if (!await connection.ExecuteScalarAsync<bool>("SELECT public.aurora_can_manage_users()", transaction: tx))
            throw new UnauthorizedAccessException();
    }
    internal static async Task RequirePlatform(DbConnection connection, DbTransaction? tx = null)
    {
        if (!await connection.ExecuteScalarAsync<bool>("SELECT public.aurora_is_platform_admin()", transaction: tx))
            throw new UnauthorizedAccessException();
    }
    async Task Lock(DbConnection connection, DbTransaction tx)
    {
        // Administrative writes are infrequent. One lock also protects last-admin checks across company memberships.
        await connection.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended('directory-mutations',0))",transaction:tx);
        await connection.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended(@key,0))",
            new { key = $"admin-users:{tenant.TenantId}" }, tx);
        await RequireManager(connection, tx);
    }
    async Task<Row> Read(DbConnection connection, Guid id, DbTransaction? tx = null, bool locked = false) =>
        await connection.QuerySingleOrDefaultAsync<Row>(UserSql + " AND u.\"Id\"=@id" + (locked ? " FOR UPDATE OF u" : ""),
            new { tenant.TenantId, id }, tx) ?? throw new KeyNotFoundException("User not found in this company.");
    static void Revision(Row row, string revision)
    { if (row.Revision != revision) throw new DirectoryConflictException("This user changed. Reload before saving."); }
    async Task Audit(DbConnection connection, DbTransaction tx, Guid id, string action) =>
        await connection.ExecuteAsync("INSERT INTO directory_audit(tenant_id,actor_id,subject_id,action) VALUES(@TenantId,@ActorId,@id,@action)",
            new { tenant.TenantId, ActorId = tenant.UserId, id, action }, tx);

    public async Task<DirectorySession> Session(CancellationToken ct)
    {
        await using var connection = await factory.OpenConnectionAsync(ct);
        return await connection.QuerySingleAsync<DirectorySession>("""
            SELECT u."Id" AS UserId,m.tenant_id AS TenantId,
              CASE WHEN u."IsAuroraAdmin" THEN 'AuroraAdmin' ELSE m.access_level END AS Level,
              public.aurora_can_manage_users() AS CanManageUsers,u."IsAuroraAdmin" AS CanManageTenants,t.name AS CompanyName
            FROM user_tenant m JOIN "AspNetUsers" u ON u."Id"=m.user_id JOIN tenant t ON t.id=m.tenant_id
            WHERE m.tenant_id=@TenantId AND m.user_id=@UserId AND m.is_active AND u."IsActive" AND t.is_active
            """, new { tenant.TenantId, tenant.UserId });
    }
    public async Task<DirectoryApp[]> Applications(CancellationToken ct)
    {
        await using var connection = await factory.OpenConnectionAsync(ct);
        await RequireManager(connection);
        return (await connection.QueryAsync<DirectoryApp>("""
            SELECT p.code,p.name,COALESCE(tp.is_active,false) AS IsEnabled FROM product p
            LEFT JOIN tenant_product tp ON tp.product_code=p.code AND tp.tenant_id=@TenantId
            WHERE p.code IN ('aurora','freightops','hub') ORDER BY p.sort_order
            """, new { tenant.TenantId })).ToArray();
    }
    public async Task<AdminUserDto[]> List(CancellationToken ct)
    {
        await using var connection = await factory.OpenConnectionAsync(ct);
        await RequireManager(connection);
        var platform = await connection.ExecuteScalarAsync<bool>("SELECT public.aurora_is_platform_admin()");
        var rows = await connection.QueryAsync<Row>(UserSql + " ORDER BY u.\"UserName\"", new { tenant.TenantId });
        var apps = (await connection.QueryAsync<AppRow>("SELECT user_id AS UserId,product_code AS Code,is_allowed AS IsAllowed,is_enabled AS IsEnabled FROM user_product WHERE tenant_id=@TenantId", new { tenant.TenantId })).ToLookup(a => a.UserId);
        return rows.Select(r => new AdminUserDto(r.Id,r.UserName,r.Email,r.Level,r.Revision,
            platform || !r.IsAuroraAdmin, null,r.IsActive,
            apps[r.Id].Where(a=>a.Code is "aurora" or "freightops" or "hub").Select(a => new UserAppAccess(a.Code,a.IsAllowed,a.IsEnabled)).ToArray(),
            platform || (!r.IsAuroraAdmin && r.Owner == tenant.TenantId),r.IsAuroraAdmin,r.InvitationPending,r.AccountActive,r.IsMember)).ToArray();
    }
    public async Task<Guid> Save(Guid? id, AdminUserEdit input, CancellationToken ct)
    {
        var level = DirectoryLevels.TenantLevel(input.Level);
        if (string.IsNullOrWhiteSpace(input.UserName) || input.UserName.Length > 256 ||
            string.IsNullOrWhiteSpace(input.Email) || input.Email.Length > 256 || !System.Net.Mail.MailAddress.TryCreate(input.Email.Trim(),out var address) || address.Address != input.Email.Trim())
            throw new FormatException("Enter a username and a valid email address.");
        var setPassword = !string.IsNullOrEmpty(input.LoginPassword);
        if(id is null && input.AccountActive.HasValue)throw new FormatException("Change account status after creating a user.");
        var platformEdit=input.IsAuroraAdmin.HasValue || input.AccountActive.HasValue;
        var hasMembership=true;
        if (input.AuroraUser.HasValue) throw new FormatException("Use platform access to manage AuroraAdmin privileges.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var connection = db.Database.GetDbConnection(); var tx = transaction.GetDbTransaction();
        if(platformEdit)
            await connection.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended('directory-platform-admins',0))",transaction:tx);
        await Lock(connection,tx);
        var platform = await connection.ExecuteScalarAsync<bool>("SELECT public.aurora_is_platform_admin()", transaction:tx);
        if((platformEdit || setPassword) && !platform)throw new UnauthorizedAccessException();
        if(setPassword && (string.IsNullOrWhiteSpace(input.LoginPassword) || input.LoginPassword.Length is < 10 or > 256))
            throw new FormatException("Enter a password of 10 to 256 characters.");
        ApplicationUser user;
        if (id is {} existingId)
        {
            var row = await Read(connection,existingId,tx,true); Revision(row,input.Revision);
            if (row.IsAuroraAdmin && !platform) throw new UnauthorizedAccessException();
            hasMembership=row.IsMember;
            if(!hasMembership && (input.Applications is { Length: >0 } || input.IsActive || level!=row.Level))
                throw new FormatException("This login has no membership in the selected company.");
            if (existingId == tenant.UserId && (level != row.Level || !input.IsActive))
                throw new FormatException("Another administrator must change your level or disable your membership.");
            if (row.IsActive && row.Level == DirectoryLevels.TenantAdmin && (!input.IsActive || level != row.Level))
                await KeepAdministrator(connection,tx,existingId);
            user = await users.FindByIdAsync(existingId.ToString()) ?? throw new KeyNotFoundException("User not found.");
            if (input.UserName.Trim()!=row.UserName || input.Email.Trim()!=row.Email)
            {
                if (!platform && row.Owner != tenant.TenantId) throw new FormatException("This login's profile is managed by another company. You can still change its access to your company.");
                user.UserName=input.UserName.Trim();
                if(user.Email!=input.Email.Trim()){user.Email=input.Email.Trim();user.EmailConfirmed=false;}
                Check(await users.UpdateAsync(user));
            }
            if(hasMembership)await connection.ExecuteAsync("UPDATE user_tenant SET access_level=@level,is_active=@active,revision=gen_random_uuid() WHERE tenant_id=@TenantId AND user_id=@Id",
                new { tenant.TenantId,user.Id,level,active=input.IsActive },tx);
        }
        else
        {
            // Serialize invitations by normalized email across companies without exposing another company's directory.
            var normalized=users.NormalizeEmail(input.Email.Trim());
            await connection.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended(@key,0))",new { key="directory-email:"+normalized },tx);
            var matches=await db.Users.Where(u=>u.NormalizedEmail==normalized).ToArrayAsync(ct);
            if(matches.Length>1)throw new FormatException("This email matches more than one login. Ask an Aurora administrator to resolve the duplicate accounts.");
            var isNew=matches.Length==0;
            if(setPassword && !isNew)throw new DirectoryConflictException("This email already has an Aurora login. Invite the existing user without setting a password.");
            user=isNew?new ApplicationUser { Id=Guid.NewGuid(),UserName=input.UserName.Trim(),Email=input.Email.Trim(),InvitationPending=!setPassword }:matches[0];
            if(user.IsAuroraAdmin && !platform)throw new UnauthorizedAccessException();
            if(!user.IsActive)throw new FormatException("This account is disabled. Ask an Aurora administrator to restore it.");
            if(await connection.ExecuteScalarAsync<bool>("SELECT EXISTS(SELECT FROM user_tenant WHERE tenant_id=@TenantId AND user_id=@Id)",new{tenant.TenantId,user.Id},tx))
                throw new DirectoryConflictException("This user already belongs to this company. Edit their existing membership.");
            if(isNew)
            {
                Check(setPassword ? await users.CreateAsync(user,input.LoginPassword!) : await users.CreateAsync(user));
                await connection.ExecuteAsync("UPDATE \"AspNetUsers\" SET \"ManagementTenantId\"=@TenantId WHERE \"Id\"=@Id",new{tenant.TenantId,user.Id},tx);
            }
            await connection.ExecuteAsync("INSERT INTO user_tenant(tenant_id,user_id,is_default,is_active,access_level) VALUES(@TenantId,@Id,@isNew,@active,@level)",
                new{tenant.TenantId,user.Id,isNew,active=input.IsActive,level},tx);
        }
        if(hasMembership)await SaveApplications(connection,tx,user.Id,level,input.Applications,id is null);
        if((input.IsAuroraAdmin??user.IsAuroraAdmin)!=user.IsAuroraAdmin || (input.AccountActive??user.IsActive)!=user.IsActive)
            await UpdatePlatformAccess(connection,tx,user,input.IsAuroraAdmin??user.IsAuroraAdmin,input.AccountActive??user.IsActive);
        if(id.HasValue && setPassword)
            await SetPassword(connection,tx,user,input.LoginPassword!,ct);
        var action=id is null?(setPassword?"UserCreatedWithPassword":"UserInvited"):(hasMembership?"MembershipUpdated":"ProfileUpdated");
        await Audit(connection,tx,user.Id,action);
        await transaction.CommitAsync(ct);
        return user.Id;
    }
    async Task SaveApplications(DbConnection connection,DbTransaction tx,Guid id,string level,UserAppAccess[]? applications,bool creating)
    {
        if(creating && applications is null)
        {
            var available=await connection.ExecuteScalarAsync<bool>("SELECT EXISTS(SELECT FROM tenant_product WHERE tenant_id=@TenantId AND product_code='aurora' AND is_active)",new{tenant.TenantId},tx);
            applications=available?[new("aurora",true)]:[];
        }
        if(applications is not null)
        {
            if(applications.Any(a=>a is null))throw new FormatException("Specify a valid application.");
            if(applications.Select(a=>a.Code).Distinct(StringComparer.Ordinal).Count()!=applications.Length)
                throw new FormatException("Specify each application only once.");
            foreach(var app in applications)
            {
                DirectoryLevels.ProductRole(app.Code,level);
                if(app.IsAllowed && !await connection.ExecuteScalarAsync<bool>("""
                    SELECT EXISTS(SELECT FROM tenant_product WHERE tenant_id=@TenantId AND product_code=@Code AND is_active)
                    OR EXISTS(SELECT FROM user_product WHERE tenant_id=@TenantId AND user_id=@id AND product_code=@Code AND is_allowed)
                    """,new{tenant.TenantId,id,app.Code},tx))
                    throw new FormatException("An application must be enabled for this company before granting user access.");
            }
            await connection.ExecuteAsync("UPDATE user_product SET is_allowed=false WHERE tenant_id=@TenantId AND user_id=@id AND product_code IN ('aurora','freightops','hub')",new{tenant.TenantId,id},tx);
            foreach(var app in applications)
                await connection.ExecuteAsync("""
                    INSERT INTO user_product(tenant_id,user_id,product_code,is_allowed,is_enabled) VALUES(@TenantId,@id,@Code,@IsAllowed,@IsEnabled)
                    ON CONFLICT(tenant_id,user_id,product_code) DO UPDATE SET is_allowed=excluded.is_allowed,is_enabled=excluded.is_enabled
                    """,new{tenant.TenantId,id,app.Code,app.IsAllowed,app.IsEnabled},tx);
        }
        var codes=await connection.QueryAsync<string>("SELECT product_code FROM user_product WHERE tenant_id=@TenantId AND user_id=@id AND is_allowed AND product_code IN ('aurora','freightops','hub')",new{tenant.TenantId,id},tx);
        await connection.ExecuteAsync("""
            DELETE FROM "AspNetUserRoles" ur USING "AspNetRoles" r WHERE ur."RoleId"=r."Id" AND ur."TenantId"=@TenantId AND ur."UserId"=@id
              AND (r."Name" LIKE 'aurora:%' OR r."Name" LIKE 'fo:%' OR r."Name" LIKE 'hub:%')
            """,new{tenant.TenantId,id},tx);
        foreach(var code in codes)
            await connection.ExecuteAsync("INSERT INTO \"AspNetUserRoles\"(\"TenantId\",\"UserId\",\"RoleId\") SELECT @TenantId,@id,\"Id\" FROM \"AspNetRoles\" WHERE \"Name\"=@role",
                new{tenant.TenantId,id,role=DirectoryLevels.ProductRole(code,level)},tx);
    }
    async Task KeepAdministrator(DbConnection connection,DbTransaction tx,Guid target)
    {
        var count=await connection.ExecuteScalarAsync<int>("""
            SELECT count(*) FROM user_tenant m JOIN "AspNetUsers" u ON u."Id"=m.user_id
            WHERE m.tenant_id=@TenantId AND m.user_id<>@target AND m.is_active AND m.access_level='TenantAdmin' AND u."IsActive" AND NOT u."InvitationPending"
            """,new{tenant.TenantId,target},tx);
        if(count<1)throw new FormatException("Keep at least one active TenantAdmin in this company.");
    }
    public async Task Delete(Guid id,string revision,CancellationToken ct)
    {
        await using var transaction=await db.Database.BeginTransactionAsync(ct);
        var connection=db.Database.GetDbConnection();var tx=transaction.GetDbTransaction();await Lock(connection,tx);
        var row=await Read(connection,id,tx,true);Revision(row,revision);
        if(!row.IsMember)throw new KeyNotFoundException("No membership in this company.");
        if(id==tenant.UserId)throw new FormatException("You cannot remove your own company access.");
        if(row.IsAuroraAdmin)await RequirePlatform(connection,tx);
        if(row.IsActive && row.Level==DirectoryLevels.TenantAdmin)await KeepAdministrator(connection,tx,id);
        // Retain the identity, historical references and every other company membership.
        await connection.ExecuteAsync("UPDATE user_tenant SET is_active=false,revision=gen_random_uuid() WHERE tenant_id=@TenantId AND user_id=@id",new{tenant.TenantId,id},tx);
        await Audit(connection,tx,id,"MembershipDisabled");await transaction.CommitAsync(ct);
    }
    public async Task<InvitationEmailResult> SendInvitation(Guid id,IInvitationEmail email,CancellationToken ct)
    {
        await using var connection=await factory.OpenConnectionAsync(ct);await RequireManager(connection);
        var row=await Read(connection,id);
        if(row.IsAuroraAdmin)await RequirePlatform(connection);
        if(!row.IsActive)throw new FormatException("Enable this membership before sending an invitation.");
        var user=await users.FindByIdAsync(id.ToString())??throw new KeyNotFoundException("User not found.");
        if(!user.IsActive)throw new FormatException("This account is disabled.");
        if(!user.InvitationPending)return await email.Send(id,user.UserName!,user.Email!,ct);
        return await email.Send(id,user.UserName!,user.Email!,ct,FirstLogin.TemporaryPassword,await FirstLogin.Token(users,user));
    }
    public async Task ResetPassword(Guid id,AdminPasswordReset input,CancellationToken ct)
    {
        await using var transaction=await db.Database.BeginTransactionAsync(ct);
        var connection=db.Database.GetDbConnection();var tx=transaction.GetDbTransaction();
        await Lock(connection,tx);
        await RequirePlatform(connection,tx);
        Revision(await Read(connection,id,tx,true),input.Revision);
        var user=await users.FindByIdAsync(id.ToString())??throw new KeyNotFoundException("User not found.");
        await SetPassword(connection,tx,user,input.NewPassword,ct);
        await transaction.CommitAsync(ct);
    }
    async Task SetPassword(DbConnection connection,DbTransaction tx,ApplicationUser user,string password,CancellationToken ct)
    {
        await RequirePlatform(connection,tx);
        if(user.Id==tenant.UserId)throw new FormatException("Use Change password for your own account.");
        if(string.IsNullOrWhiteSpace(password) || password.Length is < 10 or > 256)
            throw new FormatException("Enter a new password of 10 to 256 characters.");
        var actor=await users.FindByIdAsync(tenant.UserId.ToString());
        if(actor is not { IsActive:true, IsAuroraAdmin:true, InvitationPending:false } || await users.IsLockedOutAsync(actor))
            throw new UnauthorizedAccessException();
        if(!user.IsActive)throw new FormatException("Enable the account before resetting its password.");
        user.InvitationPending=false;
        var token=await users.GeneratePasswordResetTokenAsync(user);
        Check(await users.ResetPasswordAsync(user,token,password));
        if(user.LockoutEnabled && user.AccessFailedCount>0)Check(await users.ResetAccessFailedCountAsync(user));
        if(user.LockoutEnabled && user.LockoutEnd.HasValue)Check(await users.SetLockoutEndDateAsync(user,null));
        await tokens.RevokeBySubjectAsync(user.Id.ToString(),ct);
        await Audit(connection,tx,user.Id,"PasswordReset");
    }
    public async Task SetPlatformAccess(Guid id,PlatformAccessEdit input,CancellationToken ct)
    {
        await using var transaction=await db.Database.BeginTransactionAsync(ct);
        var connection=db.Database.GetDbConnection();var tx=transaction.GetDbTransaction();
        await connection.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended('directory-platform-admins',0))",transaction:tx);
        await Lock(connection,tx);await RequirePlatform(connection,tx);
        var row=await Read(connection,id,tx,true);Revision(row,input.Revision);
        var user=await users.FindByIdAsync(id.ToString())??throw new KeyNotFoundException("User not found.");
        await UpdatePlatformAccess(connection,tx,user,input.IsAuroraAdmin,input.IsActive);
        await transaction.CommitAsync(ct);
    }
    async Task UpdatePlatformAccess(DbConnection connection,DbTransaction tx,ApplicationUser user,bool isAuroraAdmin,bool isActive)
    {
        await RequirePlatform(connection,tx);
        var id=user.Id;
        if(id==tenant.UserId && (!isAuroraAdmin || !isActive))throw new FormatException("Another AuroraAdmin must change your platform access.");
        if(user.IsAuroraAdmin && user.IsActive && (!isAuroraAdmin || !isActive) &&
            await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM \"AspNetUsers\" WHERE \"IsAuroraAdmin\" AND \"IsActive\"",transaction:tx)<=1)
            throw new FormatException("Keep at least one active AuroraAdmin.");
        // Company admins must disable memberships rather than globally disable a shared identity.
        if((!isActive || (user.IsAuroraAdmin && !isAuroraAdmin)) &&
            !await connection.ExecuteScalarAsync<bool>("SELECT public.aurora_can_disable_identity(@id,@onlyStaff)",new{id,onlyStaff=isActive},tx))
            throw new FormatException("This user is the last active TenantAdmin in a company. Assign another administrator first.");
        user.IsAuroraAdmin=isAuroraAdmin;user.IsActive=isActive;Check(await users.UpdateAsync(user));
        await Audit(connection,tx,id,"PlatformAccessUpdated");
    }
    private sealed record Row(Guid Id,string UserName,string Email,string Level,string Revision,Guid? Owner,bool IsAuroraAdmin,bool InvitationPending,bool IsActive,bool AccountActive,bool IsMember);
    private sealed record AppRow(Guid UserId,string Code,bool IsAllowed,bool IsEnabled);
}
