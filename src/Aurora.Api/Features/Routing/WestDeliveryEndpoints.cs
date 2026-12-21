using System.Net.Http.Headers;
using Aurora.Contracts;
using Aurora.Infrastructure.Tenancy;
using Aurora.Modules.Routing;

namespace Aurora.Api.Features.Routing;

public static class WestDeliveryEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/order-imports/west-delivery").RequireAuthorization();
        group.MapGet("/enabled", async (HttpContext context, IConfiguration config, ITenantContext tenant,
            FreightOpsDocumentGateway gateway, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (!context.User.IsInRole("aurora:Admin") && !context.User.IsInRole("aurora:PowerUser"))
                return Results.Ok(false);
            if (Connection(config, tenant) == null) return Results.Ok(false);
            try { return Results.Ok((await gateway.Configuration(ct)).Enabled); }
            catch (FreightOpsDocumentException) { return Results.Ok(false); }
        });
        group.MapPost("/{operation}", Send)
            .RequireAuthorization(p => p.RequireRole("aurora:Admin","aurora:PowerUser"))
            .DisableAntiforgery(); // API uses bearer auth, as for document uploads.
    }

    // This capability never selects the destination of ordinary order imports.
    static (Uri Url, string Token)? Connection(IConfiguration config, ITenantContext tenant)
    {
        var section = config.GetSection("WestDelivery");
        if (!string.Equals(section["Enabled"],"true",StringComparison.OrdinalIgnoreCase))
            return null;
        if (!Guid.TryParse(section["TenantId"],out var id) || id == Guid.Empty || tenant.TenantIdOrNull != id ||
            section["Token"] is not {Length: >=32} token || token.Any(char.IsWhiteSpace) ||
            !Uri.TryCreate(section["ApiUrl"],UriKind.Absolute,out var url) || url.UserInfo.Length > 0 ||
            url.Query.Length > 0 || url.Fragment.Length > 0 || url.AbsolutePath != "/" ||
            (url.Scheme != Uri.UriSchemeHttps && !(url.IsLoopback && url.Scheme == Uri.UriSchemeHttp)))
            return null;
        return (url,token);
    }

    static async Task<IResult> Send(string operation, DateOnly date, IFormFile file, HttpContext context,
        IConfiguration config, ITenantContext tenant, FreightOpsDocumentGateway gateway,
        IHttpClientFactory clients, CancellationToken ct)
    {
        const string retry = "FreightOps did not confirm the result. Preview the same file and date before retrying.";
        context.Response.Headers.CacheControl = "no-store";
        if (operation is not ("preview" or "commit") || Connection(config,tenant) is not {} connection)
            return Results.NotFound();
        try
        {
            if (!(await gateway.Configuration(ct)).Enabled) return Results.Forbid();
            var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (date == default || file.Length is <=0 or >5000000 || extension is not (".csv" or ".xlsx"))
                return Results.BadRequest(new ApiErrorDto("Choose a date and a CSV or XLSX file up to 5 MB."));
            var preview = operation == "commit" ? (await context.Request.ReadFormAsync(ct))["preview"].ToString() : null;
            if (operation == "commit" && preview?.Length != 64)
                return Results.BadRequest(new ApiErrorDto("Preview the delivery before creating it."));
            using var stream = file.OpenReadStream();
            var rows = extension == ".csv" ? WestDelivery.ReadCsv(stream) : WestDelivery.Read(stream);

            using var http = clients.CreateClient("WestDelivery");
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",connection.Token);
            using var response = await http.PostAsJsonAsync(new Uri(connection.Url,"api/shipscribe/v1/west-delivery/" + operation),
                new { tenant.TenantId, tenant.UserId, date, rows, preview }, ct);
            if ((int)response.StatusCode is 400 or 409)
            {
                var problem = await response.Content.ReadFromJsonAsync<ApiErrorDto>(ct);
                return Results.Json(problem ?? new ApiErrorDto(retry),statusCode:(int)response.StatusCode);
            }
            if (!response.IsSuccessStatusCode)
                return Results.Json(new ApiErrorDto(retry),statusCode:502);
            var result = await response.Content.ReadFromJsonAsync<WestDeliveryResult>(ct);
            if (result == null || result.Shipments != rows.Length || result.Stops != rows.DistinctBy(r=>r.Stop).Count() ||
                string.IsNullOrWhiteSpace(result.Number) || !(result.State=="existing" ||
                (operation=="preview" ? result.State=="preview" && result.Preview?.Length==64 : result.State=="created")))
                return Results.Json(new ApiErrorDto(retry),statusCode:502);
            return Results.Ok(result with { Origin = rows[0].Terminal });
        }
        catch (FormatException e) { return Results.BadRequest(new ApiErrorDto(e.Message)); }
        catch (FreightOpsDocumentException) { return Results.Forbid(); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or NotSupportedException)
        { return Results.Json(new ApiErrorDto(retry),statusCode:502); }
    }
}
