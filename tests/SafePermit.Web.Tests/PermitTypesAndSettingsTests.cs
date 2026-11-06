using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SafePermit.Data;
using SafePermit.Data.ReferenceData;

namespace SafePermit.Web.Tests;

[Collection("app")]
public sealed class PermitTypesApiTests(AppFixture app)
{
    private static string Email(string tag) => $"{tag}-{Guid.NewGuid().ToString("N")[..8]}@example.test";
    private static string Code() => ("T" + Guid.NewGuid().ToString("N")[..7]).ToUpperInvariant();
    private static async Task<JsonElement> Json(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    private async Task<HttpClient> SignedInAsync(string role)
    {
        var user = await app.CreateUserAsync(Email("types-" + role.ToLowerInvariant()), role);
        var client = app.NewClient();
        await client.LoginAsync(user.Email!);
        return client;
    }

    [Fact]
    public async Task Everyone_with_a_role_reads_but_only_a_settings_admin_changes()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.NewClient().GetAsync("/api/permit-types")).StatusCode);
        var body = new { name = "Denied Type", code = Code(), validityHours = 8, description = "Should never be created." };
        foreach (var role in new[] { RoleKeys.Worker, RoleKeys.Supervisor, RoleKeys.SafetyOfficer })
        {
            var client = await SignedInAsync(role);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/permit-types")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostJsonAsync("/api/permit-types", body)).StatusCode);
        }
    }

    [Fact]
    public async Task An_admin_creates_edits_and_deactivates_types_with_the_page_rules()
    {
        var admin = await SignedInAsync(RoleKeys.Admin);
        var code = Code();
        var created = await admin.PostJsonAsync("/api/permit-types", new { name = "Pressure Test", code = code.ToLowerInvariant(), controlLevel = "HIGH", validityHours = 24, description = "Hydrostatic and pneumatic pressure testing." });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var type = await Json(created);
        Assert.Equal(code, type.GetProperty("code").GetString());
        Assert.Equal("HIGH", type.GetProperty("controlLevel").GetString());
        Assert.Equal(24, type.GetProperty("validityHours").GetInt32());
        Assert.Equal("Required", type.GetProperty("safetyReview").GetString());
        Assert.True(type.GetProperty("checklistRequired").GetBoolean());
        Assert.True(type.GetProperty("riskAssessmentRequired").GetBoolean());
        var id = type.GetProperty("id").GetString()!;

        Assert.Equal("PERMIT_TYPE_CODE_IN_USE", await (await admin.PostJsonAsync("/api/permit-types", new { name = "Another", code = code, validityHours = 8, description = "A different description." })).ErrorCodeAsync());
        foreach (var bad in new object[]
        {
            new { name = "Ab", code = Code(), validityHours = 8, description = "Valid description here." },
            new { name = "Bad Hours", code = Code(), validityHours = 6, description = "Valid description here." },
            new { name = "Bad Level", code = Code(), controlLevel = "EXTREME", validityHours = 8, description = "Valid description here." },
            new { name = "Short Text", code = Code(), validityHours = 8, description = "short" },
            new { name = "Bad Status", code = Code(), status = "PAUSED", validityHours = 8, description = "Valid description here." },
        })
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostJsonAsync("/api/permit-types", bad)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostWithoutTokenAsync("/api/permit-types", new { name = "No Token", code = Code(), validityHours = 8, description = "Valid description here." })).StatusCode);

        var edited = await admin.PutJsonAsync($"/api/permit-types/{id}", new { name = "Pressure Testing", code = code, controlLevel = "STANDARD", validityHours = 4, description = "Hydrostatic and pneumatic pressure testing." });
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        Assert.Equal("STANDARD", (await Json(edited)).GetProperty("controlLevel").GetString());
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SafePermitDbContext>();
            var stored = await db.PermitTypes.SingleAsync(t => t.Id == id);
            Assert.Equal(4, stored.DefaultValidityHours);
            Assert.True(stored.MaxValidityHours >= stored.DefaultValidityHours);
            Assert.True(await db.AuditLogs.AnyAsync(l => l.Action == "PERMIT_TYPE_CREATED" && l.EntityId == id));
        }

        Assert.Equal(HttpStatusCode.OK, (await admin.PutJsonAsync($"/api/permit-types/{id}/status", new { status = "INACTIVE" })).StatusCode);
        var worker = await SignedInAsync(RoleKeys.Worker);
        Assert.DoesNotContain((await Json(await worker.GetAsync("/api/permit-types?includeInactive=true"))).EnumerateArray(), t => t.GetProperty("id").GetString() == id);
        Assert.Contains((await Json(await admin.GetAsync("/api/permit-types?includeInactive=true"))).EnumerateArray(), t => t.GetProperty("id").GetString() == id && t.GetProperty("status").GetString() == "INACTIVE");
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutJsonAsync("/api/permit-types/no-such", new { name = "Valid Name", code = Code(), validityHours = 8, description = "Valid description here." })).StatusCode);
    }

    [Fact]
    public async Task The_standard_types_are_reference_data_inserted_once_and_only_by_the_installer_command()
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SafePermitDbContext>();
        var organization = await scope.ServiceProvider.GetRequiredService<Web.Security.OrganizationProvider>().GetOrCreateAsync();
        var first = await StandardPermitTypes.SeedAsync(db, organization.Id);
        var second = await StandardPermitTypes.SeedAsync(db, organization.Id);
        Assert.True(first <= 6);
        Assert.Equal(0, second);
        foreach (var d in StandardPermitTypes.All)
            Assert.True(await db.PermitTypes.AnyAsync(t => t.OrganizationId == organization.Id && t.Code == d.Code && t.DefaultValidityHours == d.ValidityHours));
    }
}

