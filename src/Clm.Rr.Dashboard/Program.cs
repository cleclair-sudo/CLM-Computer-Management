using System.Security.Claims;
using System.Threading.RateLimiting;
using Clm.Rr.Dashboard;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;

var builder = WebApplication.CreateBuilder(args);
if (string.IsNullOrWhiteSpace(builder.Configuration["urls"]))
{
    builder.WebHost.UseUrls("http://127.0.0.1:5080");
}

var dataPath = Environment.GetEnvironmentVariable("CLMRR_DATA_DIR");
if (string.IsNullOrWhiteSpace(dataPath))
{
    var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    if (string.IsNullOrWhiteSpace(localData))
    {
        throw new InvalidOperationException("Set CLMRR_DATA_DIR to a private writable directory.");
    }

    dataPath = Path.Combine(localData, "CLM-RR");
}

dataPath = Path.GetFullPath(dataPath);
Directory.CreateDirectory(dataPath);
if (!OperatingSystem.IsWindows())
{
    File.SetUnixFileMode(dataPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
}

builder.Services.AddSingleton(new DashboardStore(dataPath));
builder.Services.AddSingleton<AgentStatus>();
builder.Services.AddHostedService<PrintClosingWorker>();
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataPath, "keys")));
builder.Services.AddRazorPages(options =>
{
    options.Conventions.AuthorizeFolder("/");
    options.Conventions.AllowAnonymousToPage("/Login");
    options.Conventions.AllowAnonymousToPage("/Error");
    options.Conventions.AllowAnonymousToPage("/About");
    options.Conventions.AuthorizePage("/Setup", "Admin");
    options.Conventions.AuthorizePage("/Rooms", "Admin");
    options.Conventions.AuthorizePage("/Reports", "Admin");
    options.Conventions.AuthorizePage("/AgentSetup", "Admin");
    options.Conventions.AuthorizePage("/StaffAccounts", "Admin");
});
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/Login";
        options.AccessDeniedPath = "/Login";
        options.Cookie.Name = "CLMRR.Staff";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
        options.Events.OnValidatePrincipal = context =>
        {
            var store = context.HttpContext.RequestServices.GetRequiredService<DashboardStore>();
            var stamp = context.Principal?.FindFirstValue("security_stamp");
            var username = context.Principal?.Identity?.Name;
            var role = context.Principal?.FindFirstValue(ClaimTypes.Role);
            if (username is null || role is null || stamp is null || stamp != store.GetStaffStamp(username, role))
            {
                context.RejectPrincipal();
            }

            return Task.CompletedTask;
        };
    });
builder.Services.AddAuthorization(options =>
    options.AddPolicy("Admin", policy => policy.RequireRole("Admin")));
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = 1;
});
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
    {
        var address = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var login = HttpMethods.IsPost(context.Request.Method)
            && (context.Request.Path.StartsWithSegments("/Login", StringComparison.OrdinalIgnoreCase)
                || context.Request.Path.Equals("/api/workstations/patron/staff-login", StringComparison.OrdinalIgnoreCase));
        var key = $"{address}:{(login ? "login" : "other")}";
        return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = login ? 5 : 120,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        });
    });
});

var app = builder.Build();

app.UseForwardedHeaders();
app.UseExceptionHandler("/Error");
app.Use(async (context, next) =>
{
    if (!context.Request.IsHttps && !NetworkAddress.IsLocal(context.Connection.RemoteIpAddress))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsync("HTTPS is required for connections from other computers.");
        return;
    }

    if (!context.Request.IsHttps && !NetworkAddress.IsLocalHost(context.Request.Host.Host))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsync("Use localhost or 127.0.0.1 for local HTTP access.");
        return;
    }

    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers.XFrameOptions = "DENY";
    context.Response.Headers.ContentSecurityPolicy =
        "default-src 'self'; style-src 'self'; form-action 'self'; frame-ancestors 'none'; base-uri 'self'";
    context.Response.Headers.CacheControl = "no-store";
    await next();
});
app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.Use(async (context, next) =>
{
    if (context.User.Identity?.IsAuthenticated == true
        && context.User.HasClaim("change_required", "true")
        && !context.Request.Path.StartsWithSegments("/ChangePassword")
        && !context.Request.Path.StartsWithSegments("/Logout"))
    {
        context.Response.Redirect("/ChangePassword");
        return;
    }

    await next();
});
app.MapPatronEndpoints();
app.MapRazorPages();
app.MapPost("/api/workstations/heartbeat", (HttpContext context, DashboardStore store, AgentStatus status) =>
{
    if (!context.Request.IsHttps)
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    var authorization = context.Request.Headers.Authorization.ToString();
    var idText = context.Request.Headers["X-Workstation-Id"].ToString();
    const string prefix = "Bearer ";
    if (!Guid.TryParse(idText, out var id)
        || !authorization.StartsWith(prefix, StringComparison.Ordinal))
    {
        return Results.Unauthorized();
    }

    var hash = store.AuthenticateAgent(id, authorization[prefix.Length..]);
    if (hash is null)
    {
        return Results.Unauthorized();
    }

    status.Seen(id, hash);
    return Results.NoContent();
}).AllowAnonymous();

app.Run();
