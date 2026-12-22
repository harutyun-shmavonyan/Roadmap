using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using Roadmap.Api.Auth;
using Roadmap.Api.Data;

namespace Roadmap.Api.Mcp;

/// <summary>
/// Lets a session that reaches /mcp with full access obtain a short-lived key for the REST API,
/// so scripts that need /api/* (CV download, application PATCH, CV attach) run in a fresh
/// session that has the connector but nothing on disk.
///
/// What keeps this from being a way around the doors: the tool needs the <c>admin</c> access
/// level; the key it issues can read and write but never delete or touch sign-in settings; it
/// lasts at most a week; it is listed under Security → API keys and can be revoked there; and
/// removing the connector that issued it revokes it too.
/// </summary>
[McpServerToolType]
public sealed class AuthMcpTools(SecurityService security, RoadmapDbContext db, IHttpContextAccessor http)
{
    public const int DefaultDays = 1, MaxDays = 7;

    private static string J(object? v) => JsonSerializer.Serialize(v, new JsonSerializerOptions { WriteIndented = true });

    [McpServerTool(Name = "issue_api_token"), Description(
        "Issue a short-lived key for the REST API (/api/*). Use it as 'Authorization: Bearer <token>', or put it in " +
        "~/.config/roadmap/credentials.env as ROADMAP_TOKEN=<token> for the Finder job-apply / attach-cvs " +
        "scripts. The key can read and write but not delete. Default lifetime 1 day, maximum 7; it is listed in " +
        "Roadmap → Security → API keys, where it can be revoked. For a long-lived key, the owner creates one there. " +
        "Needs full (admin) access on this connection.")]
    public async Task<string> IssueApiToken(
        [Description("Lifetime in days, 1–7. Default 1.")] int days = DefaultDays,
        [Description("read or write. Default write.")] string access = "write")
    {
        days = Math.Clamp(days, 1, MaxDays);
        var level = Access.Parse(access);
        if (level is not (AccessLevel.Read or AccessLevel.Write)) level = AccessLevel.Write;
        var caller = Caller.Of(http.HttpContext);
        var actor = caller?.Actor ?? "open";
        var (key, plain) = await security.CreateKeyAsync($"Issued over MCP to {actor}", level, TimeSpan.FromDays(days),
            issuedByClientId: caller?.ClientId);
        security.Audit(http.HttpContext, "key_created", actor, true, $"{key.Name} ({Access.Name(level)}, {days} day(s))");
        await db.SaveChangesAsync();
        return J(new
        {
            token = plain,
            expiresAt = key.ExpiresAt,
            days,
            access = Access.Name(level),
            usage = "Authorization: Bearer <token> on /api/*, or ROADMAP_TOKEN=<token> in ~/.config/roadmap/credentials.env",
        });
    }
}
