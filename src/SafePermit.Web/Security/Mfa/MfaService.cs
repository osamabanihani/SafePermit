using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SafePermit.Data;
using SafePermit.Data.Entities;
using SafePermit.Data.ReferenceData;

namespace SafePermit.Web.Security.Mfa;

/// <summary>
/// Authenticator-app (TOTP) second factor. OFF unless <c>Auth:Mfa:Enabled</c> is true; when off, sign-in behaves exactly as before and
/// nothing here is called. When on, an account that has the factor, or holds one of <c>Auth:Mfa:RequiredRoles</c> (default: company Admin,
/// System Admin, Platform Owner), gets no session before it proves the factor.
///
/// Storage reuses the existing <c>AspNetUserTokens</c> table (no schema change), under the login provider <see cref="Provider"/>:
/// <list type="bullet">
/// <item><c>Key</c>: the authenticator secret, encrypted with ASP.NET Core Data Protection. Never logged or returned after enrolment.</item>
/// <item><c>PendingKey</c>: a secret being enrolled, time-limited (15 minutes) until a code from it is proven.</item>
/// <item><c>LastStep</c>: the last accepted time step; a code is accepted only for a later step, so a seen code cannot be replayed.</item>
/// <item><c>RC:&lt;hash&gt;</c>: one row per unused recovery code, SHA-256 of user id and code. Using a code deletes its row in one
/// statement, so two concurrent uses of the same code cannot both succeed.</item>
/// </list>
/// Losing the Data Protection key ring makes stored secrets unreadable: the user then signs in with a recovery code and enrols again.
/// </summary>
public sealed class MfaService(SafePermitDbContext db, UserManager<User> users, IDataProtectionProvider protection, IConfiguration configuration, TimeProvider clock)
{
    public const string Provider = "[SafePermit:Mfa]";
    public const string Issuer = "SafePermit";
    public const int RecoveryCodeCount = 10;
    private const string KeyName = "Key", PendingName = "PendingKey", LastStepName = "LastStep", RecoveryPrefix = "RC:";
    private static readonly TimeSpan PendingLifetime = TimeSpan.FromMinutes(15);

    private IDataProtector KeyProtector => protection.CreateProtector("SafePermit.Mfa.AuthenticatorKey.v1");
    private ITimeLimitedDataProtector PendingProtector => protection.CreateProtector("SafePermit.Mfa.PendingKey.v1").ToTimeLimitedDataProtector();

    public bool Enabled => configuration.GetValue("Auth:Mfa:Enabled", false);

