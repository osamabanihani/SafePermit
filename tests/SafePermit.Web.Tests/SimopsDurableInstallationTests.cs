using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using SafePermit.Data;
using SafePermit.Data.ReferenceData;
using SafePermit.Web.Permits;

namespace SafePermit.Web.Tests;

/// <summary>Installation of the durable SIMOPS advisory migration on its own disposable database, and the behavior of the application without it.</summary>
[Collection("disposable-database")]
public sealed class SimopsDurableInstallationTests
{
    [Fact]
    public async Task Durable_capability_is_installed_by_its_migration_and_missing_infrastructure_disables_only_it_on_a_disposable_database()
    {
        await using var fresh = new AppFixture(); await fresh.InitializeAsync();
        try
        {
            var officer = await fresh.CreateUserAsync("missing@durable.test", RoleKeys.SafetyOfficer);
            using var client = fresh.NewClient(); await client.LoginAsync(officer.Email!);
            using var scope = fresh.Services.CreateScope(); var db = scope.ServiceProvider.GetRequiredService<SafePermitDbContext>();
            var migrator = db.GetService<IMigrator>();
            var latest = (await db.Database.GetAppliedMigrationsAsync()).Last();
            Assert.EndsWith(SimopsAdvisoryInfrastructure.MigrationSuffix, latest);
            Assert.True((await scope.ServiceProvider.GetRequiredService<SimopsAdvisoryInfrastructure>().ReadAsync(default)).Available);

            await migrator.MigrateAsync("20261106203634_AddEmailOutbox");                                  // the six LEGACY migrations only (this disposable database)
            using var old = fresh.Services.CreateScope();
            var infra = await old.ServiceProvider.GetRequiredService<SimopsAdvisoryInfrastructure>().ReadAsync(default);
            Assert.False(infra.Available); Assert.Contains(infra.Missing, m => m.StartsWith("MIGRATION:")); Assert.Contains("TABLE:dbo.simops_advisory_notices", infra.Missing);
            var processor = old.ServiceProvider.GetRequiredService<SimopsAdvisoryProcessor>();
            Assert.Equal(SimopsRunOutcome.SchemaMissing, (await processor.RunOnceAsync("w", default)).Outcome);   // no exception, no write
            Assert.Equal("SCHEMA_MISSING", (await processor.StatusAsync(default)).Code);
            var list = await client.GetAsync("/api/safety/simops/notices");
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            var body = await list.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("SCHEMA_MISSING", body.GetProperty("status").GetProperty("code").GetString()); Assert.False(body.GetProperty("status").GetProperty("durable").GetBoolean());
            Assert.Empty(body.GetProperty("notices").EnumerateArray());                                      // no claim of durable operation
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.PostJsonAsync("/api/safety/simops/notices/read-all", new { })).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/safety/simops/advisory")).StatusCode);          // the on-demand advisory and the LEGACY workflow keep working
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/permits")).StatusCode);

            await migrator.MigrateAsync();                                                                  // installing it again on the disposable database
            using var installed = fresh.Services.CreateScope();
            Assert.True((await installed.ServiceProvider.GetRequiredService<SimopsAdvisoryInfrastructure>().ReadAsync(default)).Available);
            Assert.Equal("NOT_ACTIVATED", (await installed.ServiceProvider.GetRequiredService<SimopsAdvisoryProcessor>().StatusAsync(default)).Code);
        }
        finally { await ((IAsyncLifetime)fresh).DisposeAsync(); }
    }
}
