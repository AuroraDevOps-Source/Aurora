using System.Security.Claims;
using Aurora.Infrastructure.Data;
using Aurora.Infrastructure.Entities;
using Aurora.Infrastructure.Tenancy;
using Aurora.Api.Features.Auth;
using Dapper;
using Microsoft.AspNetCore; // GetOpenIddictServerRequest() — OpenIddictServerAspNetCoreHelpers lives here, not OpenIddict.Server.AspNetCore
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Aurora.Api.Controllers;

[ApiController]
public sealed class AuthorizationController(
    UserManager<ApplicationUser> userManager,
    AuroraDbContext dbContext,
    NpgsqlConnectionFactory connectionFactory) : ControllerBase
{
    [HttpGet("~/connect/authorize")]
    [HttpPost("~/connect/authorize")]
    public async Task<IActionResult> Authorize()
    {
        var request = HttpContext.GetOpenIddictServerRequest()
            ?? throw new InvalidOperationException("The OpenID Connect request cannot be retrieved.");

        // The pre-authentication cookie set by /api/auth/login (see LoginEndpoints) is what
        // makes this silent: the client is registered with ConsentType.Implicit, so once this
        // cookie is present OpenIddict signs in and redirects straight back with a code —
        // the user never sees anything here.
        var result = await HttpContext.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        if (result is not { Succeeded: true })
        {
            // This endpoint is browser navigation, unlike the bearer-protected API. An
            // anonymous product sign-in must resume the same PKCE request after login.
            // Silent checks still receive the OIDC login_required error.
            if (request.HasPromptValue("none"))
                return Forbid(
                    authenticationSchemes: [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme],
                    properties: new AuthenticationProperties(new Dictionary<string, string?>
                    {
                        [OpenIddictServerAspNetCoreConstants.Properties.Error] = Errors.LoginRequired
                    }));

            var parameters = Request.HasFormContentType
                ? QueryString.Create(await Request.ReadFormAsync(HttpContext.RequestAborted))
                : Request.QueryString;
            var returnTo = Request.PathBase + Request.Path + parameters;
            return LocalRedirect("/login?returnUrl=" + Uri.EscapeDataString(returnTo));
        }

        // AuthenticateAsync(scheme) does not update the ambient HttpContext.User (it's still
        // whatever the *default* scheme resolved, which found no bearer token here) — but
        // ITenantContext reads HttpContext.User, and the user_tenant lookup below needs
        // app.user_id set from *this* principal. Make it the ambient one.
        HttpContext.User = result.Principal;

        var user = await userManager.GetUserAsync(result.Principal)
            ?? throw new InvalidOperationException("The authenticated user could not be resolved.");
        if (!user.IsActive || user.InvitationPending || await userManager.IsLockedOutAsync(user))
            return Forbid(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);

        // user_tenant's RLS policy is scoped by user_id, not tenant_id (see its DbUp script) —
        // by design, since this lookup runs before any tenant is known.
        Guid? selected = null;
        if (result.Properties?.Items.ContainsKey("selected_tenant") == true || user.IsAuroraAdmin)
        {
            await using var selectionDb = await connectionFactory.OpenConnectionAsync(HttpContext.RequestAborted);
            if (Guid.TryParse(result.Properties?.Items.TryGetValue("selected_tenant", out var value) == true ? value : null, out var choice)
                && await selectionDb.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM public.aurora_login_tenants() WHERE id=@choice)", new { choice }))
                selected = choice;
            else
            {
                if (request.HasPromptValue("none"))
                    return Forbid(new AuthenticationProperties(new Dictionary<string,string?> {
                        [OpenIddictServerAspNetCoreConstants.Properties.Error] = Errors.LoginRequired
                    }), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
                var query = Request.HasFormContentType ? QueryString.Create(await Request.ReadFormAsync(HttpContext.RequestAborted)) : Request.QueryString;
                return LocalRedirect("/login?returnUrl=" + Uri.EscapeDataString(Request.PathBase + Request.Path + query));
            }
        }
        var memberships = dbContext.UserTenants.Where(ut => ut.UserId == user.Id && ut.IsActive);
        memberships = selected is {} tenantChoice
            ? memberships.Where(ut => ut.TenantId == tenantChoice)
            : memberships.Where(ut => ut.IsDefault);
        var tenantChoiceId = await memberships
            .Select(ut => (Guid?)ut.TenantId)
            .SingleOrDefaultAsync();
        if (tenantChoiceId is not {} tenantId) return Forbid(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);

        // Make the now-resolved tenant visible to ITenantContext for the rest of this request —
        // there is no tenant_id claim yet to read it from (identity.SetClaim below is what
        // creates it), and the tenant-scoped role lookup that follows needs it.
        HttpContext.Items[HttpTenantContext.TenantOverrideItemsKey] = tenantId;

        // Directory access combines the active membership, company entitlement,
        // administrator grant and user's own app switch. Identity's global role lookup
        // cannot represent this tenant-specific access.
        await using var roleConnection = await connectionFactory.OpenConnectionAsync(HttpContext.RequestAborted);
        var access = await DirectoryIdentity.Load(roleConnection,tenantId,user.Id,HttpContext.RequestAborted);
        if (access is null) return Forbid(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);

        var identity = new ClaimsIdentity(
            authenticationType: TokenValidationParameters.DefaultAuthenticationType,
            nameType: Claims.Name,
            roleType: Claims.Role);

        identity.SetClaim(Claims.Subject, user.Id.ToString())
                .SetClaim(Claims.Email, user.Email)
                .SetClaim(Claims.EmailVerified, user.EmailConfirmed)
                .SetClaim(Claims.Name, user.UserName)
                .SetClaim("tenant_id", tenantId.ToString())
                .SetClaims(Claims.Role, [.. access.Roles]);

        // Include only effective app audiences plus shared account management.
        identity.SetScopes(request.GetScopes());
        identity.SetResources([.. access.Audiences]);

        identity.SetDestinations(claim => claim.Type switch
        {
            Claims.Subject or Claims.Name or Claims.Email or Claims.Role or "tenant_id"
                => [Destinations.AccessToken],
            _ => [Destinations.AccessToken]
        });

        return SignIn(new ClaimsPrincipal(identity), OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    [HttpPost("~/connect/token")]
    public async Task<IActionResult> Exchange()
    {
        var request = HttpContext.GetOpenIddictServerRequest()
            ?? throw new InvalidOperationException("The OpenID Connect request cannot be retrieved.");

        if (!request.IsAuthorizationCodeGrantType() && !request.IsRefreshTokenGrantType())
        {
            throw new NotImplementedException($"Unsupported grant type '{request.GrantType}'.");
        }

        // Authorization-code and refresh-token grants both resolve to a principal that was
        // already signed in via /connect/authorize — re-assert it, refreshing its claims.
        var result = await HttpContext.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        if (result is not { Succeeded: true })
        {
            return Forbid(
                authenticationSchemes: [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme],
                properties: new AuthenticationProperties(new Dictionary<string, string?>
                {
                    [OpenIddictServerAspNetCoreConstants.Properties.Error] = Errors.InvalidGrant,
                    [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] =
                        "The token is no longer valid."
                }));
        }

        var subject = result.Principal.GetClaim(Claims.Subject);
        var user = subject is null ? null : await userManager.FindByIdAsync(subject);
        if (user is null || !user.IsActive || user.InvitationPending)
        {
            return Forbid(
                authenticationSchemes: [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme],
                properties: new AuthenticationProperties(new Dictionary<string, string?>
                {
                    [OpenIddictServerAspNetCoreConstants.Properties.Error] = Errors.InvalidGrant,
                    [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] =
                        "The user no longer exists."
                }));
        }

        var tenantClaim=result.Principal.FindFirst("tenant_id")?.Value;
        if(!Guid.TryParse(tenantClaim,out var refreshTenant))return Forbid(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        HttpContext.User=result.Principal;
        await using var refreshDb=await connectionFactory.OpenConnectionAsync(HttpContext.RequestAborted);
        var access=await DirectoryIdentity.Load(refreshDb,refreshTenant,user.Id,HttpContext.RequestAborted);
        if(access is null)return Forbid(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        result.Principal.SetClaims(Claims.Role,[..access.Roles]);
        result.Principal.SetResources([..access.Audiences]);
        result.Principal.SetClaim(Claims.Name,user.UserName);
        result.Principal.SetClaim(Claims.Email,user.Email);
        result.Principal.SetClaim(Claims.EmailVerified,user.EmailConfirmed);
        foreach(var claim in result.Principal.Claims.Where(c=>c.Type is Claims.Role or Claims.Name or Claims.Email or Claims.EmailVerified))claim.SetDestinations(Destinations.AccessToken);
        return SignIn(result.Principal, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }
}
