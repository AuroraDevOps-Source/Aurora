namespace Aurora.Infrastructure.Entities;

/// <summary>
/// A user can belong to more than one tenant (§6.2) — this is the membership fact.
/// The default membership supports existing sessions and integration mappings;
/// password sign-in lets shared users choose among their active memberships.
/// </summary>
public sealed class UserTenant
{
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public bool IsDefault { get; set; }
    public bool IsActive { get; set; } = true;
    public string AccessLevel { get; set; } = "TenantUser";
    public DateTimeOffset JoinedUtc { get; set; }
}
