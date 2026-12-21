using Aurora.Contracts;
using Aurora.Infrastructure.Data;
using Aurora.Infrastructure.Tenancy;
using Dapper;

namespace Aurora.Api.Features.Routing;

public static class FreightOpsDocumentEndpoints
{
    public static void MapFreightOpsDocuments(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/order-imports").RequireAuthorization();
        group.MapGet("/destination", (FreightOpsDocumentGateway gateway, IConfiguration config, CancellationToken ct) => Guard(async () =>
        {
            var settings = await gateway.Configuration(ct);
            return Results.Ok(settings.Destination(config.GetValue<bool>("Synchronization:LocalWorkspace")));
        }));
        group.MapPost("/freightops/convert", (IFormFile file, FreightOpsDocumentGateway gateway,
            OrderImportHistoryStore history, NpgsqlConnectionFactory connections, ITenantContext tenant, CancellationToken ct) => Guard(async () =>
        {
            if (file.Length is <=0 or >OrderDocumentImport.MaxBytes ||
                Path.GetExtension(file.FileName).ToLowerInvariant() is not (".pdf" or ".docx" or ".xlsx" or ".csv" or ".txt"))
                return Results.BadRequest(new ApiErrorDto("Choose a PDF, Word, Excel, CSV or text document up to 10 MB."));
            var settings = await gateway.RequireSettings(ct);
            var id = await history.Start(file.FileName, ct);
            try
            {
                await using var db = await connections.OpenConnectionAsync(ct);
                await db.ExecuteAsync(new CommandDefinition("""
                    UPDATE order_import_history SET destination='freightops',connection_reference=@reference
                    WHERE id=@id AND tenant_id=@TenantId AND user_id=@UserId
                    """, new { id, tenant.TenantId, tenant.UserId, reference = FreightOpsDocumentGateway.Reference(settings) }, cancellationToken: ct));
                var orders = await gateway.ConvertDocument(file, settings, ct);
                await history.Converted(id, orders.Length, ct);
                return Results.Ok(new FreightOpsDocumentBatch(id, orders));
            }
            catch (Exception ex)
            {
                await history.Failed(id, ex is FreightOpsDocumentException or FormatException ? ex.Message : "FreightOps conversion did not finish. Try again.");
                throw;
            }
        })).WithDocumentUploadLimits();
        group.MapPost("/freightops/accounts", (FreightOpsDocumentCreate input, FreightOpsDocumentGateway gateway,
            NpgsqlConnectionFactory connections, ITenantContext tenant, CancellationToken ct) => Guard(async () =>
        {
            var settings = await gateway.RequireSettings(ct);
            await ValidateBatch(input, FreightOpsDocumentGateway.Reference(settings), connections, tenant, ct);
            return Results.Ok(await gateway.Match(input.Order, settings, ct));
        }));
        group.MapPost("/freightops/create", (FreightOpsDocumentCreate input, FreightOpsDocumentGateway gateway,
            OrderImportHistoryStore history, NpgsqlConnectionFactory connections, ITenantContext tenant, CancellationToken ct) =>
            history.TrackCreation(new OrderDocumentDraft { ImportId = input.ImportId, ImportRowId = input.RowId,
                TagNumber = input.Order?.ProNumber ?? "" }, () => Guard(async () =>
            {
                var settings = await gateway.RequireSettings(ct);
                await ValidateBatch(input, FreightOpsDocumentGateway.Reference(settings), connections, tenant, ct);
                var created = await gateway.Create(input.Order!, settings, ct);
                await history.RecordCreated(input.ImportId, created.ProNumber);
                return Results.Ok(created);
            })));
    }

    static async Task ValidateBatch(FreightOpsDocumentCreate input, string reference, NpgsqlConnectionFactory connections,
        ITenantContext tenant, CancellationToken ct)
    {
        if (input.Order is null || input.ImportId == Guid.Empty || input.RowId == Guid.Empty)
            throw new FormatException("Convert a document before creating FreightOps orders.");
        await using var db = await connections.OpenConnectionAsync(ct);
        if (!await db.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS(SELECT 1 FROM order_import_history WHERE id=@ImportId AND tenant_id=@TenantId AND user_id=@UserId
                AND destination='freightops' AND connection_reference=@reference AND status IN ('Converted','Orders created'))
            """, new { input.ImportId, reference, tenant.TenantId, tenant.UserId }, cancellationToken: ct)))
            throw new FormatException("This conversion is unavailable or its FreightOps connection changed. Convert the document again.");
    }

    static async Task<IResult> Guard(Func<Task<IResult>> action)
    {
        try { return await action(); }
        catch (FreightOpsDocumentException ex) { return Results.Json(new ApiErrorDto(ex.Message), statusCode: ex.Status); }
        catch (FormatException ex) { return Results.BadRequest(new ApiErrorDto(ex.Message)); }
        catch (System.Text.Json.JsonException) { return Results.Json(new ApiErrorDto("FreightOps returned incomplete document data. Check the source and retry conversion."), statusCode: 502); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        { return Results.Json(new ApiErrorDto("FreightOps did not confirm the request. Check FreightOps before retrying an order creation."), statusCode: 503); }
    }
}
