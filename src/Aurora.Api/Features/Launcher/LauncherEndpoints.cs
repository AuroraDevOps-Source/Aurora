using Aurora.Contracts;
using Aurora.Infrastructure.Data;
using Aurora.Infrastructure.Tenancy;
using Dapper;

namespace Aurora.Api.Features.Launcher;

public static class LauncherEndpoints
{
    /// <summary>
    /// Enabled company tabs and their public URLs, identical for every company member.
    /// </summary>
    private const string Sql =
        """
        SELECT code AS "Code",name AS "Name",description AS "Description",
               CASE WHEN code='hub' THEN COALESCE(url,@hubUrl) ELSE url END AS "Url",
               true AS "HasAccess"
        FROM public.aurora_tenant_applications();
        """;

    public static void MapLauncherEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/me").RequireAuthorization();

        group.MapGet("/navigation", async (NpgsqlConnectionFactory factory, CancellationToken ct) =>
        {
            await using var db=await factory.OpenConnectionAsync(ct);
            var json=await db.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT public.aurora_tenant_navigation()",cancellationToken:ct));
            return json is null ? Results.Forbid() : Results.Ok(System.Text.Json.JsonSerializer.Deserialize<TenantNavigationSettings>(json));
        });

        group.MapGet("/tenant", async (NpgsqlConnectionFactory factory, ITenantContext tenant, CancellationToken ct) =>
        {
            await using var db=await factory.OpenConnectionAsync(ct);
            var company=await db.QuerySingleAsync<WorkspaceTenantDto>(new CommandDefinition("SELECT id,name FROM tenant WHERE id=@TenantId AND is_active",new {tenant.TenantId},cancellationToken:ct));
            return Results.Ok(company);
        });

        group.MapGet("/products", async (
            NpgsqlConnectionFactory connectionFactory,
            IConfiguration configuration,
            CancellationToken cancellationToken) =>
        {
            await using var connection = await connectionFactory.OpenConnectionAsync(cancellationToken);

            var products = await connection.QueryAsync<ProductDto>(new CommandDefinition(
                Sql,
                new { hubUrl = configuration["Products:HubUrl"] },
                cancellationToken: cancellationToken));

            return Results.Ok(products.AsList());
        });
    }
}
