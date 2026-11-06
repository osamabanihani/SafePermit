using Microsoft.AspNetCore.Hosting;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SafePermit.Data;
using SafePermit.Data.Entities;
using SafePermit.Data.ReferenceData;

namespace SafePermit.Web.Tests;

/// <summary>
/// Boots the real web app against a THROWAWAY SQL Server database named SafePermit_Test_xxxxxxxx (created from the real migrations,
/// dropped at the end; only a database with that prefix can be dropped). Never touches SafePermit_Dev. All users are synthetic.
/// </summary>
public class AppFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string StrongPassword = "Test-Pass-1234";
    private readonly string _database = "SafePermit_Test_" + Guid.NewGuid().ToString("N")[..8];
    private readonly string _connection;

    public AppFixture()
    {
        var server = Environment.GetEnvironmentVariable("SAFEPERMIT_TEST_SERVER") ?? "localhost";
        _connection = $"Server={server};Database={_database};Integrated Security=True;TrustServerCertificate=True";
    }

    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:SafePermit", _connection);
        builder.UseSetting("Auth:LoginRateLimitPerMinute", "100000");
        builder.UseSetting("Auth:Mode", "server");
    }

    public async Task InitializeAsync()
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SafePermitDbContext>();
        await db.Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<ReferenceDataSeeder>().SeedAsync();
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        if (_database.StartsWith("SafePermit_Test_", StringComparison.Ordinal))
        {
            using var scope = Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<SafePermitDbContext>().Database.EnsureDeletedAsync();
        }
    }

    public async Task<User> CreateUserAsync(string email, string? roleKey = null, string status = "ACTIVE", bool mustChangePassword = false, string password = StrongPassword)
    {
        using var scope = Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<User>>();
        var db = scope.ServiceProvider.GetRequiredService<SafePermitDbContext>();
        var user = new User { UserName = email, Email = email, FullName = "Test " + email.Split('@')[0], Status = status, MustChangePassword = mustChangePassword, LockoutEnabled = true, EmailConfirmed = true };
        var result = await users.CreateAsync(user, password);
        Assert.True(result.Succeeded, string.Join(";", result.Errors.Select(e => e.Description)));
        if (roleKey is not null)
        {
            var role = await db.Roles.SingleAsync(r => r.Key == roleKey);
            db.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = role.Id });
            await db.SaveChangesAsync();
        }
        return user;
    }

    /// <summary>Gives the user a role through an organization membership, optionally limited to one site.</summary>
    public async Task GrantThroughMembershipAsync(User user, string roleKey, bool siteActive = true, bool scopeToSite = true, string membershipStatus = "ACTIVE")
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SafePermitDbContext>();
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var org = new Organization { LegalName = "Test Org " + suffix, DisplayName = "Test Org", Slug = "test-" + suffix };
        var site = new Site { OrganizationId = org.Id, Code = "S" + suffix, Name = "Test Site", Status = siteActive ? "ACTIVE" : "INACTIVE" };
        var membership = new OrganizationMembership { OrganizationId = org.Id, UserId = user.Id, Status = membershipStatus };
        var role = await db.Roles.SingleAsync(r => r.Key == roleKey);
        db.AddRange(org, site, membership);
        await db.SaveChangesAsync();
        db.MembershipRoles.Add(new MembershipRole { MembershipId = membership.Id, RoleId = role.Id, SiteId = scopeToSite ? site.Id : null });
        await db.SaveChangesAsync();
    }

    public async Task<string> CreateSiteAsync(bool active = true)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SafePermitDbContext>();
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var org = await db.Organizations.FirstOrDefaultAsync() ?? new Organization { LegalName = "Test Org", DisplayName = "Test Org", Slug = "test-" + suffix };
        if (db.Entry(org).State == EntityState.Detached) db.Organizations.Add(org);
        var site = new Site { OrganizationId = org.Id, Code = "S" + suffix, Name = "Site " + suffix, Status = active ? "ACTIVE" : "INACTIVE" };
        db.Sites.Add(site);
        await db.SaveChangesAsync();
        return site.Id;
    }

    public async Task SetStatusAsync(string userId, string status)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SafePermitDbContext>();
        await db.Users.Where(u => u.Id == userId).ExecuteUpdateAsync(s => s.SetProperty(u => u.Status, status));
    }

    public HttpClient NewClient() => CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
}

/// <summary>Minimal client that behaves like the future browser code: fetch a CSRF token, then send it in the header.</summary>
public static class ClientExtensions
{
    public static async Task<HttpResponseMessage> PostJsonAsync(this HttpClient client, string path, object? body = null)
    {
        var csrf = await client.GetFromJsonAsync<JsonElement>("/api/auth/csrf");
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body ?? new { }) };
        request.Headers.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        return await client.SendAsync(request);
    }

    public static Task<HttpResponseMessage> PostWithoutTokenAsync(this HttpClient client, string path, object body) =>
        client.PostAsJsonAsync(path, body);

    public static async Task<HttpResponseMessage> LoginAsync(this HttpClient client, string email, string password = AppFixture.StrongPassword, bool rememberMe = false) =>
        await client.PostJsonAsync("/api/auth/login", new { email, password, rememberMe });

    public static async Task<string> ErrorCodeAsync(this HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString()!;
}

[CollectionDefinition("app")]
public sealed class AppCollection : ICollectionFixture<AppFixture>;

/// <summary>A second throwaway database that no other test touches, for checks that need an empty installation.</summary>
public sealed class EmptyDatabaseFixture : AppFixture;