[Collection("app")]
public sealed class SettingsApiTests(AppFixture app)
{
    private static string Email(string tag) => $"{tag}-{Guid.NewGuid().ToString("N")[..8]}@example.test";
    private static async Task<JsonElement> Json(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    private async Task<HttpClient> SignedInAsync(string role)
    {
        var user = await app.CreateUserAsync(Email("settings-" + role.ToLowerInvariant()), role);
        var client = app.NewClient();
        await client.LoginAsync(user.Email!);
        return client;
    }

    private static object Valid(int defaultHours = 8, int maximum = 24, int alert = 30, bool expiry = true, int? version = null, string email = "support@example.test") =>
        new { supportEmail = email, defaultPermitValidity = defaultHours, maximumPermitDuration = maximum, notifications = new { reviewAssignment = true, returnedRejected = false, finalApproval = true, permitExpiry = expiry, expiryAlertMinutes = alert }, version };

    [Fact]
    public async Task Defaults_are_returned_until_saved_and_the_fixed_rules_are_always_on()
    {
        var worker = await SignedInAsync(RoleKeys.Worker);
        var view = await Json(await worker.GetAsync("/api/settings"));
        foreach (var fixedRule in new[] { "autoExpirePermits", "requireDecisionConfirmation", "requireActivationConfirmation", "requireClosureComment" })
            Assert.True(view.GetProperty(fixedRule).GetBoolean(), fixedRule);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.NewClient().GetAsync("/api/settings")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await worker.PutJsonAsync("/api/settings", Valid())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await worker.PostJsonAsync("/api/settings/reset")).StatusCode);
    }

    [Fact]
    public async Task An_admin_saves_validates_versions_and_resets_the_settings()
    {
        var admin = await SignedInAsync(RoleKeys.Admin);
        var saved = await Json(await admin.PutJsonAsync("/api/settings", Valid(defaultHours: 12, maximum: 48, alert: 60)));
        Assert.Equal(12, saved.GetProperty("defaultPermitValidity").GetInt32());
        Assert.Equal(48, saved.GetProperty("maximumPermitDuration").GetInt32());
        Assert.False(saved.GetProperty("isDefault").GetBoolean());
        Assert.False(saved.GetProperty("notifications").GetProperty("returnedRejected").GetBoolean());
        Assert.True(saved.GetProperty("notifications").GetProperty("reviewAssignment").GetBoolean());
        Assert.Equal(60, saved.GetProperty("notifications").GetProperty("expiryAlertMinutes").GetInt32());
        Assert.Equal("support@example.test", saved.GetProperty("supportEmail").GetString());
        var version = saved.GetProperty("version").GetInt32();

        // a stale version is a conflict, the right one saves and increments
        Assert.Equal("CONCURRENT_UPDATE", await (await admin.PutJsonAsync("/api/settings", Valid(version: version + 5))).ErrorCodeAsync());
        var again = await Json(await admin.PutJsonAsync("/api/settings", Valid(defaultHours: 4, maximum: 8, version: version)));
        Assert.Equal(version + 1, again.GetProperty("version").GetInt32());

        Assert.Equal("DEFAULT_ABOVE_MAXIMUM", await (await admin.PutJsonAsync("/api/settings", Valid(defaultHours: 24, maximum: 12))).ErrorCodeAsync());
        Assert.Equal("INVALID_DEFAULT", await (await admin.PutJsonAsync("/api/settings", Valid(defaultHours: 6))).ErrorCodeAsync());
        Assert.Equal("INVALID_MAXIMUM", await (await admin.PutJsonAsync("/api/settings", Valid(maximum: 36))).ErrorCodeAsync());
        Assert.Equal("INVALID_ALERT", await (await admin.PutJsonAsync("/api/settings", Valid(alert: 45))).ErrorCodeAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutJsonAsync("/api/settings", Valid(email: "not-an-email"))).StatusCode);

        var worker = await SignedInAsync(RoleKeys.Worker);
        Assert.Equal(4, (await Json(await worker.GetAsync("/api/settings"))).GetProperty("defaultPermitValidity").GetInt32());

        var reset = await Json(await admin.PostJsonAsync("/api/settings/reset"));
        Assert.True(reset.GetProperty("isDefault").GetBoolean());
        Assert.Equal(8, reset.GetProperty("defaultPermitValidity").GetInt32());
        Assert.Equal(24, reset.GetProperty("maximumPermitDuration").GetInt32());
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SafePermitDbContext>();
        Assert.True(await db.AuditLogs.AnyAsync(l => l.Action == "SETTINGS_RESET"));
    }
}
