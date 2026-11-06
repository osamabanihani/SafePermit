using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.AspNetCore.RateLimiting;
using SafePermit.Data;
using SafePermit.Data.Entities;
using SafePermit.Data.ReferenceData;

namespace SafePermit.Web.Security;

public static class AuthSetup
{
    public const string LoginRateLimit = "login";

    public static IServiceCollection AddSafePermitAuth(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        // Identity (users + password hashes + lockout) on the existing tables. Roles are not Identity roles: grants live in user_roles / membership_roles.
        services.AddIdentityCore<User>(options =>
        {
            options.User.RequireUniqueEmail = true;
            options.Password.RequiredLength = 8;
            options.Password.RequireUppercase = true;
            options.Password.RequireDigit = true;
            options.Password.RequireLowercase = false;
            options.Password.RequireNonAlphanumeric = false;
            options.Lockout.AllowedForNewUsers = true;
            options.Lockout.MaxFailedAccessAttempts = configuration.GetValue("Auth:MaxFailedAccessAttempts", 5);
            options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(configuration.GetValue("Auth:LockoutMinutes", 15));
        })
        .AddPasswordValidator<MaxLengthPasswordValidator>()
        .AddSignInManager();
        services.AddScoped<IUserStore<User>, UserOnlyStore<User, SafePermitDbContext, string, AspNetUserClaim, AspNetUserLogin, AspNetUserToken>>();

        services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies(options => { });
        services.ConfigureApplicationCookie(options =>
        {
            options.Cookie.Name = "safepermit.auth";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Lax;
            // Development may run over plain loopback HTTP; everything else needs HTTPS.
            options.Cookie.SecurePolicy = environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
            options.ExpireTimeSpan = TimeSpan.FromHours(8);
            options.SlidingExpiration = true;
            options.LoginPath = "/auth/login/";
            // The API answers with status codes; only page navigations redirect.
            options.Events.OnRedirectToLogin = context => Respond(context.Response, context.Request, StatusCodes.Status401Unauthorized, () => context.Response.Redirect(context.RedirectUri));
            options.Events.OnRedirectToAccessDenied = context => Respond(context.Response, context.Request, StatusCodes.Status403Forbidden, () => context.Response.Redirect(context.RedirectUri));
        });

        services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-CSRF-TOKEN";
            options.Cookie.Name = "safepermit.csrf";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
        });

        services.AddScoped<AccessContext>();
        services.AddScoped<IAuthorizationHandler, AccessHandler>();
        services.AddScoped<ReferenceDataSeeder>();
        services.AddScoped<AuditWriter>();
        services.AddAuthorizationBuilder()
            .AddPolicy(Policies.SignedIn, p => p.AddRequirements(new AccessRequirement([], allowPasswordChangePending: true)))
            .AddPolicy(Policies.Worker, p => p.AddRequirements(new AccessRequirement([RoleKeys.Worker])))
            .AddPolicy(Policies.Supervisor, p => p.AddRequirements(new AccessRequirement([RoleKeys.Supervisor])))
            .AddPolicy(Policies.SafetyOfficer, p => p.AddRequirements(new AccessRequirement([RoleKeys.SafetyOfficer])))
            // Admin is company-wide only: a grant limited to one site never makes someone an Admin.
            .AddPolicy(Policies.Admin, p => p.AddRequirements(new AccessRequirement([RoleKeys.Admin, RoleKeys.SystemAdmin], companyWideOnly: true)));

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            var permits = configuration.GetValue("Auth:LoginRateLimitPerMinute", 10);
            options.AddPolicy(LoginRateLimit, httpContext => RateLimitPartition.GetFixedWindowLimiter(
                httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        });
        return services;
    }

    private static Task Respond(HttpResponse response, HttpRequest request, int status, Action redirect)
    {
        if (request.Path.StartsWithSegments("/api")) response.StatusCode = status; else redirect();
        return Task.CompletedTask;
    }
}

/// <summary>Passwords are 8 to 128 characters (Identity enforces the minimum, uppercase and digit).</summary>
public sealed class MaxLengthPasswordValidator : IPasswordValidator<User>
{
    public Task<IdentityResult> ValidateAsync(UserManager<User> manager, User user, string? password) =>
        Task.FromResult(password is { Length: > 128 }
            ? IdentityResult.Failed(new IdentityError { Code = "PasswordTooLong", Description = "The password must be at most 128 characters." })
            : IdentityResult.Success);
}

/// <summary>Writes audit_logs rows. Never receives a password, hash or token.</summary>
public sealed class AuditWriter(SafePermitDbContext db, IHttpContextAccessor accessor)
{
    public void Add(string action, string? actorUserId, string entityType, string entityId, string? newValues = null)
    {
        var http = accessor.HttpContext;
        db.AuditLogs.Add(new AuditLog
        {
            Action = action,
            ActorUserId = actorUserId,
            EntityType = entityType,
            EntityId = entityId,
            NewValues = newValues,
            IpAddress = http?.Connection.RemoteIpAddress?.ToString(),
            UserAgent = http?.Request.Headers.UserAgent.ToString() is { Length: > 0 } ua ? ua[..Math.Min(ua.Length, 500)] : null,
            RequestId = http?.TraceIdentifier is { Length: > 0 } id ? id[..Math.Min(id.Length, 64)] : null,
        });
    }
}
