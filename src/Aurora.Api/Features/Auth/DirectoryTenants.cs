using Aurora.Contracts;
using Aurora.Infrastructure.Data;
using Aurora.Infrastructure.Tenancy;
using Dapper;

namespace Aurora.Api.Features.Auth;

public sealed class DirectoryTenants(NpgsqlConnectionFactory factory,ITenantContext tenant)
{
    public async Task<DirectoryTenant[]> List(CancellationToken ct)
    {
        await using var connection=await factory.OpenConnectionAsync(ct);await AdminUsers.RequirePlatform(connection);
        var rows=await connection.QueryAsync<TenantRow>("SELECT id,name,slug,is_active AS IsActive,directory_revision AS Revision FROM tenant ORDER BY name,id");
        var apps=(await connection.QueryAsync<AppRow>("SELECT tenant_id AS TenantId,product_code AS Code,is_active AS IsEnabled,instance_url AS InstanceUrl FROM tenant_product WHERE product_code IN ('aurora','freightops','hub')")).ToLookup(a=>a.TenantId);
        return rows.Select(r=>new DirectoryTenant(r.Id,r.Name,r.Slug,r.IsActive,r.Revision,
            apps[r.Id].Select(a=>new TenantAppEdit(a.Code,a.IsEnabled,a.InstanceUrl)).ToArray())).ToArray();
    }
    public async Task<Guid> Save(Guid? id,DirectoryTenantEdit input,CancellationToken ct)
    {
        if(string.IsNullOrWhiteSpace(input.Name) || input.Name.Length>200 || string.IsNullOrWhiteSpace(input.Slug) ||
            !System.Text.RegularExpressions.Regex.IsMatch(input.Slug,"^[a-z0-9][a-z0-9-]{0,79}$"))
            throw new FormatException("Enter a company name and a lowercase slug using letters, numbers, or hyphens.");
        if(input.Applications is null || input.Applications.Any(a=>a is null) || input.Applications.Select(a=>a.Code).Distinct().Count()!=input.Applications.Length)
            throw new FormatException("Specify each application only once.");
        foreach(var app in input.Applications)
        {
            DirectoryLevels.ProductRole(app.Code,DirectoryLevels.TenantUser);
            if(!string.IsNullOrEmpty(app.InstanceUrl) && (!Uri.TryCreate(app.InstanceUrl,UriKind.Absolute,out var uri) ||
                (uri.Scheme!="https" && !(uri.Scheme=="http" && uri.IsLoopback)) || !string.IsNullOrEmpty(uri.UserInfo) ||
                !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment)))
                throw new FormatException("Use an HTTPS application address without credentials, query parameters, or fragments.");
        }
        await using var connection=await factory.OpenConnectionAsync(ct);await using var tx=await connection.BeginTransactionAsync(ct);
        await connection.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended('directory-mutations',0))",transaction:tx);
        await AdminUsers.RequirePlatform(connection,tx);
        var target=id??Guid.NewGuid();
        if(id is null)
            await connection.ExecuteAsync("INSERT INTO tenant(id,name,slug,is_active) VALUES(@target,@name,@Slug,@IsActive)",new{target,name=input.Name.Trim(),input.Slug,input.IsActive},tx);
        else
        {
            var row=await connection.QuerySingleOrDefaultAsync<TenantRow>("SELECT id,name,slug,is_active AS IsActive,directory_revision AS Revision FROM tenant WHERE id=@target FOR UPDATE",new{target},tx)
                ??throw new KeyNotFoundException("Company not found.");
            if(row.Revision!=input.Revision)throw new DirectoryConflictException("This company changed. Reload before saving.");
            if(target==tenant.TenantId && !input.IsActive)throw new FormatException("Select a different company before disabling this company.");
            await connection.ExecuteAsync("UPDATE tenant SET name=@name,slug=@Slug,is_active=@IsActive,directory_revision=directory_revision+1 WHERE id=@target",new{target,name=input.Name.Trim(),input.Slug,input.IsActive},tx);
        }
        await connection.ExecuteAsync("UPDATE tenant_product SET is_active=false WHERE tenant_id=@target AND product_code IN ('aurora','freightops','hub')",new{target},tx);
        foreach(var app in input.Applications)
            await connection.ExecuteAsync("""
                INSERT INTO tenant_product(tenant_id,product_code,is_active,instance_url) VALUES(@target,@Code,@IsEnabled,@InstanceUrl)
                ON CONFLICT(tenant_id,product_code) DO UPDATE SET is_active=excluded.is_active,instance_url=excluded.instance_url
                """,new{target,app.Code,app.IsEnabled,app.InstanceUrl},tx);
        await connection.ExecuteAsync("INSERT INTO directory_audit(tenant_id,actor_id,subject_id,action) VALUES(@target,@actor,@target,@action)",
            new{target,actor=tenant.UserId,action=id is null?"TenantCreated":"TenantUpdated"},tx);
        await tx.CommitAsync(ct);return target;
    }
    private sealed record TenantRow(Guid Id,string Name,string Slug,bool IsActive,int Revision);
    private sealed record AppRow(Guid TenantId,string Code,bool IsEnabled,string? InstanceUrl);
}

public static class DirectoryTenantEndpoints
{
    public static void MapDirectoryTenantEndpoints(this IEndpointRouteBuilder app)
    {
        var group=app.MapGroup("/api/v1/directory/tenants").RequireAuthorization();
        group.MapGet("",(DirectoryTenants service,CancellationToken ct)=>AdminUserEndpoints.Guard(async()=>Results.Ok(await service.List(ct))));
        group.MapPost("",(DirectoryTenantEdit input,DirectoryTenants service,CancellationToken ct)=>AdminUserEndpoints.Guard(async()=>Results.Ok(new{Id=await service.Save(null,input,ct)})));
        group.MapPut("/{id:guid}",(Guid id,DirectoryTenantEdit input,DirectoryTenants service,CancellationToken ct)=>AdminUserEndpoints.Guard(async()=>Results.Ok(new{Id=await service.Save(id,input,ct)})));
    }
}
