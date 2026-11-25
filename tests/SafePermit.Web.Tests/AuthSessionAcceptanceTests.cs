using System.Net;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SafePermit.Data.ReferenceData;

namespace SafePermit.Web.Tests;

[Collection("app")]
public sealed class AuthSessionAcceptanceTests(AppFixture app)
{
    [Fact]
    public async Task A_correctly_signed_but_expired_session_is_refused_without_renewing_it()
    {
        var user = await app.CreateUserAsync($"expired-session-{Guid.NewGuid():N}@example.test", RoleKeys.Worker);
        using var signedIn = app.NewClient();
        var login = await signedIn.LoginAsync(user.Email!);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var cookie = login.Headers.GetValues("Set-Cookie").Single(value => value.StartsWith("safepermit.auth="));
        var encoded = cookie.Split(';')[0]["safepermit.auth=".Length..];
        var options = app.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(IdentityConstants.ApplicationScheme);
        var ticket = options.TicketDataFormat.Unprotect(encoded);
        Assert.NotNull(ticket);
        // Use the harness's genuine ticket protector; no application clock, key or configuration changes.
        ticket.Properties.IssuedUtc = DateTimeOffset.UtcNow.AddHours(-9);
        ticket.Properties.ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(-1);
        var expired = options.TicketDataFormat.Protect(ticket);
        using var client = app.NewClient();
        client.DefaultRequestHeaders.Add("Cookie", "safepermit.auth=" + expired);
        foreach (var route in new[] { "/api/auth/me", "/api/auth/workspace/worker", "/api/permits" })
        {
            var response = await client.GetAsync(route);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Null(response.Headers.Location);
            Assert.False(response.Headers.TryGetValues("Set-Cookie", out var cookies) && cookies.Any(value => value.StartsWith("safepermit.auth=") && !value.Contains("expires=Thu, 01 Jan 1970")));
        }
        Assert.Equal(HttpStatusCode.OK, (await signedIn.GetAsync("/api/auth/me")).StatusCode);
    }
}
