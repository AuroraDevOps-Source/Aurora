# Aurora shared tenant and user directory

Aurora is the source of truth for the login, company membership, company level and app access. Integration Hub and FreightOps can keep their Users screens and call these endpoints with the signed-in user's Aurora access token. They must not connect directly to Aurora's database.

## Access model

| Level | Scope | User administration |
| --- | --- | --- |
| AuroraAdmin | Platform | Manage companies, subscriptions/app entitlements and users; explicitly grant/revoke AuroraAdmin or disable a shared account. |
| TenantAdmin | Selected company | Invite users, edit owned profiles, set company levels and app grants, remove company access. |
| TenantPowerUser | Selected company | Use assigned apps with their power-user permissions. No user administration. |
| TenantUser | Selected company | Use assigned apps with their normal permissions. No user administration. |

AuroraAdmin is a separate global flag. The other three levels belong to a `(tenant_id, user_id)` membership, so the same login can have different responsibilities in different companies.

An app works only when the company, account and membership are active, the company has enabled the app, an administrator has granted it to the user, and the user has switched it on. Users can switch assigned apps off/on without granting themselves an unassigned app. Company app disablement preserves individual choices for later reactivation.

| Company level | Aurora role | FreightOps role | Hub role |
| --- | --- | --- | --- |
| TenantAdmin | aurora:Admin | fo:Admin | hub:Admin |
| TenantPowerUser | aurora:PowerUser | fo:Manager | hub:User |
| TenantUser | aurora:User | fo:Dock | hub:User |

These mappings use the apps' existing role names. Hub currently has no separate power-user role. Aurora calculates the three product roles from the membership level, preventing stale legacy role rows from elevating access.

## User experience

- **Account → Users & access** (`/account/users` or `/aurora/users`) lists the signed-in company's users. AuroraAdmins also see all AuroraAdmin accounts, once per login. Search by username or email and double-click a row or press Enter to edit. Another company's memberships and app grants are never shown. A platform-only row can be edited without creating a local membership.
- **Add user** creates a login in the signed-in company. An AuroraAdmin can supply an initial password to skip the invitation. Leave the field empty to invite a new or existing login.
- The user editor presents AuroraAdmin, TenantAdmin, TenantPowerUser and TenantUser in one Level dropdown. AuroraAdmin is offered only to platform administrators. Its underlying global flag remains separate from company membership, and level/profile changes save in one transaction.
- **Account → My apps** (`/account/apps`): each user switches assigned apps on/off for the selected company.
- **Account → Companies** (`/account/companies`): AuroraAdmin creates/edits companies and app entitlements. After creating a company, sign out and sign in selecting it to invite its first TenantAdmin.
- Shared account pages remain available even when Aurora's business app is off. Turning Aurora off also disables its Optimization/ShipScribe APIs; it does not remove access to the shared directory.
- Password sign-in lists every active company for accounts flagged `Aurora_User` and for AuroraAdmins. Other accounts see their active memberships only. New companies appear automatically.
- Selecting a company creates a missing staff membership on demand. AuroraAdmins enter as TenantAdmin. Other staff enter as TenantPowerUser if their active default membership is a power user or company administrator, and as TenantUser otherwise. Existing memberships and explicit restrictions remain in place.
- For `Aurora_User` accounts, selection grants the first visible, company-enabled app, preferring Aurora (Optimization or ShipScribe). Existing grants and off switches are preserved. A company with no visible enabled apps still needs configuration. Platform status alone does not give automatic app grants. Removing the staff flag removes staff-created memberships and inherited grants.

An invitation reuses the same user ID when the email already identifies an Aurora login. It does not replace the existing username or password. With the default invitation option, a new login remains invitation-pending with no usable password hash until the recipient follows the existing signed invitation flow and chooses a password. Resend is called after the database transaction commits; mail failure is reported and an administrator can resend the invitation.

**Disable account** is the sole deactivation control in the editor. Only an AuroraAdmin can change it. The checkbox disables sign-in across companies while retaining company memberships and their grants. The legacy API for membership deactivation remains available to integrations. Self-demotion, self-deactivation and last-administrator protections apply.

The company that created a login owns its profile. Other companies can edit their membership and app grants. AuroraAdmins can edit shared profiles. Entering a **New password** on someone else's account and saving applies the password across companies without email. Leaving it blank keeps the current password. Pending invitations can be resent from the editor. Use **Change password** for your own login.

## API

