using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Server;
using Roadmap.Api.Data;
using Roadmap.Api.Entities;
using Roadmap.Api.Storage;

namespace Roadmap.Api.Auth;

/// <summary>
/// The sign-in endpoints (<c>/api/auth/*</c>, <c>/auth/google/*</c>) and the Security tab's own
/// (<c>/api/security/*</c>, which only a signed-in browser may call — never an API key, a
/// connector or a legacy token, so no credential can mint or widen another).
/// </summary>
public static class AuthEndpoints
{
    public const string SessionPolicy = "Session";
    public const string PublicCorsPolicy = "PublicCv";
    const string OidcCookie = "rm_oidc";
    static readonly TimeSpan OidcLife = TimeSpan.FromMinutes(10);

    record LoginRequest(string? Password);
    record CodeRequest(string? Code);
    record StrengthRequest(string? Password);
    record PasswordRequest(string? Current, string? Code, string? Password, bool Reset = false);
    record KeyRequest(string? Name, string? Access, int? ExpiresDays, List<string>? Tools, List<string>? Paths);
    record LegacyRequest(bool On);
    record CvLinkRequest(int? Minutes);
    sealed record CvTicket(Guid Posting);

    static IResult Error(string message, int status = 400) => Results.Json(new { error = message }, statusCode: status);

    /// <summary>After sign-in the browser may be sent on to the consent page it came from, and nowhere else.</summary>
    public static string? SafeReturn(string? r) =>
        r is not null && r.StartsWith("/oauth/authorize?", StringComparison.Ordinal) && r.Length < 4000 ? r : null;

    public static void MapAuthEndpoints(this WebApplication app, OAuthServer.Settings oauth)
    {
        var auth = app.MapGroup("/api/auth");

        // What the sign-in screen needs to draw itself. Says nothing about the account beyond
        // which doors exist.
        auth.MapGet("/state", async (HttpContext ctx, SecurityService sec, GoogleSignIn google) =>
        {
            var s = await sec.SettingsAsync();
            var caller = Caller.Of(ctx);
            return Results.Ok(new
            {
                authenticated = caller?.IsSession == true,
                twoFactorPending = sec.GetPending(ctx) is not null && SecurityService.TwoFactorOn(s),
                methods = new { password = sec.PasswordAvailable(s), google = google.Enabled },
            });
        }).AllowAnonymous();

        auth.MapPost("/login", async (LoginRequest req, HttpContext ctx, SecurityService sec, RoadmapDbContext db, TokenIssuer issuer) =>
        {
            if (sec.Throttle.LockedFor(SecurityService.PasswordDoor) is TimeSpan wait)
                return Error(Throttle.Wait(wait), 429);
            var s = await sec.SettingsAsync();
            if (!sec.PasswordAvailable(s)) return Error("Password sign-in isn't set up.", 400);
            if (!await sec.CheckPasswordAsync(s, req.Password))
            {
                sec.Throttle.Fail(SecurityService.PasswordDoor);
                sec.Audit(ctx, "sign_in_failed", "anonymous", false, "wrong password");
                await db.SaveChangesAsync();
                await Task.Delay(400);
                return Error("Wrong password", 401);
            }
            if (SecurityService.TwoFactorOn(s))
            {
                sec.SetPending(ctx, "password");
                return Results.Ok(new { twoFactorRequired = true });
            }
            await sec.StartSessionAsync(ctx, "password", false);
            // Legacy: scripts written before API keys read a 30-day bearer token from this response.
            // Never once a second factor exists — a password alone must not yield a credential then.
            if (s.LegacyAccess)
            {
                var (token, expiresAt) = issuer.Issue();
                return Results.Ok(new { ok = true, twoFactorRequired = false, token, expiresAt });
            }
            return Results.Ok(new { ok = true, twoFactorRequired = false });
        }).AllowAnonymous();

        auth.MapPost("/2fa", async (CodeRequest req, HttpContext ctx, SecurityService sec, RoadmapDbContext db) =>
        {
            var pending = sec.GetPending(ctx);
            if (pending is null) return Error("That sign-in expired. Start again.", 401);
            if (sec.Throttle.LockedFor(SecurityService.SecondFactorDoor) is TimeSpan wait)
                return Error(Throttle.Wait(wait), 429);
            var s = await sec.SettingsAsync();
            if (!await sec.CheckSecondFactorAsync(s, req.Code))
            {
                sec.Throttle.Fail(SecurityService.SecondFactorDoor);
                sec.Audit(ctx, "sign_in_failed", "anonymous", false, $"wrong second-factor code after {pending.Method}");
                await db.SaveChangesAsync();
                await Task.Delay(400);
                return Error("That code didn't match. Codes change every 30 seconds.", 401);
            }
            var session = await sec.StartSessionAsync(ctx, pending.Method, true);
            if (pending.Reset) sec.SetReset(ctx, s, session);
            return Results.Ok(new { ok = true });
        }).AllowAnonymous();

        auth.MapPost("/logout", async (HttpContext ctx, SecurityService sec) =>
        {
            await sec.EndSessionAsync(ctx);
            return Results.NoContent();
        }).AllowAnonymous();

        auth.MapGet("/check", () => Results.Ok(new { authenticated = true })).RequireAuthorization();

        MapGoogle(app, oauth);
        MapSecurity(app);
        MapCvLinks(app, oauth);
    }

