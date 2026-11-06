namespace SafePermit.Data.Entities;

/// <summary>ASP.NET Identity: external login providers linked to a user.</summary>
public class AspNetUserLogin
{
    public string LoginProvider { get; set; } = string.Empty;
    public string ProviderKey { get; set; } = string.Empty;
    public string? ProviderDisplayName { get; set; }
    public string UserId { get; set; } = string.Empty;
    public User User { get; set; } = null!;
}
