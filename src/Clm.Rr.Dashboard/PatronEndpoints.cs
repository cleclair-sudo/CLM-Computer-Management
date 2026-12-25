using Clm.Rr.Core;
using Microsoft.AspNetCore.Http.Features;

namespace Clm.Rr.Dashboard;

internal static class PatronEndpoints
{
    private const string Prefix = "/api/workstations/patron";
    private const string WorkstationKey = "PatronWorkstationId";

    public static void MapPatronEndpoints(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            if (!context.Request.Path.StartsWithSegments(Prefix, StringComparison.OrdinalIgnoreCase))
            {
                await next();
                return;
            }

            if (!context.Request.IsHttps)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            var authorization = context.Request.Headers.Authorization.ToString();
            var idText = context.Request.Headers["X-Workstation-Id"].ToString();
            const string bearer = "Bearer ";
            if (!Guid.TryParse(idText, out var workstationId)
                || !authorization.StartsWith(bearer, StringComparison.Ordinal)
                || context.RequestServices.GetRequiredService<DashboardStore>()
                    .AuthenticateAgent(workstationId, authorization[bearer.Length..]) is null)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            var bodyLimit = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (bodyLimit is not null && !bodyLimit.IsReadOnly)
            {
                bodyLimit.MaxRequestBodySize = context.Request.Path.Equals(
                    $"{Prefix}/inventory", StringComparison.OrdinalIgnoreCase) ? 2 * 1024 * 1024 : 8192;
            }

            context.Items[WorkstationKey] = workstationId;
            await next();
        });

        var routes = app.MapGroup(Prefix).AllowAnonymous();
        routes.MapPost("/staff-login", (DashboardStore store, WorkstationStaffLogin request) =>
        {
            if (string.IsNullOrWhiteSpace(request.Username) || request.Username.Length > 100
                || request.Username.Any(char.IsControl) || string.IsNullOrEmpty(request.Password)
                || request.Password.Length > 1024)
            {
                return Results.Unauthorized();
            }

            var staff = store.Authenticate(request.Username.Trim(), request.Password);
            return staff is { Role: "Admin", ChangeRequired: false }
                ? Results.NoContent()
                : Results.Unauthorized();
        });
        foreach (var action in new[] { "quote", "reserve", "complete", "cancel" })
        {
            var operation = action;
            routes.MapPost($"/print/{action}", (HttpContext context, DashboardStore store, PrintBillingRequest request) =>
            {
                try
                {
                    return Results.Ok(store.GetPrintQuote(Workstation(context), request, operation));
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                {
                    return Results.Conflict(new { message = ex.Message });
                }
            });
        }
        routes.MapGet("/settings", (DashboardStore store) =>
            Results.Ok(new PatronSignInSettings(store.GetPatronSignInMode())));
        routes.MapGet("/cleanup", (HttpContext context, DashboardStore store) =>
        {
            var settings = store.GetPatronCleanup();
            if ((settings.Browsers?.Chrome == true || settings.Browsers?.Edge == true)
                && context.Request.Query["browserPolicies"] != "1")
            {
                return Results.Conflict(new { message = "Update this workstation agent before using preserved browser profiles." });
            }

            if (settings.AppBaseline?.Configured == true && context.Request.Query["appBaselines"] != "1")
            {
                return Results.Conflict(new { message = "Update this workstation agent before using application baselines." });
            }

            if (settings.AppBaseline?.Firefox == true && context.Request.Query["firefoxPasswordCleanup"] != "1")
            {
                return Results.Conflict(new { message = "Update this workstation agent before using Firefox cleanup." });
            }

            return Results.Ok(settings);
        });
        routes.MapGet("/blocklist", (DashboardStore store) =>
        {
            try
            {
                return Results.Ok(store.GetAppBlocklist());
            }
            catch (InvalidOperationException ex)
            {
                return Results.Conflict(new { message = ex.Message });
            }
        });
        routes.MapPost("/inventory", (HttpContext context, DashboardStore store, AppInventoryRequest request) =>
        {
            try
            {
                store.SetAppInventory(Workstation(context), request.Apps);
                return Results.NoContent();
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return Results.BadRequest(new { message = ex.Message });
            }
        });
        routes.MapPost("/reserve", (HttpContext context, DashboardStore store, PatronReservationRequest request) =>
        {
            if (request.RequestId == Guid.Empty || request.Username is null || request.Passcode is null
                || request.Username.Length > 64 || request.Username.Any(char.IsControl)
                || request.Passcode.Length > 6 || request.Passcode.Any(ch => ch < '0' || ch > '9'))
            {
                return Results.BadRequest();
            }

            try
            {
                var session = store.ReservePatronSession(Workstation(context), request.RequestId,
                    request.Username, request.Passcode);
                return Results.Ok(ToResult(session));
            }
            catch (InvalidOperationException)
            {
                return Results.Conflict(new { message = "The login is unavailable." });
            }
        });

        routes.MapPost("/start", (HttpContext context, DashboardStore store, PatronSessionRequest request) =>
        {
            if (request.SessionId == Guid.Empty)
            {
                return Results.BadRequest();
            }

            try
            {
                return Results.Ok(ToResult(store.StartPatronSession(Workstation(context), request.SessionId)));
            }
            catch (InvalidOperationException)
            {
                return Results.Conflict(new { message = "The session is unavailable." });
            }
        });

        routes.MapPost("/status", (HttpContext context, DashboardStore store, PatronSessionRequest request) =>
        {
            if (request.SessionId == Guid.Empty)
            {
                return Results.BadRequest();
            }

            try
            {
                return Results.Ok(ToResult(store.GetPatronSession(Workstation(context), request.SessionId)));
            }
            catch (InvalidOperationException)
            {
                return Results.NotFound();
            }
        });

        routes.MapPost("/current", (HttpContext context, DashboardStore store) =>
        {
            var session = store.GetCurrentPatronSession(Workstation(context));
            return session is null ? Results.NoContent() : Results.Ok(ToResult(session));
        });

        routes.MapPost("/finish", (HttpContext context, DashboardStore store, PatronSessionRequest request) =>
        {
            if (request.SessionId == Guid.Empty)
            {
                return Results.BadRequest();
            }

            try
            {
                store.FinishPatronSession(Workstation(context), request.SessionId);
                return Results.NoContent();
            }
            catch (InvalidOperationException)
            {
                return Results.Conflict(new { message = "The session is unavailable." });
            }
        });

        routes.MapPost("/cancel-unstarted", (HttpContext context, DashboardStore store, PatronSessionRequest request) =>
        {
            if (request.SessionId == Guid.Empty)
            {
                return Results.BadRequest();
            }

            try
            {
                store.CancelUnstartedPatronSession(Workstation(context), request.SessionId);
                return Results.NoContent();
            }
            catch (InvalidOperationException)
            {
                return Results.Conflict(new { message = "The session can no longer be cancelled." });
            }
        });
    }

    private static Guid Workstation(HttpContext context)
    {
        return (Guid)context.Items[WorkstationKey]!;
    }

    private static PatronSessionResult ToResult(PatronSession session)
    {
        return new PatronSessionResult(session.Id, session.Status.ToString().ToLowerInvariant(),
            DateTimeOffset.UtcNow, session.ExpiresAt, session.DisconnectRequested);
    }
}
