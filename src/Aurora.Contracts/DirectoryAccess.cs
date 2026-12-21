namespace Aurora.Contracts;

public static class DirectoryLevels
{
    public const string AuroraAdmin = "AuroraAdmin";
    public const string TenantAdmin = "TenantAdmin";
    public const string TenantPowerUser = "TenantPowerUser";
    public const string TenantUser = "TenantUser";
    public static string TenantLevel(string value) => value switch
    {
        TenantAdmin or "Administrator" => TenantAdmin,
        TenantPowerUser or "Power User" => TenantPowerUser,
        TenantUser or "User" => TenantUser,
        _ => throw new FormatException("Choose TenantAdmin, TenantPowerUser, or TenantUser.")
    };
    public static string ProductRole(string code, string level) => (code, TenantLevel(level)) switch
    {
        ("aurora", TenantAdmin) => "aurora:Admin",
        ("aurora", TenantPowerUser) => "aurora:PowerUser",
        ("aurora", _) => "aurora:User",
        ("freightops", TenantAdmin) => "fo:Admin",
        ("freightops", TenantPowerUser) => "fo:Manager",
        ("freightops", _) => "fo:Dock",
        ("hub", TenantAdmin) => "hub:Admin",
        ("hub", _) => "hub:User",
        _ => throw new FormatException("Choose Aurora, FreightOps, or Integration Hub.")
    };
    public static bool CanManage(string level) => level is AuroraAdmin or TenantAdmin;
}

public sealed record UserAppAccess(string Code, bool IsAllowed, bool IsEnabled = true);
public sealed record DirectoryApp(string Code, string Name, bool IsEnabled);
public sealed record DirectorySession(Guid UserId, Guid TenantId, string Level, bool CanManageUsers, bool CanManageTenants, string CompanyName="");
public sealed record MyAppSetting(bool IsEnabled);
public sealed record PlatformAccessEdit(bool IsAuroraAdmin, bool IsActive, string Revision);
public sealed record TenantAppEdit(string Code, bool IsEnabled, string? InstanceUrl = null);
public sealed record DirectoryTenant(Guid Id, string Name, string Slug, bool IsActive, int Revision, TenantAppEdit[] Applications);
public sealed record DirectoryTenantEdit(string Name, string Slug, bool IsActive, int Revision, TenantAppEdit[] Applications);
