using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Roadmap.Api.Data;
using Roadmap.Api.Entities;

namespace Roadmap.Api.Auth;

/// <summary>What the environment says about sign-in. Secrets come from variables, never the repo.</summary>
public sealed record AuthConfig(string? BootstrapPassword, string? McpSecret, bool McpOpen, GoogleConfig? Google)
{
    public static AuthConfig FromEnvironment(bool allowOpenMcp)
    {
        static string? Env(string name) =>
            Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : null;
        var open = string.Equals(Env("MCP_OPEN"), "true", StringComparison.OrdinalIgnoreCase) && allowOpenMcp;
        GoogleConfig? google = null;
        if (Env("GOOGLE_CLIENT_ID") is { } id && Env("GOOGLE_CLIENT_SECRET") is { } secret && Env("GOOGLE_ALLOWED_EMAIL") is { } email)
            google = new GoogleConfig(id, secret, email.Trim(), (Env("GOOGLE_ISSUER") ?? "https://accounts.google.com").TrimEnd('/'));
        return new AuthConfig(Env("AUTH_PASSWORD"), Env("MCP_SECRET"), open, google);
    }
}

/// <summary>
/// Google sign-in is on when all three are set. <c>AllowedEmail</c> is the one account let in;
/// <c>Issuer</c> is Google unless a test points it at a stand-in.
/// </summary>
public sealed record GoogleConfig(string ClientId, string ClientSecret, string AllowedEmail, string Issuer);

