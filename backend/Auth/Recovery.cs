using Microsoft.EntityFrameworkCore;
using Roadmap.Api.Data;
using Roadmap.Api.Entities;

namespace Roadmap.Api.Auth;

/// <summary>
/// The way back in when a sign-in factor is lost, for whoever controls the deployment. (A forgotten
/// password alone does not need it when Google sign-in is on: "Forgot password?" goes through Google.) Set <c>AUTH_RECOVERY</c> on the
/// service and redeploy:
/// <list type="bullet">
/// <item><c>totp</c> — turns two-step sign-in off (lost phone and recovery codes).</item>
/// <item><c>password</c> — forgets the in-app password, so <c>AUTH_PASSWORD</c> signs in again.</item>
/// <item><c>google</c> — forgets the bound Google account, so the allowed address can bind afresh.</item>
/// <item><c>all</c> — all three, and signs every browser out.</item>
/// </list>
/// A value is applied once: add a suffix after a colon (<c>totp:2</c>) to apply the same reset a
/// second time. Remove the variable afterwards.
/// </summary>
public static class Recovery
{
    public static async Task ApplyAsync(RoadmapDbContext db, AuthConfig cfg, ILogger log)
    {
        var settings = await db.AuthSettings.FirstOrDefaultAsync(a => a.Id == 1);
        if (settings is null)
        {
            settings = new AuthSettings { Id = 1 };
            db.AuthSettings.Add(settings);
        }

        var value = Environment.GetEnvironmentVariable("AUTH_RECOVERY")?.Trim();
        if (!string.IsNullOrEmpty(value) && value.Length <= 128 && value != settings.RecoveryApplied)
        {
            var what = value.Split(':')[0].ToLowerInvariant();
            var done = new List<string>();
            if (what is "totp" or "all")
            {
                settings.TotpSecret = null;
                settings.TotpEnabledAt = null;
                settings.TotpLastStep = 0;
                await db.AuthRecoveryCodes.ExecuteDeleteAsync();
                done.Add("two-step sign-in off");
            }
            if (what is "password" or "all")
            {
                settings.PasswordHash = null;
                settings.PasswordSetAt = null;
                done.Add("in-app password forgotten");
            }
            if (what is "google" or "all")
            {
                settings.GoogleSub = null;
                done.Add("Google account unbound");
            }
            if (what is "all")
            {
                await db.AuthSessions.ExecuteDeleteAsync();
                done.Add("all sessions ended");
            }
            settings.RecoveryApplied = value;
            if (done.Count > 0)
            {
                db.AuditEvents.Add(new AuditEvent { Kind = "recovery", Actor = "deployment", Detail = string.Join("; ", done) });
                log.LogWarning("AUTH_RECOVERY applied: {What}. Remove the variable now.", string.Join("; ", done));
            }
            else log.LogWarning("AUTH_RECOVERY={Value} is not one of totp, password, google, all; nothing was reset.", value);
        }

        // The audit log is for looking back a season, not forever.
        var cutoff = DateTime.UtcNow.AddDays(-180);
        await db.AuditEvents.Where(a => a.At < cutoff).ExecuteDeleteAsync();
        await db.SaveChangesAsync();

        if (settings.PasswordHash is null && cfg.BootstrapPassword is null && cfg.Google is null)
            log.LogCritical("Nobody can sign in: no password is set in the app, AUTH_PASSWORD is not set, and Google sign-in " +
                            "(GOOGLE_CLIENT_ID, GOOGLE_CLIENT_SECRET, GOOGLE_ALLOWED_EMAIL) is not configured.");
        if (cfg.McpOpen)
            log.LogWarning("MCP_OPEN=true: /mcp is open to anyone who can reach this server.");
    }
}
