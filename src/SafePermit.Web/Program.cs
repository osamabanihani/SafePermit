// Phase 1: the existing static site is served unchanged from wwwroot. Controllers, Identity and the database arrive in later phases
// (see docs/MVC-MIGRATION-PLAN.ar.md). Nothing here authenticates users or stores data yet.
var builder = WebApplication.CreateBuilder(args);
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

app.Run();
