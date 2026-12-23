namespace Aurora.Contracts;

public sealed record AdminUserDto(Guid Id,string UserName,string Email,string Level,string Revision,
    bool CanEdit, bool? AuroraUser=null, bool IsActive=true, UserAppAccess[]? Applications=null,
    bool CanEditProfile=true, bool IsAuroraAdmin=false, bool InvitationPending=false, bool AccountActive=true, bool IsMember=true);
public sealed record AdminUserEdit(string UserName,string Email,string Level,string? LoginPassword,string Revision,bool SendInvitation=true,bool? AuroraUser=null,
    bool IsActive=true, UserAppAccess[]? Applications=null, bool? IsAuroraAdmin=null, bool? AccountActive=null)
{
    public override string ToString() => nameof(AdminUserEdit);
}
public sealed record InvitationEmailResult(bool Sent, string? Error);
public sealed record AdminUserCreated(Guid Id, InvitationEmailResult Invitation);
public sealed record CompanyDirectory(Guid TenantId, string Name, bool IsActive, DirectoryApp[] Apps, AdminUserDto[] Users);
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);
public sealed record AdminPasswordReset(string Revision, string NewPassword)
{
    public override string ToString() => nameof(AdminPasswordReset);
}
