using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Aurora.Api.Features.Auth;
using Aurora.Contracts;
using Aurora.Infrastructure.Data;
using Dapper;
using Microsoft.AspNetCore.DataProtection;

namespace Aurora.Api.Features.Routing;

public sealed class FreightOpsDocumentException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

public sealed record DataEntryConfiguration(bool Enabled, bool HasNova, TenantSettingsService.FreightOpsSecret? FreightOps)
{
    public bool UsesFreightOps => FreightOps?.UseForDataEntry ?? (!HasNova && !string.IsNullOrWhiteSpace(FreightOps?.ApiUrl));
    public DataEntryDestination Destination(bool localWorkspace)
    {
        if (!Enabled) return new("disabled", SetupMessage: "Data Entry is turned off in this tenant's settings.", Enabled: false);
        if (UsesFreightOps) return new("freightops", FreightOps?.ApiUrl, FreightOpsDocumentGateway.ConnectionIssue(FreightOps));
        return new(localWorkspace ? "aurora" : "nova", SetupMessage: !localWorkspace && !HasNova
            ? "No order destination is configured. Save a FreightOps or Nova connection in Edit Tenant → Connections." : null);
    }
}

public sealed class FreightOpsDocumentGateway(NpgsqlConnectionFactory connections,
    IDataProtectionProvider protection, IHttpClientFactory clients)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private HttpClient? authenticated;

    public async Task<DataEntryConfiguration> Configuration(CancellationToken ct)
    {
        await using var db = await connections.OpenConnectionAsync(ct);
        var json = await db.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
            "SELECT public.aurora_tenant_data_entry_configuration()", cancellationToken: ct));
        return json is null ? throw new FreightOpsDocumentException(403, "This company's Data Entry workspace is unavailable.")
            : JsonSerializer.Deserialize<DataEntryConfiguration>(json)!;
    }

    public static string Reference(TenantSettingsService.FreightOpsSecret settings) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(settings))));

    public static Uri ValidateConnection(TenantSettingsService.FreightOpsSecret settings)
    {
        if (ConnectionIssue(settings) is {} issue) throw new FreightOpsDocumentException(503, issue);
        var url = new Uri(settings.ApiUrl);
        return new Uri(url.AbsoluteUri.TrimEnd('/') + "/");
    }

    public static string? ConnectionIssue(TenantSettingsService.FreightOpsSecret? settings)
    {
        if (settings is null || !Uri.TryCreate(settings.ApiUrl, UriKind.Absolute, out var url) || url.Scheme != "https" ||
            url.UserInfo.Length > 0 || url.Query.Length > 0 || url.Fragment.Length > 0)
            return "Save the FreightOps HTTPS URL in Edit Tenant → Connections → FreightOps.";
        if (string.IsNullOrWhiteSpace(settings.UserName) || string.IsNullOrEmpty(settings.ProtectedPassword))
            return "Save the FreightOps user ID and password in Edit Tenant → Connections → FreightOps to convert documents and create orders.";
        return null;
    }

    public async Task<TenantSettingsService.FreightOpsSecret> RequireSettings(CancellationToken ct)
    {
        var config = await Configuration(ct);
        if (!config.Enabled) throw new FreightOpsDocumentException(403, "Data Entry is turned off in this tenant's settings.");
        if (!config.UsesFreightOps) throw new FreightOpsDocumentException(409, "Data Entry is no longer set to FreightOps. Reload this page.");
        var settings = config.FreightOps ?? throw new FreightOpsDocumentException(503, "Save your company’s FreightOps connection in Tenant Settings first.");
        ValidateConnection(settings);
        return settings;
    }

    private async Task<HttpClient> Connect(TenantSettingsService.FreightOpsSecret settings, CancellationToken ct)
    {
        if (authenticated is not null) return authenticated;
        var url = ValidateConnection(settings);
        string password;
        try { password = protection.CreateProtector("Aurora.TenantFreightOpsPassword.v1").Unprotect(settings.ProtectedPassword!); }
        catch (CryptographicException) { throw new FreightOpsDocumentException(503, "Re-enter the FreightOps password in your company’s Connections settings."); }
        var client = clients.CreateClient("FreightOpsDocuments");
        client.BaseAddress = url;
        client.Timeout = TimeSpan.FromMinutes(4);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Aurora-DataEntry/1.0");
        using var response = await client.PostAsJsonAsync("api/Authenticate/login", new { username = settings.UserName, password }, ct);
        if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            throw new FreightOpsDocumentException(503, "FreightOps rejected the saved user ID or password. Update the company’s Connections settings.");
        var result = await Result(response, ct);
        if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("token", out var token) ||
            token.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(token.GetString()))
            throw new FreightOpsDocumentException(502, "FreightOps did not return a login token. Check the saved connection.");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.GetString());
        return authenticated = client;
    }

    public async Task<FreightOpsDocumentOrder[]> ConvertDocument(IFormFile file, TenantSettingsService.FreightOpsSecret settings, CancellationToken ct)
    {
        var client = await Connect(settings, ct);
        using var form = new MultipartFormDataContent();
        using var stream = file.OpenReadStream();
        using var content = new StreamContent(stream);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(content, "file", Path.GetFileName(file.FileName));
        using var response = await client.PostAsync("api/ProDocument/Convert", form, ct);
        var result = await Result(response, ct);
        if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("json", out var json) || json.ValueKind != JsonValueKind.String)
            throw new FreightOpsDocumentException(502, "FreightOps returned an incomplete conversion response.");
        return ParseOrders(json.GetString()!);
    }

    public static FreightOpsDocumentOrder[] ParseOrders(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var orders = root.ValueKind == JsonValueKind.Array
            ? root.Deserialize<FreightOpsDocumentOrder[]>(Json)
            : [root.Deserialize<FreightOpsDocumentOrder>(Json)!];
        if (orders is null || orders.Length is 0 or >100 || orders.Any(o => o is null ||
            o.Shipper is null || o.CarrierConsignee is null || o.LineItems is not { Count: >0 } ||
            o.LineItems.Any(l => l?.Sku is null)))
            throw new FormatException("The converted document did not contain complete freight orders. Check the source document.");
        foreach (var order in orders)
        {
            order.Shipper.Address ??= new();
            order.CarrierConsignee.Address ??= new();
            order.Shipper.Ack ??= [];
            order.CarrierConsignee.Po ??= [];
            order.CarrierConsignee.Notes ??= [];
        }
        return orders;
    }

    public async Task<FreightOpsAccountMatches> Match(FreightOpsDocumentOrder order,
        TenantSettingsService.FreightOpsSecret settings, CancellationToken ct)
    {
        var client = await Connect(settings, ct);
        using var response = await client.PostAsJsonAsync("api/ProDocument/MatchAccounts",
            new { order.Shipper, order.CarrierConsignee }, Json, ct);
        return (await Result(response, ct)).Deserialize<FreightOpsAccountMatches>(Json)
            ?? throw new FreightOpsDocumentException(502, "FreightOps account lookup returned no result.");
    }

    public async Task<FreightOpsDocumentCreated> Create(FreightOpsDocumentOrder order,
        TenantSettingsService.FreightOpsSecret settings, CancellationToken ct)
    {
        order.Validate();
        var client = await Connect(settings, ct);
        // This endpoint creates only. Never use FreightOps' TMS upsert or retry a business write automatically.
        using var response = await client.PostAsJsonAsync("api/ProDocument/Create", order, Json, ct);
        var created = (await Result(response, ct)).Deserialize<FreightOpsDocumentCreated>(Json);
        if (created?.ProNumber != order.ProNumber)
            throw new FreightOpsDocumentException(502, "Creation was not confirmed. Check FreightOps before retrying this PRO.");
        return created with { Warnings = created.Warnings ?? [] };
    }

    public static async Task<JsonElement> Result(HttpResponseMessage response, CancellationToken ct)
    {
        JsonElement body;
        try { body = await response.Content.ReadFromJsonAsync<JsonElement>(ct); }
        catch (JsonException) { throw new FreightOpsDocumentException(502, "FreightOps returned an unexpected response. Check its connection and availability."); }
        var isError = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("isError", out var error) && error.ValueKind == JsonValueKind.True;
        if (!response.IsSuccessStatusCode || isError)
        {
            var status = (int)response.StatusCode;
            var message = "FreightOps could not complete the request. Check FreightOps before retrying an order creation.";
            if (status is 400 or 409 or 422 && body.ValueKind == JsonValueKind.Object && body.TryGetProperty("responseException", out var problem) &&
                problem.ValueKind == JsonValueKind.Object && problem.TryGetProperty("exceptionMessage", out var detail) && detail.ValueKind == JsonValueKind.String)
                message = detail.GetString()![..Math.Min(detail.GetString()!.Length, 1000)];
            if (status is 401 or 403) message = "The saved FreightOps user does not have access. Check the company’s Connections settings.";
            throw new FreightOpsDocumentException(status is 400 or 409 or 422 ? status : 502, message);
        }
        if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("result", out var result))
            throw new FreightOpsDocumentException(502, "FreightOps returned an incomplete response.");
        return result.Clone();
    }
}
