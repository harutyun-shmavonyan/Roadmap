namespace Roadmap.Api.Entities;

/// <summary>
/// The owner's sign-in settings: one row (Id = 1). The password is an Argon2id hash; until one is
/// set in the app, the <c>AUTH_PASSWORD</c> variable is the password. The TOTP secret is the
/// second factor, required after either first factor once <see cref="TotpEnabledAt"/> is set.
/// </summary>
public class AuthSettings
{
    public int Id { get; set; } = 1;
    public string? PasswordHash { get; set; }
    public DateTime? PasswordSetAt { get; set; }

    /// <summary>Base32. Set while enrolling; the second factor counts only once <see cref="TotpEnabledAt"/> is set.</summary>
    public string? TotpSecret { get; set; }
    public DateTime? TotpEnabledAt { get; set; }
    /// <summary>The last 30-second step a code was accepted for, so a code cannot be used twice.</summary>
    public long TotpLastStep { get; set; }

    /// <summary>The Google account bound on its first sign-in; afterwards only this account is let in.</summary>
    public string? GoogleSub { get; set; }
    public string? GoogleEmail { get; set; }

    /// <summary>
    /// Off = the pre-2026-12 credentials are refused: REST bearer JWTs, <c>MCP_SECRET</c>, and the
    /// token in the password login's response. On until the owner turns it off in Security.
    /// </summary>
    public bool LegacyAccess { get; set; } = true;
    public DateTime? LegacyJwtLastUsedAt { get; set; }
    public DateTime? McpSecretLastUsedAt { get; set; }

    /// <summary>The last <c>AUTH_RECOVERY</c> value applied, so one value resets once.</summary>
    public string? RecoveryApplied { get; set; }
}

/// <summary>A one-time code that stands in for the authenticator app. Stored hashed.</summary>
public class AuthRecoveryCode
{
    public int Id { get; set; }
    public string CodeHash { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UsedAt { get; set; }
}

/// <summary>A browser signed in to the app. The cookie holds a random token; this row holds its hash.</summary>
public class AuthSession
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string TokenHash { get; set; } = string.Empty;
    /// <summary>google | password</summary>
    public string Method { get; set; } = string.Empty;
    public bool TwoFactor { get; set; }
    public string? UserAgent { get; set; }
    public string? Ip { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime LastSeenAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; }
}

/// <summary>
/// A key for a script or another headless caller, in place of the password or <c>MCP_SECRET</c>.
/// Shown once when created; stored hashed. <see cref="Scopes"/> caps what it may do, and the two
/// allow-lists (empty = no further limit) narrow it to named MCP tools and REST path prefixes.
/// </summary>
public class ApiKey
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    /// <summary>The key's first characters, kept so a key can be recognised in the list.</summary>
    public string Prefix { get; set; } = string.Empty;
    public string KeyHash { get; set; } = string.Empty;
    public string Scopes { get; set; } = string.Empty;
    public List<string> AllowedTools { get; set; } = [];
    public List<string> AllowedPaths { get; set; } = [];
    /// <summary>The OAuth client whose session minted this key (issue_api_token); revoked with it.</summary>
    public string? IssuedByClientId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ExpiresAt { get; set; }
    public DateTime? LastUsedAt { get; set; }
    public DateTime? RevokedAt { get; set; }
}

/// <summary>What happened at the doors: sign-ins, changes to the sign-in settings, and each MCP tool call.</summary>
public class AuditEvent
{
    public long Id { get; set; }
    public DateTime At { get; set; } = DateTime.UtcNow;
    public string Kind { get; set; } = string.Empty;
    /// <summary>Who: <c>session</c>, <c>app:&lt;client name&gt;</c>, <c>key:&lt;name&gt;</c>, <c>legacy</c>, <c>anonymous</c>.</summary>
    public string Actor { get; set; } = string.Empty;
    public string? Detail { get; set; }
    public bool Ok { get; set; } = true;
    public string? Ip { get; set; }
}