All endpoints require a valid Aurora bearer token. The signed `tenant_id` claim selects the session company. Company-qualified user routes require AuroraAdmin access and reject any company ID different from the signed session company. Configure each approved front-end origin in Aurora's existing CORS configuration. A browser must never contain a service/database secret.

| Method and path | Purpose |
| --- | --- |
| GET `/api/v1/directory/session` | Current user and tenant IDs, company name, level and administration capabilities. |
| GET `/api/v1/directory/apps` | Three known apps and the selected company's entitlements; administrators only. |
| GET `/api/v1/directory/all-users` | AuroraAdmin only. Compatibility route returning only the current company and the same visible users as the regular directory. |
| PUT or DELETE `/api/v1/directory/tenants/{companyId}/users/{id}` | AuroraAdmin only. Edit or remove a membership using the same body or revision as the signed-in company route. |
| POST `/api/v1/directory/tenants/{companyId}/users/{id}/reset-password` | AuroraAdmin only. Send `revision` and `newPassword` (10 to 256 characters). Success returns 204, rotates the security stamp, revokes stored tokens and records a PasswordReset audit entry. Issued access tokens can remain valid until expiry. |
| POST `/api/v1/directory/tenants/{companyId}/users/{id}/invitation` | AuroraAdmin only. Send an invitation for that membership. |
| PUT `/api/v1/directory/tenants/{companyId}/users/{id}/platform-access` | AuroraAdmin only. Change account-wide access from a specific membership. |
| GET `/api/v1/directory/users` | Current memberships plus other AuroraAdmins for platform administrators. Rows with `isMember=false` have no company grants to edit. |
| GET `/api/v1/directory/users/{id}` | One visible membership. |
| POST `/api/v1/directory/users` | Create/link a login, add membership/app grants and optionally send invitation. Returns `{ id, invitation: { sent, error } }`. |
| PUT `/api/v1/directory/users/{id}` | Save profile, membership, grants, optional password and account status atomically with the returned revision. |
| DELETE `/api/v1/directory/users/{id}?revision=...` | Remove access to the selected company; no identity deletion. |
| POST `/api/v1/directory/users/{id}/invitation` | Resend the account invitation. |
| PUT `/api/v1/directory/users/{id}/platform-access` | AuroraAdmin only: `{ isAuroraAdmin, isActive, revision }`. Target must be visible in the selected company. |
| GET `/api/v1/me/apps` | Current user's app grants and personal enabled choices. |
| PUT `/api/v1/me/apps/{code}` | Change a personal switch with `{ "isEnabled": false }`. |
| GET/POST `/api/v1/directory/tenants` | AuroraAdmin only: list or create companies. |
| PUT `/api/v1/directory/tenants/{id}` | AuroraAdmin only: update company and entitlements using its revision. |

The old `/api/v1/admin/users` routes remain aliases with the new permission and removal semantics. The accepted legacy level strings `Administrator`, `Power User`, `User` are converted to canonical company levels; responses use canonical names. The optional `isAuroraAdmin` field on a user edit can change the global level atomically with the profile/membership; only an AuroraAdmin may supply it. Self-demotion and last-administrator protections apply. The old `AuroraUser` toggle is rejected. Only AuroraAdmins can supply `loginPassword` (10 to 256 characters) or change `accountActive`. A password skips email and activates the login immediately. Creation with a password and an existing email returns 409. On edit, an empty or omitted password preserves the current password. Omit `loginPassword` for invitations.

Example invitation:

```json
{
  "userName": "alex",
  "email": "alex@example.com",
  "level": "TenantUser",
  "revision": "",
  "isActive": true,
  "sendInvitation": true,
  "applications": [
    { "code": "hub", "isAllowed": true, "isEnabled": true },
    { "code": "freightops", "isAllowed": true, "isEnabled": true }
  ]
}
```

`applications` is a complete replacement for the three managed app grants when supplied. Omitting it on an edit preserves grants; omitting it on creation defaults to Aurora only if the company has Aurora enabled. An empty array grants no app. `isAllowed` is the administrator's grant; `isEnabled` is the user's preference and should be preserved by administration screens. An existing grant can be retained while its company entitlement is off, but new grants require the company entitlement. Recognized codes are `aurora`, `freightops`, `hub`.

For company create/update send `{ name, slug, isActive, revision, applications }`, with application entries `{ code, isEnabled, instanceUrl }`. The URL is optional; configured URLs must use HTTPS (HTTP only on loopback), without embedded credentials, query strings or fragments. It controls launch navigation, not OIDC client registration. Register redirect URIs separately through the existing deployment configuration.

