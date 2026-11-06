using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SafePermit.Data;
using SafePermit.Data.Entities;
using SafePermit.Data.ReferenceData;
using SafePermit.Web.Security;

namespace SafePermit.Web.Controllers;

public sealed record CreateUserRequest(
    [Required, StringLength(160, MinimumLength = 2)] string FullName,
    [Required, EmailAddress, MaxLength(254)] string Email,
    [Required] string Role,
    string? SiteId);
public sealed record ChangeRoleRequest([Required] string Role, string? SiteId);
public sealed record SetStatusRequest([Required] string Status);
public sealed record UserView(string Id, string FullName, string Email, string Status, bool MustChangePassword, DateTime CreatedAt, DateTime? LastLoginAt, IReadOnlyList<RoleView> Roles);
public sealed record CreatedUserResponse(UserView User, string TemporaryPassword);

/// <summary>
/// Employee administration for the one company of this installation. The employee form never carries a company id: ownership of a
/// site-scoped role is derived from the site record. Exactly four roles are assignable; SYSTEM_ADMIN is created once by the installer.
/// A temporary password is shown once, in the response only, and is never stored or logged in clear.
/// </summary>
[ApiController]
[Route("api/admin/users")]
[AutoValidateAntiforgeryToken]
[Authorize(Policy = Policies.UserAdmin)]
public sealed class UsersController(UserManager<User> users, SafePermitDbContext db, AccessContext access, AuditWriter audit) : ControllerBase
{
    private static readonly string[] Assignable = [RoleKeys.Worker, RoleKeys.Supervisor, RoleKeys.SafetyOfficer, RoleKeys.Admin];

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? q, [FromQuery] string? role, [FromQuery] string? status, [FromQuery] int page = 1, CancellationToken cancel = default)
    {
        var query = db.Users.AsNoTracking().Where(u => u.DeletedAt == null);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim();
            query = query.Where(u => u.FullName.Contains(term) || u.Email!.Contains(term));
        }
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(u => u.Status == status);
        if (!string.IsNullOrWhiteSpace(role))
            query = query.Where(u => db.UserRoles.Any(ur => ur.UserId == u.Id && ur.Role.Key == role)
                || db.OrganizationMemberships.Any(m => m.UserId == u.Id && m.Status == "ACTIVE" && db.MembershipRoles.Any(mr => mr.MembershipId == m.Id && mr.Role.Key == role)));
        var total = await query.CountAsync(cancel);
        var rows = await query.OrderBy(u => u.FullName).ThenBy(u => u.Email).Skip((Math.Max(page, 1) - 1) * 50).Take(50).ToListAsync(cancel);
        var views = new List<UserView>();
        foreach (var user in rows) views.Add(await ViewAsync(user, cancel));
        return Ok(new { total, page = Math.Max(page, 1), pageSize = 50, items = views });
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateUserRequest request, CancellationToken cancel)
    {
        if (!ModelState.IsValid) return BadRequest(new ErrorResponse("INVALID_REQUEST", "A name, a valid email and a role are required."));
        if (!Assignable.Contains(request.Role)) return BadRequest(new ErrorResponse("ROLE_NOT_ASSIGNABLE", "Choose Worker, Supervisor, Safety Officer or Admin."));
        var email = request.Email.Trim();
        if (await users.FindByEmailAsync(email) is not null) return Conflict(new ErrorResponse("EMAIL_IN_USE", "An account with this email already exists."));
        Site? site = null;
        if (!string.IsNullOrWhiteSpace(request.SiteId))
        {
            if (request.Role == RoleKeys.Admin) return BadRequest(new ErrorResponse("ADMIN_NOT_SITE_SCOPED", "An Admin works for the whole company, not one site."));
            site = await db.Sites.SingleOrDefaultAsync(s => s.Id == request.SiteId && s.Status == "ACTIVE", cancel);
            if (site is null) return BadRequest(new ErrorResponse("SITE_NOT_AVAILABLE", "The selected site does not exist or is not active."));
        }
        var role = await db.Roles.SingleOrDefaultAsync(r => r.Key == request.Role, cancel);
        if (role is null) return StatusCode(StatusCodes.Status503ServiceUnavailable, new ErrorResponse("REFERENCE_DATA_MISSING", "Roles are not set up. Run the installer command --seed-reference-data."));
        var actorId = users.GetUserId(User)!;

        var password = GenerateTemporaryPassword();
        var user = new User { UserName = email, Email = email, FullName = request.FullName.Trim(), Status = "ACTIVE", MustChangePassword = true, LockoutEnabled = true };
        var strategy = db.Database.CreateExecutionStrategy();
        IdentityResult result = IdentityResult.Success;
        await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancel);
            result = await users.CreateAsync(user, password);
            if (!result.Succeeded) return;
            if (site is null) db.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = role.Id, GrantedById = actorId });
            else
            {
                var membership = await db.OrganizationMemberships.SingleOrDefaultAsync(m => m.UserId == user.Id && m.OrganizationId == site.OrganizationId, cancel)
                    ?? db.OrganizationMemberships.Add(new OrganizationMembership { UserId = user.Id, OrganizationId = site.OrganizationId }).Entity;
                db.MembershipRoles.Add(new MembershipRole { MembershipId = membership.Id, RoleId = role.Id, SiteId = site.Id, GrantedById = actorId });
            }
            audit.Add("USER_CREATED", actorId, "user", user.Id, $"{{\"role\":\"{request.Role}\"}}");
            await db.SaveChangesAsync(cancel);
            await transaction.CommitAsync(cancel);
        });
        if (!result.Succeeded) return BadRequest(new ErrorResponse("USER_REJECTED", string.Join(" ", result.Errors.Select(e => e.Description))));
        Response.Headers.CacheControl = "no-store";
        return Created($"/api/admin/users/{user.Id}", new CreatedUserResponse(await ViewAsync(user, cancel), password));
    }

    /// <summary>Replaces the account's company-wide product role. SYSTEM_ADMIN accounts and the caller's own account cannot be changed here.</summary>
    [HttpPut("{id}/role")]
    public async Task<IActionResult> ChangeRole(string id, [FromBody] ChangeRoleRequest request, CancellationToken cancel)
    {
        if (!ModelState.IsValid || !Assignable.Contains(request.Role)) return BadRequest(new ErrorResponse("ROLE_NOT_ASSIGNABLE", "Choose Worker, Supervisor, Safety Officer or Admin."));
        var guard = await GuardTargetAsync(id, cancel);
        if (guard.Error is not null) return guard.Error;
        var role = await db.Roles.SingleAsync(r => r.Key == request.Role, cancel);
        var actorId = users.GetUserId(User)!;
        var assignable = await db.Roles.Where(r => Assignable.Contains(r.Key)).Select(r => r.Id).ToListAsync(cancel);
        var old = await db.UserRoles.Where(ur => ur.UserId == id && assignable.Contains(ur.RoleId)).ToListAsync(cancel);
        db.UserRoles.RemoveRange(old);
        db.UserRoles.Add(new UserRole { UserId = id, RoleId = role.Id, GrantedById = actorId });
        audit.Add("USER_ROLE_CHANGED", actorId, "user", id, $"{{\"role\":\"{request.Role}\"}}");
        await db.SaveChangesAsync(cancel);
        await users.UpdateSecurityStampAsync(guard.Target!);
        return Ok(await ViewAsync(guard.Target!, cancel));
    }

    [HttpPut("{id}/status")]
    public async Task<IActionResult> SetStatus(string id, [FromBody] SetStatusRequest request, CancellationToken cancel)
    {
        if (!ModelState.IsValid || request.Status is not ("ACTIVE" or "DISABLED")) return BadRequest(new ErrorResponse("INVALID_STATUS", "Status must be ACTIVE or DISABLED."));
        var guard = await GuardTargetAsync(id, cancel);
        if (guard.Error is not null) return guard.Error;
        var user = guard.Target!;
        user.Status = request.Status;
        user.UpdatedAt = DateTime.UtcNow;
        await users.UpdateAsync(user);
        // A new security stamp ends every cookie the account holds.
        await users.UpdateSecurityStampAsync(user);
        audit.Add(request.Status == "DISABLED" ? "USER_DISABLED" : "USER_ENABLED", users.GetUserId(User), "user", id);
        await db.SaveChangesAsync(cancel);
        return Ok(await ViewAsync(user, cancel));
    }

    [HttpPost("{id}/reset-password")]
    public async Task<IActionResult> ResetPassword(string id, CancellationToken cancel)
    {
        var guard = await GuardTargetAsync(id, cancel);
        if (guard.Error is not null) return guard.Error;
        var user = guard.Target!;
        var password = GenerateTemporaryPassword();
        var token = await users.GeneratePasswordResetTokenAsync(user);
        var result = await users.ResetPasswordAsync(user, token, password);
        if (!result.Succeeded) return BadRequest(new ErrorResponse("PASSWORD_REJECTED", string.Join(" ", result.Errors.Select(e => e.Description))));
        user.MustChangePassword = true;
        user.UpdatedAt = DateTime.UtcNow;
        await users.UpdateAsync(user);
        await users.ResetAccessFailedCountAsync(user);
        await users.SetLockoutEndDateAsync(user, null);
        audit.Add("USER_PASSWORD_RESET", users.GetUserId(User), "user", id);
        await db.SaveChangesAsync(cancel);
        Response.Headers.CacheControl = "no-store";
        return Ok(new CreatedUserResponse(await ViewAsync(user, cancel), password));
    }

    private sealed record Guarded(User? Target, IActionResult? Error);

    private async Task<Guarded> GuardTargetAsync(string id, CancellationToken cancel)
    {
        var target = await users.FindByIdAsync(id);
        if (target is null || target.DeletedAt is not null) return new(null, NotFound(new ErrorResponse("USER_NOT_FOUND", "No such account.")));
        if (target.Id == users.GetUserId(User)) return new(null, BadRequest(new ErrorResponse("OWN_ACCOUNT", "You cannot change your own account here.")));
        var grants = await access.GrantsAsync(target.Id, cancel);
        if (grants.Any(g => g.RoleKey == RoleKeys.SystemAdmin)) return new(null, StatusCode(StatusCodes.Status403Forbidden, new ErrorResponse("INSTALLER_ACCOUNT", "The installer administrator cannot be changed here.")));
        return new(target, null);
    }

    private async Task<UserView> ViewAsync(User user, CancellationToken cancel)
    {
        var grants = await new AccessContext(db).GrantsAsync(user.Id, cancel);
        var roles = grants.Select(g => g.RoleKey).Distinct().Where(RoleKeys.Labels.ContainsKey).Select(k => new RoleView(k, RoleKeys.Labels[k])).ToList();
        return new UserView(user.Id, user.FullName, user.Email ?? "", user.Status, user.MustChangePassword, user.CreatedAt, user.LastLoginAt, roles);
    }

    /// <summary>12 random characters with an uppercase letter and a digit, from a cryptographic generator.</summary>
    internal static string GenerateTemporaryPassword()
    {
        const string upper = "ABCDEFGHJKLMNPQRSTUVWXYZ", lower = "abcdefghijkmnopqrstuvwxyz", digits = "23456789", all = upper + lower + digits;
        var chars = new List<char> { upper[RandomNumberGenerator.GetInt32(upper.Length)], digits[RandomNumberGenerator.GetInt32(digits.Length)] };
        while (chars.Count < 12) chars.Add(all[RandomNumberGenerator.GetInt32(all.Length)]);
        for (var i = chars.Count - 1; i > 0; i--) { var j = RandomNumberGenerator.GetInt32(i + 1); (chars[i], chars[j]) = (chars[j], chars[i]); }
        return new string([.. chars]);
    }
}