    // ===== Google =====

    static void MapGoogle(WebApplication app, OAuthServer.Settings oauth)
    {
        static IResult Back(string? error, string? returnTo)
        {
            var q = new List<string>();
            if (error is not null) q.Add("signin_error=" + Uri.EscapeDataString(error));
            if (returnTo is not null) q.Add("return=" + Uri.EscapeDataString(returnTo));
            return Results.Redirect("/" + (q.Count > 0 ? "?" + string.Join('&', q) : ""));
        }

        app.MapGet("/auth/google/start", async (HttpContext ctx, GoogleSignIn google, SecurityService sec, CancellationToken ct) =>
        {
            var returnTo = SafeReturn(ctx.Request.Query["return"]);
            if (!google.Enabled) return Back("google_off", returnTo);
            // ?reset=1 is "Forgot password?": the same sign-in, ending on the Security tab with leave
            // to set a password without the current one.
            var trip = GoogleSignIn.NewTrip(returnTo, ctx.Request.Query["reset"] == "1");
            ctx.Response.Cookies.Append(OidcCookie, sec.Signer.Sign("oidc", trip, OidcLife), new CookieOptions
            {
                HttpOnly = true, Secure = sec.IsHttps(ctx), SameSite = SameSiteMode.Lax, Path = "/auth/google", MaxAge = OidcLife, IsEssential = true,
            });
            string url;
            try { url = await google.AuthorizeUrlAsync(trip, OAuthServer.BaseUrl(ctx, oauth) + "/auth/google/callback", ct); }
            catch (Exception) { return Back("google_unreachable", returnTo); }
            ctx.Response.Headers.CacheControl = "no-store";
            return Results.Redirect(url);
        }).AllowAnonymous();

        app.MapGet("/auth/google/callback", async (HttpContext ctx, GoogleSignIn google, SecurityService sec, RoadmapDbContext db, CancellationToken ct) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            var trip = sec.Signer.Verify<GoogleSignIn.Trip>("oidc", ctx.Request.Cookies[OidcCookie]);
            ctx.Response.Cookies.Delete(OidcCookie, new CookieOptions { Path = "/auth/google" });
            if (!google.Enabled) return Back("google_off", null);
            // The state in the URL must be the one this browser was sent out with: that is what
            // stops someone else's sign-in from being finished in your browser.
            if (trip is null || !Secrets.FixedTimeEquals(trip.State, ctx.Request.Query["state"]))
                return Back("google_state", null);
            if (ctx.Request.Query["error"].ToString().Length > 0) return Back("google_cancelled", trip.Return);
            var code = ctx.Request.Query["code"].ToString();
            if (code.Length == 0) return Back("google_state", trip.Return);

            GoogleSignIn.Identity? who; string? error;
            try { (who, error) = await google.RedeemAsync(code, trip, OAuthServer.BaseUrl(ctx, oauth) + "/auth/google/callback", ct); }
            catch (Exception) { (who, error) = (null, "google_unreachable"); }

            var s = await sec.SettingsAsync();
            if (who is not null && s.GoogleSub is not null && s.GoogleSub != who.Sub) (who, error) = (null, "google_account");
            if (who is null)
            {
                sec.Audit(ctx, "sign_in_failed", "anonymous", false, "google: " + error);
                await db.SaveChangesAsync();
                return Back(error, trip.Return);
            }
            if (s.GoogleSub is null)
            {
                s.GoogleSub = who.Sub;
                sec.Audit(ctx, "google_linked", Caller.Session, true, null);
            }
            s.GoogleEmail = who.Email;

            if (SecurityService.TwoFactorOn(s))
            {
                await db.SaveChangesAsync();
                sec.SetPending(ctx, "google", trip.Reset);
                return trip.Reset ? Results.Redirect("/#/security") : Back(null, trip.Return);
            }
            var session = await sec.StartSessionAsync(ctx, "google", false);
            if (trip.Reset)
            {
                sec.SetReset(ctx, s, session);
                return Results.Redirect("/#/security");
            }
            return Results.Redirect(trip.Return ?? "/");
        }).AllowAnonymous();
    }

    // ===== Security tab =====

    static void MapSecurity(WebApplication app)
    {
        var g = app.MapGroup("/api/security").RequireAuthorization(SessionPolicy);

        g.MapGet("", async (HttpContext ctx, SecurityService sec, RoadmapDbContext db, GoogleSignIn google) =>
        {
            var s = await sec.SettingsAsync();
            var me = Caller.Of(ctx)?.SessionId;
            var now = DateTime.UtcNow;
            var sessions = await db.AuthSessions.AsNoTracking().Where(x => x.ExpiresAt > now)
                .OrderByDescending(x => x.LastSeenAt).ToListAsync();
            var clients = await db.OAuthClients.AsNoTracking().Where(c => c.LastUsedAt != null).ToListAsync();
            var grants = await db.OAuthRefreshTokens.AsNoTracking().Where(t => t.ExpiresAt > now && t.ReplacedAt == null)
                .Select(t => new { t.ClientId, t.Scope, t.CreatedAt }).ToListAsync();
            var keys = await db.ApiKeys.AsNoTracking().Where(k => k.RevokedAt == null && (k.ExpiresAt == null || k.ExpiresAt > now))
                .OrderByDescending(k => k.CreatedAt).ToListAsync();
            return Results.Ok(new
            {
                password = new { set = s.PasswordHash is not null, setAt = s.PasswordSetAt, fromEnvironment = s.PasswordHash is null && sec.Config.BootstrapPassword is not null, resetReady = sec.CanReset(ctx, s) },
                google = new { configured = google.Enabled, linked = s.GoogleSub is not null, email = s.GoogleEmail },
                twoFactor = new
                {
                    enabled = SecurityService.TwoFactorOn(s), enabledAt = s.TotpEnabledAt,
                    recoveryCodesLeft = await db.AuthRecoveryCodes.CountAsync(c => c.UsedAt == null),
                },
                legacy = new
                {
                    on = s.LegacyAccess, tokenLastUsedAt = s.LegacyJwtLastUsedAt,
                    mcpSecretConfigured = sec.Config.McpSecret is not null, mcpSecretLastUsedAt = s.McpSecretLastUsedAt,
                },
                sessions = sessions.Select(x => new
                {
                    x.Id, current = x.Id == me, x.Method, x.TwoFactor, x.UserAgent, x.Ip, x.CreatedAt, x.LastSeenAt,
                }),
                // A connector is listed while it holds a live refresh token: that is what lets it back in.
                apps = clients.Select(c => new { c, g = grants.Where(t => t.ClientId == c.Id).OrderByDescending(t => t.CreatedAt).FirstOrDefault() })
                    .Where(x => x.g is not null)
                    .OrderByDescending(x => x.c.LastUsedAt)
                    .Select(x => new
                    {
                        id = x.c.Id, name = x.c.Name ?? "Unnamed app", access = Access.Name(Access.LevelOf(x.g!.Scope)),
                        hosts = x.c.RedirectUris.Select(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) ? uri.Host : u).Distinct(),
                        connectedAt = x.c.CreatedAt, lastUsedAt = x.c.LastUsedAt,
                    }),
                keys = keys.Select(KeyDto),
            });
        });

        g.MapPost("/password/strength", async (StrengthRequest req, SecurityService sec) =>
        {
            var s = await sec.SettingsAsync();
            return Results.Ok(Passwords.Strength(req.Password, PasswordContext(s)));
        });

        g.MapPost("/password", async (PasswordRequest req, HttpContext ctx, SecurityService sec, RoadmapDbContext db) =>
        {
            var s = await sec.SettingsAsync();
            // Changing the password needs the current one — or, with a second factor set up, a code
            // from it, or a "Forgot password?" trip through Google just completed by this session. The
            // trip is not a guess, so a door closed by guessing does not hold it up.
            var reset = req.Reset && sec.CanReset(ctx, s);
            if (req.Reset && !reset) return Error("That confirmation expired. Confirm with Google again.", 401);
            if (!reset && sec.PasswordAvailable(s))
            {
                if (sec.Throttle.LockedFor(SecurityService.PasswordDoor) is TimeSpan wait) return Error(Throttle.Wait(wait), 429);
                var proven = await sec.CheckPasswordAsync(s, req.Current)
                             || (SecurityService.TwoFactorOn(s) && await sec.CheckSecondFactorAsync(s, req.Code));
                if (!proven)
                {
                    sec.Throttle.Fail(SecurityService.PasswordDoor);
                    return Error(SecurityService.TwoFactorOn(s)
                        ? "Enter your current password, or a code from your authenticator app."
                        : "The current password is wrong.", 401);
                }
            }
            var strength = Passwords.Strength(req.Password, PasswordContext(s));
            if (!strength.Acceptable) return Error(strength.Problem ?? "Choose a stronger password.");
            s.PasswordHash = await Passwords.HashAsync(req.Password!);
            s.PasswordSetAt = DateTime.UtcNow;
            var me = Caller.Of(ctx)?.SessionId;
            await db.AuthSessions.Where(x => x.Id != me).ExecuteDeleteAsync();
            sec.Audit(ctx, "password_changed", Caller.Session, true, (reset ? "reset through Google; " : "") + "other sessions signed out");
            await db.SaveChangesAsync();
            sec.ClearReset(ctx);
            return Results.Ok(new { ok = true });
        });

        g.MapPost("/2fa/start", async (SecurityService sec, RoadmapDbContext db) =>
        {
            var s = await sec.SettingsAsync();
            if (SecurityService.TwoFactorOn(s)) return Error("Two-step sign-in is already on.", 409);
            s.TotpSecret = Totp.NewSecret();
            s.TotpEnabledAt = null;
            s.TotpLastStep = 0;
            await db.SaveChangesAsync();
            return Results.Ok(new { secret = s.TotpSecret, uri = Totp.Uri(s.TotpSecret, s.GoogleEmail ?? "owner") });
        });

        g.MapPost("/2fa/confirm", async (CodeRequest req, HttpContext ctx, SecurityService sec, RoadmapDbContext db) =>
        {
            var s = await sec.SettingsAsync();
            if (SecurityService.TwoFactorOn(s)) return Error("Two-step sign-in is already on.", 409);
            if (s.TotpSecret is null) return Error("Start the setup first.");
            if (Totp.Match(s.TotpSecret, req.Code, 0) is not long step)
                return Error("That code didn't match. Check the time on your phone and try the next code.", 401);
            s.TotpEnabledAt = DateTime.UtcNow;
            s.TotpLastStep = step;
            var codes = await sec.NewRecoveryCodesAsync();
            // Every other session was opened on one factor; from now on that is not enough.
            var me = Caller.Of(ctx)?.SessionId;
            await db.AuthSessions.Where(x => x.Id != me).ExecuteDeleteAsync();
            await db.AuthSessions.Where(x => x.Id == me).ExecuteUpdateAsync(u => u.SetProperty(x => x.TwoFactor, true));
            sec.Audit(ctx, "two_factor_enabled", Caller.Session, true, "other sessions signed out");
            await db.SaveChangesAsync();
            return Results.Ok(new { recoveryCodes = codes });
        });

        g.MapPost("/2fa/disable", (CodeRequest req, HttpContext ctx, SecurityService sec, RoadmapDbContext db) =>
            WithSecondFactor(req, ctx, sec, db, async s =>
            {
                s.TotpSecret = null;
                s.TotpEnabledAt = null;
                s.TotpLastStep = 0;
                await db.AuthRecoveryCodes.ExecuteDeleteAsync();
                sec.Audit(ctx, "two_factor_disabled", Caller.Session, true);
                return new { ok = true };
            }));

        g.MapPost("/2fa/recovery-codes", (CodeRequest req, HttpContext ctx, SecurityService sec, RoadmapDbContext db) =>
            WithSecondFactor(req, ctx, sec, db, async _ =>
            {
                var codes = await sec.NewRecoveryCodesAsync();
                sec.Audit(ctx, "recovery_codes_replaced", Caller.Session, true);
                return new { recoveryCodes = codes };
            }));

        g.MapDelete("/sessions/{id:guid}", async (Guid id, HttpContext ctx, SecurityService sec, RoadmapDbContext db) =>
        {
            var n = await db.AuthSessions.Where(x => x.Id == id).ExecuteDeleteAsync();
            if (n == 0) return Results.NotFound();
            sec.Audit(ctx, "session_revoked", Caller.Session, true);
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        g.MapPost("/sessions/revoke-others", async (HttpContext ctx, SecurityService sec, RoadmapDbContext db) =>
        {
            var me = Caller.Of(ctx)?.SessionId;
            var n = await db.AuthSessions.Where(x => x.Id != me).ExecuteDeleteAsync();
            sec.Audit(ctx, "session_revoked", Caller.Session, true, $"{n} other session(s)");
            await db.SaveChangesAsync();
            return Results.Ok(new { revoked = n });
        });

        g.MapDelete("/apps/{id}", async (string id, HttpContext ctx, SecurityService sec, RoadmapDbContext db) =>
        {
            var name = (await db.OAuthClients.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id))?.Name;
            if (!await sec.RevokeAppAsync(id)) return Results.NotFound();
            sec.Audit(ctx, "app_revoked", Caller.Session, true, name);
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        g.MapPost("/keys", async (KeyRequest req, HttpContext ctx, SecurityService sec, RoadmapDbContext db, IEnumerable<McpServerTool> tools) =>
        {
            var name = (req.Name ?? "").Trim();
            if (name.Length == 0) return Error("Give the key a name, so you can tell later what uses it.");
            var level = Access.Parse(req.Access);
            if (level == AccessLevel.None) return Error("access must be read, write or admin.");
            if (req.ExpiresDays is int d && d is < 1 or > 3650) return Error("expiresDays must be between 1 and 3650, or left out for no expiry.");
            var known = tools.Select(t => t.ProtocolTool.Name).ToHashSet();
            var unknown = (req.Tools ?? []).Where(t => !known.Contains(t.Trim())).ToList();
            if (unknown.Count > 0) return Error($"No such MCP tool: {string.Join(", ", unknown)}.");
            var tooHigh = (req.Tools ?? []).Where(t => Access.ToolLevel(t.Trim()) > level).ToList();
            if (tooHigh.Count > 0) return Error($"{string.Join(", ", tooHigh)} needs more than {Access.Name(level)} access.");
            if ((req.Paths ?? []).Any(p => !p.Trim().StartsWith("/api/", StringComparison.Ordinal)))
                return Error("Each path must start with /api/.");
            var (key, plain) = await sec.CreateKeyAsync(name, level, req.ExpiresDays is int days ? TimeSpan.FromDays(days) : null, req.Tools, req.Paths);
            sec.Audit(ctx, "key_created", Caller.Session, true, $"{key.Name} ({Access.Name(level)})");
            await db.SaveChangesAsync();
            return Results.Ok(new { key = plain, details = KeyDto(key) });
        });

        g.MapDelete("/keys/{id:guid}", async (Guid id, HttpContext ctx, SecurityService sec, RoadmapDbContext db) =>
        {
            var key = await db.ApiKeys.FirstOrDefaultAsync(k => k.Id == id && k.RevokedAt == null);
            if (key is null) return Results.NotFound();
            key.RevokedAt = DateTime.UtcNow;
            sec.Audit(ctx, "key_revoked", Caller.Session, true, key.Name);
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        g.MapPost("/legacy", async (LegacyRequest req, HttpContext ctx, SecurityService sec, RoadmapDbContext db) =>
        {
            var s = await sec.SettingsAsync();
            s.LegacyAccess = req.On;
            sec.Audit(ctx, req.On ? "legacy_on" : "legacy_off", Caller.Session, true);
            await db.SaveChangesAsync();
            return Results.Ok(new { on = s.LegacyAccess });
        });

        g.MapGet("/audit", async (int? limit, RoadmapDbContext db) =>
        {
            var take = Math.Clamp(limit ?? 200, 1, 1000);
            var rows = await db.AuditEvents.AsNoTracking().OrderByDescending(a => a.Id).Take(take).ToListAsync();
            return Results.Ok(rows.Select(a => new { a.Id, a.At, a.Kind, a.Actor, a.Detail, a.Ok, a.Ip }));
        });
    }

    static IEnumerable<string?> PasswordContext(AuthSettings s) =>
        [s.GoogleEmail, s.GoogleEmail?.Split('@')[0]];

    static object KeyDto(ApiKey k) => new
    {
        k.Id, k.Name, k.Prefix, access = Access.Name(Access.LevelOf(k.Scopes)), tools = k.AllowedTools, paths = k.AllowedPaths,
        issuedByApp = k.IssuedByClientId is not null, k.CreatedAt, k.ExpiresAt, k.LastUsedAt,
    };

    /// <summary>Runs a change that must be proven with the second factor, under the same throttle as sign-in.</summary>
    static async Task<IResult> WithSecondFactor(CodeRequest req, HttpContext ctx, SecurityService sec, RoadmapDbContext db,
        Func<AuthSettings, Task<object>> change)
    {
        var s = await sec.SettingsAsync();
        if (!SecurityService.TwoFactorOn(s)) return Error("Two-step sign-in isn't on.", 409);
        if (sec.Throttle.LockedFor(SecurityService.SecondFactorDoor) is TimeSpan wait) return Error(Throttle.Wait(wait), 429);
        if (!await sec.CheckSecondFactorAsync(s, req.Code))
        {
            sec.Throttle.Fail(SecurityService.SecondFactorDoor);
            return Error("That code didn't match.", 401);
        }
        var result = await change(s);
        await db.SaveChangesAsync();
        return Results.Ok(result);
    }

    // ===== One-posting CV links =====

    /// <summary>
    /// A link to one posting's CV that works without a credential, for a limited time. It exists
    /// for the job-apply upload script, which runs inside an employer's application page: that
    /// page gets a link good for one PDF for a few hours, instead of a bearer token for the app.
    /// </summary>
    static void MapCvLinks(WebApplication app, OAuthServer.Settings oauth)
    {
        app.MapPost("/api/job-runs/postings/{postingId:guid}/cv/link", async (Guid postingId, CvLinkRequest? req,
            HttpContext ctx, SecurityService sec, RoadmapDbContext db) =>
        {
            var has = await db.JobPostings.AsNoTracking().AnyAsync(x => x.Id == postingId && (x.CvStorageKey != null || x.TailoredCvPdf != null));
            if (!has) return Results.NotFound();
            var life = TimeSpan.FromMinutes(Math.Clamp(req?.Minutes ?? 10, 1, 24 * 60));
            var ticket = sec.Signer.Sign("cv", new CvTicket(postingId), life);
            return Results.Ok(new { url = $"{OAuthServer.BaseUrl(ctx, oauth)}/api/public/cv/{ticket}", expiresAt = DateTime.UtcNow.Add(life) });
        }).RequireAuthorization();

        app.MapGet("/api/public/cv/{ticket}", async (string ticket, HttpContext ctx, SecurityService sec, RoadmapDbContext db, IBlobStore store) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            var t = sec.Signer.Verify<CvTicket>("cv", ticket);
            if (t is null) return Results.NotFound();
            var p = await db.JobPostings.AsNoTracking().Where(x => x.Id == t.Posting)
                .Select(x => new { x.CvStorageKey, Inline = x.CvStorageKey == null ? x.TailoredCvPdf : null })
                .FirstOrDefaultAsync();
            var pdf = p is null ? null : await BlobFiles.LoadAsync(store, p.CvStorageKey, p.Inline);
            return pdf is null ? Results.NotFound() : Results.File(pdf, "application/pdf", "cv.pdf");
        }).AllowAnonymous().RequireCors(PublicCorsPolicy);
    }
}
