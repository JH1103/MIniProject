namespace MIniProject.Services;

/// <summary>
/// Startup seed options. Bound from <c>Seed</c> / env vars (<c>Seed__*</c>).
/// Passwords must come from environment variables or host config — never commit real values.
/// </summary>
public class SeedOptions
{
    public const string SectionName = "Seed";

    /// <summary>
    /// When true, seed demo admin/staff/member accounts (Development convenience).
    /// Keep false in Production unless you explicitly need sample accounts on the host.
    /// </summary>
    public bool DemoAccounts { get; set; }

    /// <summary>
    /// First Administrator account for empty production databases.
    /// Requires Email + Password (typically <c>Seed__Administrator__Password</c>).
    /// </summary>
    public SeedUserOptions Administrator { get; set; } = new();

    public SeedDemoPasswordsOptions DemoPasswords { get; set; } = new();
}

public class SeedUserOptions
{
    public string Email { get; set; } = string.Empty;
    public string FullName { get; set; } = "System Administrator";
    public string Password { get; set; } = string.Empty;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Email) && !string.IsNullOrWhiteSpace(Password);
}

public class SeedDemoPasswordsOptions
{
    public string Administrator { get; set; } = string.Empty;
    public string Staff { get; set; } = string.Empty;
    public string Member { get; set; } = string.Empty;
}
