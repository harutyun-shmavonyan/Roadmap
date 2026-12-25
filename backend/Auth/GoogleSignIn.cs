using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace Roadmap.Api.Auth;

/// <summary>
/// Sign in with Google (OpenID Connect, authorization code with PKCE), done on the server: the
/// browser only ever carries a one-time code. Roadmap stays its own authority — Google proves who
/// is at the keyboard, and Roadmap then issues its own session; a Google token is never used as a
/// Roadmap credential or passed on.
///
/// The ID token is checked in full: signature against Google's published keys, issuer, audience
/// (this app's client id), expiry, the nonce of this sign-in, and a verified email. Only
/// <see cref="GoogleConfig.AllowedEmail"/> is let in, and the account's stable id is bound on its
/// first sign-in, so a different account that later acquires the same address is still refused.
/// </summary>
public sealed class GoogleSignIn(AuthConfig cfg, IHttpClientFactory http)
{
    public bool Enabled => cfg.Google is not null;

    /// <summary>What must survive the round trip to Google, kept in a signed, HttpOnly cookie.</summary>
    public sealed record Trip(string State, string Nonce, string Verifier, string? Return, bool Reset = false);

    public sealed record Identity(string Sub, string Email);

    ConfigurationManager<OpenIdConnectConfiguration>? _discovery;

    Task<OpenIdConnectConfiguration> DiscoveryAsync(CancellationToken ct)
    {
        var g = cfg.Google!;
        _discovery ??= new ConfigurationManager<OpenIdConnectConfiguration>(
            g.Issuer + "/.well-known/openid-configuration",
            new OpenIdConnectConfigurationRetriever(),
            new HttpDocumentRetriever(http.CreateClient()) { RequireHttps = g.Issuer.StartsWith("https://", StringComparison.Ordinal) });
        return _discovery.GetConfigurationAsync(ct);
    }

    public static Trip NewTrip(string? returnTo, bool reset = false) =>
        new(Secrets.RandomToken(24), Secrets.RandomToken(24), Secrets.RandomToken(48), returnTo, reset);

    public async Task<string> AuthorizeUrlAsync(Trip trip, string redirectUri, CancellationToken ct)
    {
        var g = cfg.Google!;
        var d = await DiscoveryAsync(ct);
        var challenge = Secrets.Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(trip.Verifier)));
        var q = new Dictionary<string, string>
        {
            ["response_type"] = "code", ["client_id"] = g.ClientId, ["redirect_uri"] = redirectUri,
            ["scope"] = "openid email", ["state"] = trip.State, ["nonce"] = trip.Nonce,
            ["code_challenge"] = challenge, ["code_challenge_method"] = "S256", ["login_hint"] = g.AllowedEmail,
        };
        // A reset is worth a deliberate click at Google, not a silent pass on an open Google session.
        if (trip.Reset) q["prompt"] = "select_account";
        return d.AuthorizationEndpoint + (d.AuthorizationEndpoint.Contains('?') ? '&' : '?') +
               string.Join('&', q.Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value)}"));
    }

    /// <summary>Swaps the code for an ID token and checks it. The error is a short code for the sign-in screen.</summary>
    public async Task<(Identity? Identity, string? Error)> RedeemAsync(string code, Trip trip, string redirectUri, CancellationToken ct)
    {
        var g = cfg.Google!;
        var d = await DiscoveryAsync(ct);
        using var res = await http.CreateClient().PostAsync(d.TokenEndpoint, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirectUri,
            ["client_id"] = g.ClientId, ["client_secret"] = g.ClientSecret, ["code_verifier"] = trip.Verifier,
        }), ct);
        if (!res.IsSuccessStatusCode) return (null, "google_exchange");
        string? idToken;
        try
        {
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            idToken = doc.RootElement.TryGetProperty("id_token", out var t) ? t.GetString() : null;
        }
        catch (JsonException) { return (null, "google_exchange"); }
        if (string.IsNullOrEmpty(idToken)) return (null, "google_exchange");

        System.Security.Claims.ClaimsPrincipal principal;
        try
        {
            principal = new JwtSecurityTokenHandler { MapInboundClaims = false }.ValidateToken(idToken, new TokenValidationParameters
            {
                // Google's discovery names the https form; its tokens have used the bare host too.
                ValidIssuers = [g.Issuer, g.Issuer.Replace("https://", "", StringComparison.Ordinal)],
                ValidAudience = g.ClientId,
                IssuerSigningKeys = d.SigningKeys,
                ValidateIssuerSigningKey = true,
                RequireSignedTokens = true,
                ValidateLifetime = true,
                ClockSkew = TimeSpan.FromMinutes(2),
            }, out _);
        }
        catch (SecurityTokenSignatureKeyNotFoundException)
        {
            _discovery?.RequestRefresh(); // Google rotated its keys; the next sign-in fetches them
            return (null, "google_token");
        }
        catch (Exception) { return (null, "google_token"); }

        string? Claim(string name) => principal.FindFirst(name)?.Value;
        if (!Secrets.FixedTimeEquals(Claim("nonce"), trip.Nonce)) return (null, "google_token");
        var sub = Claim("sub");
        var email = Claim("email");
        if (string.IsNullOrEmpty(sub) || string.IsNullOrEmpty(email)) return (null, "google_token");
        if (!string.Equals(Claim("email_verified"), "true", StringComparison.OrdinalIgnoreCase)) return (null, "google_unverified");
        if (!string.Equals(email, g.AllowedEmail, StringComparison.OrdinalIgnoreCase)) return (null, "google_account");
        return (new Identity(sub, email), null);
    }
}