Stale edits return **409** and require a reload. Validation returns **400**, denied operations **403**, missing company-scoped targets **404**, and inactive/removed memberships **401**. Audit entries record actor, company, subject, action and timestamp; passwords and tokens are never audit payloads.

## Tokens and revocation

Authorization-code exchange and refresh both recalculate membership, effective applications, roles and audiences from Aurora. Tokens always include `aurora-directory-api`, and include `aurora-api`, `freightops-api` and/or `hub-api` only for effective application grants (the product catalog supplies the actual audience strings). Aurora validates its business/directory audiences and checks current membership and app access on every `/api/v1` request.

The default access-token lifetime is five minutes; `Auth:AccessTokenMinutes` can override it. A downstream API that validates JWTs locally may accept an already issued token until its expiration plus its configured clock skew. Immediate downstream revocation requires that app to check the shared directory/access state or adopt introspection. Logging in through an application's old independent authentication path would bypass Aurora's switches; those paths must be retired during the app's cutover.

## Migration and rollout

`0084_shared_directory.sql` adds shared account status, canonical membership levels/revisions, `user_product`, company revisions and `directory_audit`; it also updates the existing RLS helpers and login/application-list functions. It does not delete identities or business data.

Migration preserves existing individual product assignments rather than automatically granting every company app. Existing Aurora Admin/PowerUser/User memberships become the matching company levels. Only a legacy `Aurora_User` account with an Admin role in its default company becomes AuroraAdmin. Review this mapping before production deployment, including whether an intended operator qualifies. Existing product roles in the three managed apps subsequently follow the canonical level above. The legacy flag is retained for compatibility with unrelated integrations.

Deploy the migration and new API/client together. Use a verified database backup and the existing deployment lock, and apply only this reviewed migration after checking its prerequisites; do not run unrelated deferred migrations as part of this feature. The new application requires the new columns/functions. A rollback must account for the changed directory policies and functions, not just restore container images. Have users sign in again to refresh browser role claims.

For an entirely new installation, the existing seed process creates a TenantAdmin in the development/bootstrap company. Development also makes that configured account AuroraAdmin. Production requires the operator to explicitly set `Seed:AdminIsAuroraAdmin=true` during initial provisioning; ordinary production seeding does not elevate an existing account. Remove one-time bootstrap settings after provisioning. Do not enable development seeding on an established production installation merely to promote an account, since it also sets development company entitlements and OIDC clients.

The requested baseline republish is live as `20261210-republish-1`. This shared-directory change is a subsequent source change and is **not included in that published baseline**.

FreightOps and Integration Hub have not been modified by this change. Their next integration step is to point Users screens at these endpoints, use Aurora's stable `sub`/`tenant_id` IDs, and automatically create only required app-specific profiles on first SSO login. Existing local records must be matched through a reviewed ID mapping before changing their login paths; do not blindly merge same-named users or duplicate tenants. Their business data stays in their own databases.

## Verification

`tests/DirectoryChecks` exercises the real SQL migration, restricted `aurora_app` database role, HTTP endpoints, Identity invitation/password flow, company login selection and refresh controller. HTTP authentication is replaced with a test-only handler; these checks do not substitute for live OIDC/browser acceptance. Mail is recorded in memory and no external app is called.

Create an **empty disposable local** PostgreSQL database whose name starts with `aurora_directory_check_`, with the existing migration roles (`aurora_app`, `aurora_owner`, `aurora_admin`; the owner/admin roles need the same migration privileges as development). From the repository root:

```powershell
$env:DIRECTORY_TEST_CONNECTION='Host=127.0.0.1;Port=55484;Database=aurora_directory_check_example;Username=postgres'
dotnet run --project tests/DirectoryChecks
dotnet run --project tests/InvitationEmailChecks
dotnet run --project tests/ClientAuthChecks
dotnet run --project tests/TenantTabChecks
```

The directory suite refuses a remote, non-test or already initialized database. The old `tests/AdminUserChecks` command now runs this same isolated suite instead of manipulating a configured company's test account. Use a fresh empty database for each run.

Verified on December 10, 2026: all 85 directory integration checks, 33 invitation/password checks, client authentication/session checks and five navigation checks passed. API, client and migration Release builds passed. The API build retains its existing NuGet advisory warnings for `System.Security.Cryptography.Pkcs`; this change does not update that dependency. Evidence is in the ignored local `artifacts/shared-directory-checks/` folder. Production validation of the new directory features and downstream app cutover remain separate from the completed baseline republish.
