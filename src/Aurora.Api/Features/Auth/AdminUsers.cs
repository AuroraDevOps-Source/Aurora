using Aurora.Contracts;
using FirebirdSql.Data.FirebirdClient;

namespace Aurora.Api.Features.Auth;

public static class AdminUserEndpoints
{
    public static void MapAdminUserEndpoints(this IEndpointRouteBuilder app)
    {
        Map(app.MapGroup("/api/v1/admin/users").RequireAuthorization());
        Map(app.MapGroup("/api/v1/directory/users").RequireAuthorization());
        app.MapGet("/api/v1/directory/all-users",(AdminUsers service,CancellationToken ct)=>
            Guard(async()=>Results.Ok(await service.CurrentDirectory(ct)))).RequireAuthorization();
        var crossCompany=app.MapGroup("/api/v1/directory/tenants/{companyId:guid}/users").RequireAuthorization();
        crossCompany.AddEndpointFilter(async (invocation,next)=>
        {
            var context=invocation.HttpContext;
            var service=context.RequestServices.GetRequiredService<AdminUsers>();
            var companyId=Guid.Parse((string)context.Request.RouteValues["companyId"]!);
            return await Guard(async ()=>
            {
                await service.RequireCurrentCompany(companyId,context.RequestAborted);
                return (IResult)(await next(invocation))!;
            });
        });
        MapExistingUserActions(crossCompany);
        crossCompany.MapPost("/{id:guid}/reset-password",(Guid id,AdminPasswordReset input,AdminUsers service,
            CancellationToken ct)=>Guard(async()=>
        {
            await service.ResetPassword(id,input,ct);
            return Results.NoContent();
        }));
        app.MapGet("/api/v1/directory/session",(AdminUsers service,CancellationToken ct)=>Guard(async()=>Results.Ok(await service.Session(ct)))).RequireAuthorization();
        app.MapGet("/api/v1/directory/apps",(AdminUsers service,CancellationToken ct)=>Guard(async()=>Results.Ok(await service.Applications(ct)))).RequireAuthorization();
    }
    private static void Map(RouteGroupBuilder group)
    {
        group.MapGet("",(AdminUsers service,CancellationToken ct)=>Guard(async()=>Results.Ok(await service.List(ct))));
        group.MapGet("/{id:guid}",(Guid id,AdminUsers service,CancellationToken ct)=>Guard(async()=>
            (await service.List(ct)).FirstOrDefault(u=>u.Id==id) is {} user?Results.Ok(user):Results.NotFound()));
        group.MapPost("",(AdminUserEdit input,AdminUsers service,IInvitationEmail email,CancellationToken ct)=>Guard(async()=>
        {
            var id=await service.Save(null,input,ct);
            // Send only after the transaction commits. Email failure must not undo a created user.
            var invitation=input.SendInvitation && string.IsNullOrEmpty(input.LoginPassword)?await service.SendInvitation(id,email,ct):new InvitationEmailResult(false,null);
            return Results.Ok(new AdminUserCreated(id,invitation));
        }));
        MapExistingUserActions(group);
    }
    private static void MapExistingUserActions(RouteGroupBuilder group)
    {
        group.MapPost("/{id:guid}/invitation",(Guid id,AdminUsers service,IInvitationEmail email,CancellationToken ct)=>Guard(async()=>Results.Ok(await service.SendInvitation(id,email,ct))));
        group.MapPut("/{id:guid}",(Guid id,AdminUserEdit input,AdminUsers service,CancellationToken ct)=>Guard(async()=>Results.Ok(await service.Save(id,input,ct))));
        group.MapDelete("/{id:guid}",(Guid id,string revision,AdminUsers service,CancellationToken ct)=>Guard(async()=>{await service.Delete(id,revision,ct);return Results.Ok();}));
        group.MapPut("/{id:guid}/platform-access",(Guid id,PlatformAccessEdit input,AdminUsers service,CancellationToken ct)=>Guard(async()=>{await service.SetPlatformAccess(id,input,ct);return Results.NoContent();}));
    }
    internal static async Task<IResult> Guard(Func<Task<IResult>> action)
    {
        try{return await action();}
        catch(UnauthorizedAccessException){return Results.Forbid();}
        catch(DirectoryConflictException ex){return Results.Conflict(new ApiErrorDto(ex.Message));}
        catch(FormatException ex){return Results.BadRequest(new ApiErrorDto(ex.Message));}
        catch(KeyNotFoundException ex){return Results.NotFound(new ApiErrorDto(ex.Message));}
        catch(FbException ex) when(ex.Errors.Cast<FbError>().Any(e=>e.Number==335544472)){return Results.BadRequest(new ApiErrorDto("Firebird rejected the Nova username or password. Enter the credentials for this Firebird installation; leaving the password blank reuses the saved password."));}
        catch(FbException){return Results.BadRequest(new ApiErrorDto("Could not connect to Nova. Check the server, database path, and credentials."));}
        catch(TimeoutException){return Results.Json(new ApiErrorDto("The database connection timed out. Check the server address, port, and network connection. For Firebird installed on this PC, use 127.0.0.1."),statusCode:503);}
        catch(NotSupportedException ex) when(ex.Message.StartsWith("Not supported plugin '",StringComparison.Ordinal)){return Results.BadRequest(new ApiErrorDto(Aurora.Modules.Routing.NovaConnectionErrors.UnsupportedPlugin(ex)));}
        catch(Npgsql.PostgresException ex) when(ex.SqlState=="23514"){return Results.BadRequest(new ApiErrorDto("Nova sign-in requires the userï¿½s default company and an assigned database."));}
        catch(Npgsql.PostgresException ex) when(ex.SqlState=="23503"){return Results.BadRequest(new ApiErrorDto("The referenced record is no longer available."));}
        catch(Npgsql.PostgresException ex) when(ex.SqlState=="23505"){return Results.BadRequest(new ApiErrorDto("That name, email, or Nova user mapping is already in use."));}
        catch(System.Security.Cryptography.CryptographicException){return Results.BadRequest(new ApiErrorDto("Re-enter the Nova password to replace the saved credential."));}
    }
}
