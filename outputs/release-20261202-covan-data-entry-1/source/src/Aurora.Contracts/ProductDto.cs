namespace Aurora.Contracts;

/// <summary>
/// One application enabled by the company's menu settings for all its members.
/// <paramref name="Url"/> is where to send the user — for FreightOps that is this tenant's own
/// deployment, since it is installed once per customer rather than shared.
/// <paramref name="HasAccess"/> is retained for older clients and is true for every returned tab.
/// </summary>
public sealed record ProductDto(
    string Code,
    string Name,
    string? Description,
    string? Url,
    bool HasAccess);
