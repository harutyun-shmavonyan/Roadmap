using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Roadmap.Api.Auth;

/// <summary>
/// The one authentication scheme for <c>/api</c> and the OAuth pages: a browser session cookie, an
/// API key, or (while legacy access is on) a pre-2026-12 bearer JWT. Who it found is left in
/// <see cref="Caller"/> for the access check that follows. <c>/mcp</c> is not handled here — its
/// own filter resolves the caller, because a session cookie must never open that door.
/// </summary>
public sealed class RoadmapAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger,
    UrlEncoder encoder, SecurityService security) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string Scheme = "Roadmap";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (Request.Path.StartsWithSegments("/mcp")) return AuthenticateResult.NoResult();
        var caller = await security.AuthenticateAsync(Context, mcp: false);
        if (caller is null) return AuthenticateResult.NoResult();
        Context.Items[Caller.ItemKey] = caller;
        return AuthenticateResult.Success(new AuthenticationTicket(caller.ToPrincipal(Scheme), Scheme));
    }
}
