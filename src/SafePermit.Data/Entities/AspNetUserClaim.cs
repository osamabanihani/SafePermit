namespace SafePermit.Data.Entities;

/// <summary>ASP.NET Identity: extra claims attached to a user.</summary>
public class AspNetUserClaim
{
    public int Id { get; set; }
    public string? ClaimType { get; set; }
    public string? ClaimValue { get; set; }
    public string UserId { get; set; } = string.Empty;
    public User User { get; set; } = null!;
}
