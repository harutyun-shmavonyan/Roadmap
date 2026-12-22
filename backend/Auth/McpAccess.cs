using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;

namespace Roadmap.Api.Auth;

/// <summary>
/// What a caller may do on /mcp, enforced where every tool call passes rather than in each tool:
/// <list type="bullet">
/// <item><c>tools/list</c> shows only the tools the caller's access level (and, for a limited API
/// key, its tool list) allows, each marked read-only or destructive so a client can ask before a
/// delete.</item>
/// <item><c>tools/call</c> refuses anything else, and writes one audit row per call: who, which
/// tool, whether it worked. Arguments are not recorded — they are the user's data.</item>
/// </list>
/// The caller is whoever the /mcp door let in (see Program.cs); none means <c>MCP_OPEN</c>, which
/// is local development and unrestricted.
/// </summary>
public static class McpAccess
{
    public static IMcpServerBuilder WithRoadmapAccess(this IMcpServerBuilder builder) => builder.WithRequestFilters(f =>
    {
        f.AddListToolsFilter(next => async (context, ct) =>
        {
            var result = await next(context, ct);
            var caller = Caller.Of(context.Services?.GetService<IHttpContextAccessor>()?.HttpContext);
            var visible = new List<Tool>();
            foreach (var tool in result.Tools)
            {
                var level = Access.ToolLevel(tool.Name);
                tool.Annotations ??= new ToolAnnotations();
                tool.Annotations.ReadOnlyHint = level == AccessLevel.Read;
                tool.Annotations.DestructiveHint = Access.IsDestructive(tool.Name);
                // Nothing here reaches outside Roadmap except the tools that fetch a URL.
                tool.Annotations.OpenWorldHint = tool.Name.EndsWith("_from_url", StringComparison.Ordinal);
                if (caller is null || caller.RefusalForTool(tool.Name) is null) visible.Add(tool);
            }
            result.Tools = visible;
            return result;
        });

        f.AddCallToolFilter(next => async (context, ct) =>
        {
            var http = context.Services?.GetService<IHttpContextAccessor>()?.HttpContext;
            var caller = Caller.Of(http);
            var tool = context.Params?.Name ?? "";
            var actor = caller?.Actor ?? "open";
            var ip = http is null ? null : SecurityService.Ip(http);
            var root = http?.RequestServices.GetRequiredService<IServiceScopeFactory>();

            Task Audit(bool ok, string? detail) => root is null ? Task.CompletedTask
                : SecurityService.AuditDetachedAsync(root, "mcp_tool", actor, ok, detail is null ? tool : $"{tool}: {detail}", ip);

            if (caller?.RefusalForTool(tool) is string refusal)
            {
                await Audit(false, "refused");
                return new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = refusal }] };
            }
            try
            {
                var result = await next(context, ct);
                await Audit(result.IsError != true, result.IsError == true ? "error" : null);
                return result;
            }
            catch (Exception)
            {
                await Audit(false, "error");
                throw;
            }
        });
    });
}
