namespace SafePermit.Data.Entities;

/// <summary>Every person who can sign in, with login security fields and profile details.</summary>
public class User
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public int AccessFailedCount { get; set; }
    public string? ConcurrencyStamp { get; set; }
    public bool EmailConfirmed { get; set; }
    public bool LockoutEnabled { get; set; }
    public DateTimeOffset? LockoutEnd { get; set; }
    public string? PhoneNumber { get; set; }
    public bool PhoneNumberConfirmed { get; set; }
    public string? SecurityStamp { get; set; }
    public bool TwoFactorEnabled { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? DeletedAt { get; set; }
    public string Email { get; set; } = string.Empty;
    public DateTime? EmailVerifiedAt { get; set; }
    public int FailedLoginCount { get; set; } = 0;
    public string FullName { get; set; } = string.Empty;
    public string? JobTitle { get; set; }
    public DateTime? LastLoginAt { get; set; }
    public DateTime? LockedUntil { get; set; }
    public bool MustChangePassword { get; set; } = true;
    public string? NormalizedEmail { get; set; }
    public string? NormalizedUserName { get; set; }
    public DateTime? PasswordChangedAt { get; set; }
    public string? PasswordHash { get; set; }
    public string? Phone { get; set; }
    public string? ProfileImageUrl { get; set; }
    public string Status { get; set; } = "INVITED";
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public string? UserName { get; set; }
}
