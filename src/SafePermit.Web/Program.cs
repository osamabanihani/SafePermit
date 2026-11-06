// The existing static site is served unchanged from wwwroot. Identity, controllers and the real data layer arrive in later phases
// (see docs/MVC-MIGRATION-PLAN.ar.md). Nothing here authenticates users or stores data yet.
using Microsoft.EntityFrameworkCore;
using SafePermit.Data;

var builder = WebApplication.CreateBuilder(args);

// The connection string comes from configuration only: `dotnet user-secrets set "ConnectionStrings:SafePermit" "<value>"` in
// development, an environment variable or secret store in production. It is never committed. Without it the site still runs.
var connectionString = builder.Configuration.GetConnectionString("SafePermit");
if (!string.IsNullOrWhiteSpace(connectionString))
{
    builder.Services.AddDbContext<SafePermitDbContext>(options =>
        options.UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure()));
}

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
    app.UseHttpsRedirection();
}

// /admin/active-permits -> redirects to /admin/active-permits/ and serves index.html (the site uses relative links).
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/healthz", () => Results.Ok(new { status = "ok" }));

// Database readiness only; never returns connection details or exception text.
app.MapGet("/healthz/db", async (IServiceProvider services, CancellationToken cancel) =>
{
    var db = services.GetService<SafePermitDbContext>();
    if (db is null) return Results.Json(new { status = "not-configured" }, statusCode: StatusCodes.Status503ServiceUnavailable);
    var reachable = await db.Database.CanConnectAsync(cancel);
    return Results.Json(new { status = reachable ? "ok" : "unreachable" }, statusCode: reachable ? 200 : StatusCodes.Status503ServiceUnavailable);
});

app.Run();
