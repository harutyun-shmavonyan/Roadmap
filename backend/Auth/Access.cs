using System.Security.Claims;

namespace Roadmap.Api.Auth;

/// <summary>
/// What a caller may do, as three nested levels. An OAuth connector is granted one on the consent
/// page, an API key carries one, and every MCP tool and REST request needs one:
/// <list type="bullet">
/// <item><c>roadmap:read</c> — look at everything, change nothing.</item>
/// <item><c>roadmap:write</c> — also create and edit.</item>
/// <item><c>roadmap:admin</c> — also delete, run storage maintenance and issue API keys.</item>
/// </list>
/// The pre-2026-12 scope <c>roadmap</c> meant everything, and a connector that holds it keeps
/// everything.
/// </summary>
public enum AccessLevel { None = 0, Read = 1, Write = 2, Admin = 3 }

public static class Access
{
    public const string ReadScope = "roadmap:read", WriteScope = "roadmap:write", AdminScope = "roadmap:admin";
    public const string LegacyScope = "roadmap";
    public static readonly string[] Scopes = [ReadScope, WriteScope, AdminScope];

    public static string ScopeString(AccessLevel level) => level switch
    {
        AccessLevel.Admin => $"{ReadScope} {WriteScope} {AdminScope}",
        AccessLevel.Write => $"{ReadScope} {WriteScope}",
        AccessLevel.Read => ReadScope,
        _ => "",
    };

    public static AccessLevel LevelOf(string? scope)
    {
        var level = AccessLevel.None;
        foreach (var s in (scope ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var l = s switch
            {
                LegacyScope or AdminScope => AccessLevel.Admin,
                WriteScope => AccessLevel.Write,
                ReadScope => AccessLevel.Read,
                _ => AccessLevel.None,
            };
            if (l > level) level = l;
        }
        return level;
    }

    public static AccessLevel Parse(string? name) => (name ?? "").Trim().ToLowerInvariant() switch
    {
        "read" => AccessLevel.Read,
        "write" => AccessLevel.Write,
        "admin" or "full" => AccessLevel.Admin,
        _ => AccessLevel.None,
    };

    public static string Name(AccessLevel level) => level switch
    {
        AccessLevel.Admin => "admin", AccessLevel.Write => "write", AccessLevel.Read => "read", _ => "none",
    };

    // ===== MCP tools =====

    /// <summary>
    /// Tools that read by their name but write: starting a flashcard session parks overflow prompts.
    /// </summary>
    static readonly HashSet<string> WritesDespiteName = ["get_due_flashcard_prompts"];
    static readonly HashSet<string> ReadsDespiteName = ["storage_status"];
    static readonly HashSet<string> AdminTools = ["issue_api_token", "run_storage_maintenance"];

    /// <summary>
    /// The level a tool needs, from its name: <c>get_</c>/<c>list_</c>/<c>search_</c> read,
    /// <c>delete_</c> and the two housekeeping tools are admin, everything else writes. A new tool
    /// is classified by the same rule the day it is added; one that breaks the rule goes in the
    /// sets above.
    /// </summary>
    public static AccessLevel ToolLevel(string tool)
    {
        if (AdminTools.Contains(tool) || tool.StartsWith("delete_", StringComparison.Ordinal)) return AccessLevel.Admin;
        if (WritesDespiteName.Contains(tool)) return AccessLevel.Write;
        if (ReadsDespiteName.Contains(tool)) return AccessLevel.Read;
        return tool.StartsWith("get_", StringComparison.Ordinal) || tool.StartsWith("list_", StringComparison.Ordinal)
            || tool.StartsWith("search_", StringComparison.Ordinal) ? AccessLevel.Read : AccessLevel.Write;
    }

    /// <summary>Removes something for good: the hint a client uses to ask before running it.</summary>
    public static bool IsDestructive(string tool) =>
        tool.StartsWith("delete_", StringComparison.Ordinal) || tool is "run_storage_maintenance";

    // ===== REST =====

    /// <summary>GET reads, DELETE needs admin, every other method writes.</summary>
    public static AccessLevel MethodLevel(string method) =>
        HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) ? AccessLevel.Read
        : HttpMethods.IsDelete(method) ? AccessLevel.Admin
        : AccessLevel.Write;
}

/// <summary>
/// Who is on the other end of a request, however they proved it: a signed-in browser, an OAuth
/// connector, an API key, or one of the legacy credentials.
/// </summary>
public sealed record Caller(string Kind, string Actor, AccessLevel Level)
{
    public const string Session = "session", App = "app", Key = "key", Legacy = "legacy", Open = "open";

    public Guid? SessionId { get; init; }
    public string? ClientId { get; init; }
    public Guid? KeyId { get; init; }
    /// <summary>Empty = every tool the level allows.</summary>
    public IReadOnlyList<string> AllowedTools { get; init; } = [];
    /// <summary>Empty = every path the level allows.</summary>
    public IReadOnlyList<string> AllowedPaths { get; init; } = [];

    public const string ItemKey = "roadmap.caller";

    public static Caller? Of(HttpContext? ctx) => ctx?.Items[ItemKey] as Caller;

    public bool IsSession => Kind == Session;

    /// <summary>Null when allowed; otherwise why not, in words the caller can act on.</summary>
    public string? RefusalForTool(string tool)
    {
        var need = Access.ToolLevel(tool);
        if (Level < need)
            return $"This connection has {Access.Name(Level)} access and '{tool}' needs {Access.Name(need)}. " +
                   (Kind == App
                       ? "Reconnect the Roadmap connector and choose a higher access level on the sign-in page."
                       : "Use a key with a higher access level (Roadmap → Security → API keys).");
        if (AllowedTools.Count > 0 && !AllowedTools.Contains(tool))
            return $"This key is limited to: {string.Join(", ", AllowedTools)}. '{tool}' is not one of them.";
        return null;
    }

    public string? RefusalForRequest(string method, PathString path)
    {
        var need = Access.MethodLevel(method);
        if (Level < need)
            return $"This credential has {Access.Name(Level)} access; {method} needs {Access.Name(need)}.";
        // /api/auth/check is how a script asks "is my key still good"; every key may ask.
        if (AllowedPaths.Count > 0 && !path.StartsWithSegments("/api/auth")
            && !AllowedPaths.Any(p => path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase)))
            return $"This key is limited to: {string.Join(", ", AllowedPaths)}.";
        return null;
    }

    public ClaimsPrincipal ToPrincipal(string scheme)
    {
        var id = new ClaimsIdentity(scheme);
        id.AddClaim(new Claim(ClaimTypes.Name, "owner"));
        id.AddClaim(new Claim("caller", Kind));
        return new ClaimsPrincipal(id);
    }
}
