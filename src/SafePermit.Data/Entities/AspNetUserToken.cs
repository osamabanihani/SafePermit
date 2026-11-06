namespace SafePermit.Data.Entities;

/// <summary>ASP.NET Identity: stored tokens for a user.</summary>
public class AspNetUserToken
{
    public string UserId { get; set; } = string.Empty;
    public string LoginProvider { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Value { get; set; }
    public User User { get; set; } = null!;
}
