namespace Aurora.Api.Features.Routing;

public static class DocumentDestinationGuard
{
    public static bool IndependentOfNova(string path) => path == "/api/v1/order-imports/destination"
        || path.StartsWith("/api/v1/order-imports/west-delivery/", StringComparison.Ordinal)
        || path == "/api/v1/order-imports/freightops" || path.StartsWith("/api/v1/order-imports/freightops/", StringComparison.Ordinal)
        || path == "/api/v1/tms/orders/import/history" || path.StartsWith("/api/v1/tms/orders/import/history/", StringComparison.Ordinal);

    public static bool LegacyDocumentPath(string path) =>
        path is "/api/v1/tms/orders/import" or "/api/v1/tms/orders/import/check" or "/api/v1/tms/orders/import/addresses"
        or "/api/v1/tms/orders/convert-document" or "/api/v1/tms/orders/convert-document/jobs"
        or "/api/v1/aurora/firebird/orders/import" or "/api/v1/aurora/firebird/orders/import/preflight"
        || path.StartsWith("/api/v1/order-imports/", StringComparison.Ordinal) && path.Contains("/orders/", StringComparison.Ordinal);
}
