// The static site is served from wwwroot. /api/auth/* provides server-side sign-in and workspace access (phase 3); the permit and
// commercial data APIs arrive in later phases (see docs/MVC-MIGRATION-PLAN.ar.md).
using Microsoft.EntityFrameworkCore;
using SafePermit.Data;
using SafePermit.Web.Cli;
using SafePermit.Web.Security;

var builder = WebApplication.CreateBuilder(args);

// The connection string comes from configuration only: `dotnet user-secrets set "ConnectionStrings:SafePermit" "<value>"` in
// development, an environment variable or secret store in production. It is never committed. Without it the site still runs and /api returns 503.
var connectionString = builder.Configuration.GetConnectionString("SafePermit");
var databaseConfigured = !string.IsNullOrWhiteSpace(connectionString);
if (databaseConfigured)
{
    builder.Services.AddDbContext<SafePermitDbContext>(options =>
        options.UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure()));
}
builder.Services.AddHttpContextAccessor();
builder.Services.AddControllersWithViews();
builder.Services.AddSafePermitAuth(builder.Configuration, builder.Environment);

var app = builder.Build();

if (InstallerCommands.IsInstallerRun(args))
{
    return await InstallerCommands.RunAsync(app.Services, args);
}

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
    app.UseHttpsRedirection();
}

// Auth:Mode=server makes the server the authority for the workspaces (pages are only served to the right signed-in role) and tells the
// pages so. Server is the default since phase 5; "local" (Auth:Mode=local) only serves the legacy browser-test harness and is removed with it in phase 6.
if (WorkspacePages.ServerMode(builder.Configuration))
{
    if (databaseConfigured)
    {
        app.UseAuthModeCookie();
        app.UseWorkspacePageGuard();
    }
    else
    {
        // Fail closed: server mode without a database must not publish the workspaces.
        app.UseWhen(c => WorkspacePages.WorkspaceOf(c.Request.Path) is not null, branch => branch.Run(async c =>
        {
            c.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await c.Response.WriteAsync("Database not configured");
        }));
    }
}

// /admin/active-permits -> redirects to /admin/active-permits/ and serves index.html (the site uses relative links).
app.UseDefaultFiles();
app.UseStaticFiles();

if (!databaseConfigured)
{
    app.Use(async (context, next) =>
    {
        if (context.Request.Path.StartsWithSegments("/api") && !context.Request.Path.StartsWithSegments("/api/health"))
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await context.Response.WriteAsJsonAsync(new { code = "DATABASE_NOT_CONFIGURED" });
            return;
        }
        await next();
    });
}

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/healthz", () => Results.Ok(new { status = "ok" }));

// Database readiness only; never returns connection details or exception text.
app.MapGet("/healthz/db", async (IServiceProvider services, CancellationToken cancel) =>
{
    var db = services.GetService<SafePermitDbContext>();
    if (db is null) return Results.Json(new { status = "not-configured" }, statusCode: StatusCodes.Status503ServiceUnavailable);
    var reachable = await db.Database.CanConnectAsync(cancel);
    return Results.Json(new { status = reachable ? "ok" : "unreachable" }, statusCode: reachable ? 200 : StatusCodes.Status503ServiceUnavailable);
});

app.MapControllers();

app.Run();
return 0;

// Needed by WebApplicationFactory in the integration tests.
public partial class Program;
