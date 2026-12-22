using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace Roadmap.Api.Auth;

/// <summary>
/// Mints and checks the app's JWTs, on one signing key (<c>JWT_SECRET</c>): the access tokens the
/// OAuth server issues for /mcp, and the legacy 30-day REST token the password login returned
/// before sessions and API keys (still issued and accepted while legacy access is on).
/// </summary>
public sealed class TokenIssuer(string jwtSecret)
{
    public const int DefaultDays = 30;
    public const int MaxDays = 90;

    public SymmetricSecurityKey Key { get; } = new(Encoding.UTF8.GetBytes(jwtSecret));

    public (string Token, DateTime ExpiresAt) Issue(int days = DefaultDays)
    {
        days = Math.Clamp(days, 1, MaxDays);
        var expires = DateTime.UtcNow.AddDays(days);
        var descriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity([new Claim(ClaimTypes.Name, "owner")]),
            Expires = expires,
            SigningCredentials = new SigningCredentials(Key, SecurityAlgorithms.HmacSha256Signature)
        };
        var handler = new JwtSecurityTokenHandler();
        return (handler.WriteToken(handler.CreateToken(descriptor)), expires);
    }

    /// <summary>Lifetime of an OAuth access token for /mcp; the client refreshes it after that.</summary>
    public static readonly TimeSpan McpAccessLifetime = TimeSpan.FromHours(24);

    /// <summary>
    /// An OAuth access token for the MCP door. Same principal and key as <see cref="Issue"/>, but its
    /// audience is the MCP resource (RFC 8707), and /mcp accepts nothing else: a token minted for
    /// some other resource is refused there, as the MCP authorization spec requires.
    /// </summary>
    public string IssueMcpAccess(string resource, string clientId, string scope)
    {
        var descriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity([
                new Claim(ClaimTypes.Name, "owner"),
                new Claim("client_id", clientId),
                new Claim("scope", scope)]),
            Audience = resource,
            Expires = DateTime.UtcNow.Add(McpAccessLifetime),
            SigningCredentials = new SigningCredentials(Key, SecurityAlgorithms.HmacSha256Signature)
        };
        var handler = new JwtSecurityTokenHandler();
        return handler.WriteToken(handler.CreateToken(descriptor));
    }

    /// <summary>
    /// The connector and scope of an access token, or null unless it is one of ours, unexpired and
    /// issued for this MCP resource.
    /// </summary>
    public (string ClientId, string Scope)? ReadMcpAccess(string token, string resource)
    {
        try
        {
            var principal = new JwtSecurityTokenHandler { MapInboundClaims = false }.ValidateToken(token, new TokenValidationParameters
            {
                ValidateIssuer = false,
                ValidateAudience = true,
                ValidAudience = resource,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = Key,
                ClockSkew = TimeSpan.FromMinutes(1)
            }, out _);
            var client = principal.FindFirst("client_id")?.Value;
            return string.IsNullOrEmpty(client) ? null : (client, principal.FindFirst("scope")?.Value ?? "");
        }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// True for a legacy REST token: ours, unexpired, and with no audience. A token issued for
    /// the MCP resource carries one and is not a REST token, as a REST token is not an MCP one.
    /// </summary>
    public bool IsValidRestToken(string token)
    {
        try
        {
            new JwtSecurityTokenHandler { MapInboundClaims = false }.ValidateToken(token, new TokenValidationParameters
            {
                ValidateIssuer = false,
                ValidateAudience = false,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = Key,
                ClockSkew = TimeSpan.FromMinutes(1)
            }, out var validated);
            return validated is JwtSecurityToken jwt && !jwt.Audiences.Any();
        }
        catch (Exception) { return false; }
    }
}