    public IReadOnlyCollection<string> RequiredRoles =>
        (configuration["Auth:Mfa:RequiredRoles"] is { Length: > 0 } list ? list : $"{RoleKeys.Admin},{RoleKeys.SystemAdmin},{RoleKeys.PlatformOwner}")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);

    /// <summary>Does this account need a second factor at sign-in? Always false while the feature is off.</summary>
    public async Task<bool> RequiredForAsync(User user, AccessContext access, CancellationToken cancel)
    {
        if (!Enabled) return false;
        if (await EnrolledAsync(user.Id, cancel)) return true;
        var required = RequiredRoles;
        return (await access.GrantsAsync(user.Id, cancel)).Any(g => required.Contains(g.RoleKey));
    }

    public Task<bool> EnrolledAsync(string userId, CancellationToken cancel) =>
        db.AspNetUserTokens.AsNoTracking().AnyAsync(t => t.UserId == userId && t.LoginProvider == Provider && t.Name == KeyName, cancel);

    public Task<int> RecoveryCodesLeftAsync(string userId, CancellationToken cancel) =>
        db.AspNetUserTokens.AsNoTracking().CountAsync(t => t.UserId == userId && t.LoginProvider == Provider && t.Name.StartsWith(RecoveryPrefix), cancel);

    public sealed record Enrollment(string SharedKey, string AuthenticatorUri);

    /// <summary>Creates a new secret and keeps it pending. Nothing changes for sign-in until a code from it is confirmed.</summary>
    public async Task<Enrollment> StartEnrollmentAsync(User user, CancellationToken cancel)
    {
        var secret = Base32.Encode(RandomNumberGenerator.GetBytes(20));
        await DeleteAsync(user.Id, PendingName, cancel);
        db.AspNetUserTokens.Add(new AspNetUserToken { UserId = user.Id, LoginProvider = Provider, Name = PendingName, Value = PendingProtector.Protect(secret, PendingLifetime) });
        await db.SaveChangesAsync(cancel);
        var label = Uri.EscapeDataString($"{Issuer}:{user.Email}");
        var uri = $"otpauth://totp/{label}?secret={secret}&issuer={Uri.EscapeDataString(Issuer)}&digits={Totp.Digits}&period={Totp.StepSeconds}";
        return new Enrollment(FormatKey(secret), uri);
    }

    /// <summary>
    /// Proves possession of the pending secret. On success the secret becomes the account's factor (replacing any earlier one), new
    /// recovery codes replace the old ones, and the security stamp changes so every other session of the account ends.
    /// Returns the recovery codes, shown once, or null when there is no live pending secret or the code does not match it.
    /// </summary>
    public async Task<IReadOnlyList<string>?> ConfirmEnrollmentAsync(User user, string? code, CancellationToken cancel)
    {
        var pending = await db.AspNetUserTokens.AsNoTracking().SingleOrDefaultAsync(t => t.UserId == user.Id && t.LoginProvider == Provider && t.Name == PendingName, cancel);
        if (pending?.Value is null) return null;
        string secret;
        try { secret = PendingProtector.Unprotect(pending.Value); }
        catch (CryptographicException) { await DeleteAsync(user.Id, PendingName, cancel); return null; } // expired or unreadable
        var step = Totp.Match(Base32.Decode(secret), code, clock.GetUtcNow());
        if (step is null) return null;

        // The connection retries transient failures, so the transaction runs inside the execution strategy (as elsewhere in the app).
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            ForgetTrackedTokens(); // a retried attempt starts from what is in the database, not from the failed attempt's rows
            await using var transaction = await db.Database.BeginTransactionAsync(cancel);
            // Claim the pending secret: only one of two concurrent confirmations deletes the row.
            if (await DeleteAsync(user.Id, PendingName, cancel) != 1) return null;
            await db.AspNetUserTokens.Where(t => t.UserId == user.Id && t.LoginProvider == Provider && (t.Name == KeyName || t.Name == LastStepName || t.Name.StartsWith(RecoveryPrefix)))
                .ExecuteDeleteAsync(cancel);
            db.AspNetUserTokens.Add(new AspNetUserToken { UserId = user.Id, LoginProvider = Provider, Name = KeyName, Value = KeyProtector.Protect(secret) });
            // The confirming code counts as used: it cannot also be used to sign in.
            db.AspNetUserTokens.Add(new AspNetUserToken { UserId = user.Id, LoginProvider = Provider, Name = LastStepName, Value = Pad(step.Value) });
            var codes = AddRecoveryCodes(user.Id);
            await db.SaveChangesAsync(cancel);
            user.TwoFactorEnabled = true;
            user.UpdatedAt = DateTime.UtcNow;
            // One update stores the flag and a new security stamp; if it cannot be stored, nothing of the enrolment is kept.
            var stamped = await users.UpdateSecurityStampAsync(user);
            if (!stamped.Succeeded) throw new InvalidOperationException("The account changed during enrolment: " + string.Join(", ", stamped.Errors.Select(e => e.Code)));
            await transaction.CommitAsync(cancel);
            return (IReadOnlyList<string>?)codes;
        });
    }

    /// <summary>True when the code matches the enrolled secret for a time step later than any code accepted before. Never true twice for one code.</summary>
    public async Task<bool> VerifyCodeAsync(User user, string? code, CancellationToken cancel)
    {
        var stored = await db.AspNetUserTokens.AsNoTracking().SingleOrDefaultAsync(t => t.UserId == user.Id && t.LoginProvider == Provider && t.Name == KeyName, cancel);
        if (stored?.Value is null) return false;
        byte[] key;
        try { key = Base32.Decode(KeyProtector.Unprotect(stored.Value)); }
        catch (CryptographicException) { return false; } // key ring lost: only a recovery code works
        var step = Totp.Match(key, code, clock.GetUtcNow());
        if (step is null) return false;
        var padded = Pad(step.Value);
        // One statement moves the last step forward only if this step is later: a replayed or older code changes nothing and is refused.
        var moved = await db.AspNetUserTokens
            .Where(t => t.UserId == user.Id && t.LoginProvider == Provider && t.Name == LastStepName && string.Compare(t.Value!, padded) < 0)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Value, padded), cancel);
        return moved == 1;
    }

    /// <summary>Uses up a recovery code. True only for the one request whose delete removed the code's row.</summary>
    public async Task<bool> RedeemRecoveryCodeAsync(User user, string? code, CancellationToken cancel)
    {
        var normalized = NormalizeRecoveryCode(code);
        if (normalized is null) return false;
        var name = RecoveryPrefix + Hash(user.Id, normalized);
        return await DeleteAsync(user.Id, name, cancel) == 1;
    }

    /// <summary>Replaces every unused recovery code with a new set, shown once.</summary>
    public async Task<IReadOnlyList<string>> RegenerateRecoveryCodesAsync(User user, CancellationToken cancel)
    {
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            ForgetTrackedTokens();
            await using var transaction = await db.Database.BeginTransactionAsync(cancel);
            await db.AspNetUserTokens.Where(t => t.UserId == user.Id && t.LoginProvider == Provider && t.Name.StartsWith(RecoveryPrefix)).ExecuteDeleteAsync(cancel);
            var codes = AddRecoveryCodes(user.Id);
            await db.SaveChangesAsync(cancel);
            await transaction.CommitAsync(cancel);
            return (IReadOnlyList<string>)codes;
        });
    }

    private void ForgetTrackedTokens()
    {
        foreach (var entry in db.ChangeTracker.Entries<AspNetUserToken>().ToList()) entry.State = EntityState.Detached;
    }

    private List<string> AddRecoveryCodes(string userId)
    {
        const string alphabet = "abcdefghijkmnpqrstuvwxyz23456789"; // no 0/o or 1/l: codes are read from paper
        var codes = new List<string>(RecoveryCodeCount);
        for (var i = 0; i < RecoveryCodeCount; i++)
        {
            var raw = new string(RandomNumberGenerator.GetItems<char>(alphabet, 10));
            codes.Add(raw[..5] + "-" + raw[5..]);
            db.AspNetUserTokens.Add(new AspNetUserToken { UserId = userId, LoginProvider = Provider, Name = RecoveryPrefix + Hash(userId, raw), Value = "" });
        }
        return codes;
    }

    private Task<int> DeleteAsync(string userId, string name, CancellationToken cancel) =>
        db.AspNetUserTokens.Where(t => t.UserId == userId && t.LoginProvider == Provider && t.Name == name).ExecuteDeleteAsync(cancel);

    private static string? NormalizeRecoveryCode(string? code)
    {
        if (code is null) return null;
        var clean = new string(code.Where(c => c is not (' ' or '-')).ToArray()).ToLowerInvariant();
        return clean.Length == 10 && clean.All(char.IsAsciiLetterOrDigit) ? clean : null;
    }

    private static string Hash(string userId, string normalizedCode) =>
        Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(userId + ":" + normalizedCode)));

    private static string Pad(long step) => step.ToString("D20");

    private static string FormatKey(string secret) =>
        string.Join(' ', Enumerable.Range(0, (secret.Length + 3) / 4).Select(i => secret.Substring(i * 4, Math.Min(4, secret.Length - i * 4))));
}