/// <summary>
/// The rules of the doors, in one place, so REST, the OAuth pages and /mcp cannot drift on who is
/// signed in or what a credential may do: the owner's settings, the password and second factor,
/// browser sessions, API keys, and the audit log.
/// </summary>
public sealed class SecurityService(RoadmapDbContext db, Signer signer, Throttle throttle, TokenIssuer issuer,
    AuthConfig cfg, OAuthServer.Settings oauth)
{
    public const string PasswordDoor = "password", SecondFactorDoor = "second-factor";
    /// <summary>A session ends after this long unused…</summary>
    public static readonly TimeSpan SessionIdle = TimeSpan.FromDays(30);
    /// <summary>…and whatever its use, this long after sign-in.</summary>
    public static readonly TimeSpan SessionMax = TimeSpan.FromDays(90);
    static readonly TimeSpan PendingLife = TimeSpan.FromMinutes(10);
    const string PendingCookie = "rm_2fa", ResetCookie = "rm_reset";
    public const string KeyPrefix = "rk_";

    public AuthConfig Config => cfg;
    public Signer Signer => signer;
    public Throttle Throttle => throttle;

    // ===== Settings =====

    AuthSettings? _settings;

    public async Task<AuthSettings> SettingsAsync()
    {
        if (_settings is not null) return _settings;
        _settings = await db.AuthSettings.FirstOrDefaultAsync(a => a.Id == 1);
        if (_settings is null)
        {
            _settings = new AuthSettings { Id = 1 };
            db.AuthSettings.Add(_settings);
            await db.SaveChangesAsync();
        }
        return _settings;
    }

    public bool PasswordAvailable(AuthSettings s) => s.PasswordHash is not null || cfg.BootstrapPassword is not null;

    public static bool TwoFactorOn(AuthSettings s) => s.TotpEnabledAt is not null && s.TotpSecret is not null;

    /// <summary>
    /// The password set in the app, or — until one is — the <c>AUTH_PASSWORD</c> variable. Once a
    /// password is set in the app the variable no longer signs anyone in.
    /// </summary>
    public async Task<bool> CheckPasswordAsync(AuthSettings s, string? password)
    {
        if (string.IsNullOrEmpty(password) || password.Length > Passwords.MaxLength) return false;
        if (s.PasswordHash is not null) return await Passwords.VerifyAsync(password, s.PasswordHash);
        return Secrets.FixedTimeEquals(password, cfg.BootstrapPassword);
    }

    // ===== Second factor =====

    /// <summary>An authenticator code (never the same step twice) or an unused recovery code.</summary>
    public async Task<bool> CheckSecondFactorAsync(AuthSettings s, string? code)
    {
        if (!TwoFactorOn(s) || string.IsNullOrWhiteSpace(code)) return false;
        if (Totp.Match(s.TotpSecret!, code, s.TotpLastStep) is long step)
        {
            s.TotpLastStep = step;
            return true;
        }
        var normal = NormalizeRecovery(code);
        if (normal.Length != 10) return false;
        var hash = Secrets.Hash(normal);
        var rc = await db.AuthRecoveryCodes.FirstOrDefaultAsync(c => c.CodeHash == hash && c.UsedAt == null);
        if (rc is null) return false;
        rc.UsedAt = DateTime.UtcNow;
        return true;
    }

    static string NormalizeRecovery(string code) =>
        new string(code.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    /// <summary>Ten one-time codes, replacing any earlier set. Returned once; only hashes are kept.</summary>
    public async Task<List<string>> NewRecoveryCodesAsync()
    {
        const string alphabet = "abcdefghjkmnpqrstuvwxyz23456789"; // no 0/o, 1/l/i
        await db.AuthRecoveryCodes.ExecuteDeleteAsync();
        var codes = new List<string>();
        for (var i = 0; i < 10; i++)
        {
            var chars = Enumerable.Range(0, 10).Select(_ => alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)]).ToArray();
            var raw = new string(chars);
            db.AuthRecoveryCodes.Add(new AuthRecoveryCode { CodeHash = Secrets.Hash(raw) });
            codes.Add(raw[..5] + "-" + raw[5..]);
        }
        return codes;
    }

    // ===== "First factor passed" ticket =====

    public sealed record Pending(string Method, bool Reset = false);

    public void SetPending(HttpContext ctx, string method, bool reset = false) =>
        ctx.Response.Cookies.Append(PendingCookie, signer.Sign("pending", new Pending(method, reset), PendingLife),
            CookieOpts(ctx, PendingLife));

    public Pending? GetPending(HttpContext ctx) =>
        signer.Verify<Pending>("pending", ctx.Request.Cookies[PendingCookie]);

    public void ClearPending(HttpContext ctx) => ctx.Response.Cookies.Delete(PendingCookie, CookieOpts(ctx, null));

    // ===== "Forgot password": proven through Google =====

    /// <summary>
    /// Lets one session, for ten minutes, set a password without the current one. Issued only at the
    /// end of a complete Google sign-in (second factor included) that was started as a reset. It
    /// names the password it replaces, so it is spent the moment a new one is saved.
    /// </summary>
    sealed record ResetTicket(Guid Session, long Replaces);

    static long PasswordStamp(AuthSettings s) => s.PasswordSetAt?.Ticks ?? 0;

    public void SetReset(HttpContext ctx, AuthSettings s, AuthSession session) =>
        ctx.Response.Cookies.Append(ResetCookie, signer.Sign("reset", new ResetTicket(session.Id, PasswordStamp(s)), PendingLife),
            CookieOpts(ctx, PendingLife));

    public bool CanReset(HttpContext ctx, AuthSettings s) =>
        signer.Verify<ResetTicket>("reset", ctx.Request.Cookies[ResetCookie]) is { } t
        && t.Session == Caller.Of(ctx)?.SessionId && t.Replaces == PasswordStamp(s);

    public void ClearReset(HttpContext ctx) => ctx.Response.Cookies.Delete(ResetCookie, CookieOpts(ctx, null));

    // ===== Sessions =====

    public bool IsHttps(HttpContext ctx) => OAuthServer.BaseUrl(ctx, oauth).StartsWith("https://", StringComparison.Ordinal);

    // The __Host- prefix makes the browser refuse the cookie unless it is Secure, host-only and
    // path "/": a sibling subdomain cannot set or overwrite it. Plain http (local) cannot use it.
    string SessionCookie(HttpContext ctx) => IsHttps(ctx) ? "__Host-rm_session" : "rm_session";

    CookieOptions CookieOpts(HttpContext ctx, TimeSpan? life) => new()
    {
        HttpOnly = true, Secure = IsHttps(ctx), SameSite = SameSiteMode.Lax, Path = "/", MaxAge = life, IsEssential = true,
    };

    public async Task<AuthSession> StartSessionAsync(HttpContext ctx, string method, bool twoFactor)
    {
        var token = Secrets.RandomToken(32);
        var now = DateTime.UtcNow;
        var session = new AuthSession
        {
            TokenHash = Secrets.Hash(token), Method = method, TwoFactor = twoFactor,
            UserAgent = Cut(ctx.Request.Headers.UserAgent.ToString(), 300), Ip = Ip(ctx),
            CreatedAt = now, LastSeenAt = now, ExpiresAt = now.Add(SessionIdle),
        };
        db.AuthSessions.Add(session);
        await db.AuthSessions.Where(x => x.ExpiresAt < now).ExecuteDeleteAsync();
        Audit(ctx, "sign_in", Caller.Session, true, twoFactor ? $"{method} + second factor" : method);
        await db.SaveChangesAsync();
        ctx.Response.Cookies.Append(SessionCookie(ctx), token, CookieOpts(ctx, SessionMax));
        ClearPending(ctx);
        return session;
    }

    public async Task EndSessionAsync(HttpContext ctx)
    {
        var token = ctx.Request.Cookies[SessionCookie(ctx)];
        if (!string.IsNullOrEmpty(token))
        {
            var hash = Secrets.Hash(token);
            await db.AuthSessions.Where(x => x.TokenHash == hash).ExecuteDeleteAsync();
        }
        ctx.Response.Cookies.Delete(SessionCookie(ctx), CookieOpts(ctx, null));
        ClearPending(ctx);
        ClearReset(ctx);
    }

    // ===== Who is calling =====

    /// <summary>
    /// Resolves the request's credential. A browser session counts only on REST and the OAuth
    /// pages; /mcp takes a bearer (or X-Api-Key) and nothing from a cookie or the URL.
    /// </summary>
    public async Task<Caller?> AuthenticateAsync(HttpContext ctx, bool mcp)
    {
        var now = DateTime.UtcNow;
        if (!mcp && ctx.Request.Cookies[SessionCookie(ctx)] is { Length: > 0 } cookie)
        {
            var hash = Secrets.Hash(cookie);
            var session = await db.AuthSessions.FirstOrDefaultAsync(x => x.TokenHash == hash);
            if (session is not null && session.ExpiresAt > now)
            {
                if (now - session.LastSeenAt > TimeSpan.FromMinutes(5))
                {
                    session.LastSeenAt = now;
                    var cap = session.CreatedAt.Add(SessionMax);
                    session.ExpiresAt = now.Add(SessionIdle) < cap ? now.Add(SessionIdle) : cap;
                    await db.SaveChangesAsync();
                }
                return new Caller(Caller.Session, Caller.Session, AccessLevel.Admin) { SessionId = session.Id };
            }
        }

        var h = ctx.Request.Headers;
        var bearer = h.Authorization.ToString();
        var presented = bearer.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? bearer[7..].Trim()
            : mcp ? h["X-Api-Key"].ToString() : "";
        if (presented.Length == 0) return null;

        if (presented.StartsWith(KeyPrefix, StringComparison.Ordinal))
        {
            var hash = Secrets.Hash(presented);
            var key = await db.ApiKeys.FirstOrDefaultAsync(k => k.KeyHash == hash);
            if (key is null || key.RevokedAt is not null || (key.ExpiresAt is DateTime exp && exp < now)) return null;
            if (key.LastUsedAt is null || now - key.LastUsedAt > TimeSpan.FromMinutes(1))
            {
                key.LastUsedAt = now;
                await db.SaveChangesAsync();
            }
            return new Caller(Caller.Key, "key:" + key.Name, Access.LevelOf(key.Scopes))
            {
                KeyId = key.Id, AllowedTools = key.AllowedTools, AllowedPaths = key.AllowedPaths,
            };
        }

        if (mcp)
        {
            if (cfg.McpSecret is not null && Secrets.FixedTimeEquals(presented, cfg.McpSecret))
            {
                var s = await SettingsAsync();
                if (!s.LegacyAccess) return null;
                if (s.McpSecretLastUsedAt is null || now - s.McpSecretLastUsedAt > TimeSpan.FromMinutes(10))
                {
                    s.McpSecretLastUsedAt = now;
                    await db.SaveChangesAsync();
                }
                return new Caller(Caller.Legacy, "legacy:MCP_SECRET", AccessLevel.Admin);
            }
            if (issuer.ReadMcpAccess(presented, OAuthServer.Resource(ctx, oauth)) is not { } access) return null;
            // The client row is the grant: removing it (Security → Connected apps) ends its access
            // tokens at once, not when they expire.
            var client = await db.OAuthClients.AsNoTracking().FirstOrDefaultAsync(c => c.Id == access.ClientId);
            if (client is null) return null;
            return new Caller(Caller.App, "app:" + (client.Name ?? client.Id), Access.LevelOf(access.Scope)) { ClientId = client.Id };
        }

        if (issuer.IsValidRestToken(presented))
        {
            var s = await SettingsAsync();
            if (!s.LegacyAccess) return null;
            if (s.LegacyJwtLastUsedAt is null || now - s.LegacyJwtLastUsedAt > TimeSpan.FromMinutes(10))
            {
                s.LegacyJwtLastUsedAt = now;
                await db.SaveChangesAsync();
            }
            return new Caller(Caller.Legacy, "legacy:token", AccessLevel.Admin);
        }
        return null;
    }

    // ===== API keys =====

    public async Task<(ApiKey Key, string Plain)> CreateKeyAsync(string name, AccessLevel level, TimeSpan? life,
        IEnumerable<string>? tools = null, IEnumerable<string>? paths = null, string? issuedByClientId = null)
    {
        var plain = KeyPrefix + Secrets.RandomToken(32);
        var key = new ApiKey
        {
            Name = Cut(name.Trim(), 100)!, Prefix = plain[..9], KeyHash = Secrets.Hash(plain),
            Scopes = Access.ScopeString(level),
            AllowedTools = Clean(tools), AllowedPaths = Clean(paths).Select(p => p.StartsWith('/') ? p : "/" + p).ToList(),
            IssuedByClientId = issuedByClientId,
            ExpiresAt = life is TimeSpan l ? DateTime.UtcNow.Add(l) : null,
        };
        db.ApiKeys.Add(key);
        await db.SaveChangesAsync();
        return (key, plain);

        static List<string> Clean(IEnumerable<string>? xs) =>
            (xs ?? []).Select(x => x.Trim()).Where(x => x.Length is > 0 and <= 200).Distinct().Take(50).ToList();
    }

    /// <summary>Removes a connector: its registration, its refresh tokens and codes, and any key it issued.</summary>
    public async Task<bool> RevokeAppAsync(string clientId)
    {
        var client = await db.OAuthClients.FindAsync(clientId);
        if (client is null) return false;
        var now = DateTime.UtcNow;
        await db.OAuthRefreshTokens.Where(t => t.ClientId == clientId).ExecuteDeleteAsync();
        await db.OAuthAuthorizationCodes.Where(c => c.ClientId == clientId).ExecuteDeleteAsync();
        await db.ApiKeys.Where(k => k.IssuedByClientId == clientId && k.RevokedAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(k => k.RevokedAt, now));
        db.OAuthClients.Remove(client);
        return true;
    }

    // ===== Audit =====

    /// <summary>Adds an event to this request's unit of work; the caller's save writes it.</summary>
    public void Audit(HttpContext? ctx, string kind, string actor, bool ok, string? detail = null) =>
        db.AuditEvents.Add(new AuditEvent
        {
            Kind = kind, Actor = Cut(actor, 140)!, Ok = ok, Detail = Cut(detail, 500), Ip = ctx is null ? null : Ip(ctx),
        });

    public static string? Ip(HttpContext ctx)
    {
        var real = ctx.Request.Headers["X-Real-IP"].ToString();
        if (real.Length == 0) real = ctx.Request.Headers["X-Forwarded-For"].ToString().Split(',')[0].Trim();
        if (real.Length == 0) real = ctx.Connection.RemoteIpAddress?.ToString() ?? "";
        return real.Length == 0 ? null : Cut(real, 64);
    }

    static string? Cut(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];

    /// <summary>
    /// A separate unit of work for one event, for places that must not touch the request's own
    /// DbContext (an MCP tool may have left it mid-failure). Never throws: a lost audit row must
    /// not turn a finished tool call into an error.
    /// </summary>
    public static async Task AuditDetachedAsync(IServiceScopeFactory root, string kind, string actor, bool ok, string? detail, string? ip)
    {
        try
        {
            using var scope = root.CreateScope();
            var d = scope.ServiceProvider.GetRequiredService<RoadmapDbContext>();
            d.AuditEvents.Add(new AuditEvent { Kind = kind, Actor = Cut(actor, 140)!, Ok = ok, Detail = Cut(detail, 500), Ip = ip });
            await d.SaveChangesAsync();
        }
        catch (Exception) { /* see summary */ }
    }
}
