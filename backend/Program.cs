using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Roadmap.Api.Auth;
using Roadmap.Api.Data;
using Roadmap.Api.Endpoints;
using Roadmap.Api.Mcp;
using Roadmap.Api.Seeding;
using Roadmap.Api.Storage;

var builder = WebApplication.CreateBuilder(args);

// Railway provides PORT env var
var port = Environment.GetEnvironmentVariable("PORT") ?? "5000";
builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

// Allow large uploads (article images, CV PDFs) on both the multipart endpoints and the /mcp
// JSON-RPC body (where images ride as base64, ~33% larger). Kestrel's default cap is 30 MB;
// raise it so full-resolution photos fit. Per-endpoint checks still enforce per-file limits.
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 64L * 1024 * 1024);

// Sign-in configuration, from variables only. Outside local development nothing falls back to a
// built-in value: a deploy that lost JWT_SECRET must stop, not run on a key that is in this
// (public) repository.
static string? Env(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : null;
var dev = builder.Environment.IsDevelopment();
var onRailway = Env("RAILWAY_PROJECT_ID") is not null || Env("RAILWAY_SERVICE_ID") is not null || Env("RAILWAY_ENVIRONMENT_ID") is not null;
var jwtSecret = Env("JWT_SECRET");
// 32 bytes is what HS256 itself demands of its key, so any secret that signs tokens today passes.
if (jwtSecret is null || System.Text.Encoding.UTF8.GetByteCount(jwtSecret) < 32)
{
    if (!dev)
        throw new InvalidOperationException(
            "JWT_SECRET must be set to a random value of at least 32 bytes. " +
            "(Only ASPNETCORE_ENVIRONMENT=Development runs without one.)");
    jwtSecret = "roadmap-dev-secret-key-min-32-chars!!";
}
// MCP_OPEN=true leaves /mcp open to anyone with the URL. It is for a local machine and CI; on
// Railway it is ignored, whatever the variable says.
var authConfig = AuthConfig.FromEnvironment(allowOpenMcp: !onRailway);
if (dev && authConfig.BootstrapPassword is null) authConfig = authConfig with { BootstrapPassword = "changeme" };
var oauth = OAuthServer.Settings.FromEnvironment();

// Support DATABASE_URL env var (Railway Postgres format)
var connStr = Environment.GetEnvironmentVariable("DATABASE_URL");
if (!string.IsNullOrEmpty(connStr))
{
    if (connStr.StartsWith("postgres://") || connStr.StartsWith("postgresql://"))
    {
        var uri = new Uri(connStr);
        var userInfo = uri.UserInfo.Split(':');
        connStr = $"Host={uri.Host};Port={uri.Port};Database={uri.AbsolutePath.TrimStart('/')};Username={userInfo[0]};Password={userInfo[1]};SSL Mode=Require;Trust Server Certificate=true;Pooling=true;Minimum Pool Size=0;Maximum Pool Size=5;Connection Idle Lifetime=30;Connection Pruning Interval=10";
    }
}
else
{
    connStr = builder.Configuration.GetConnectionString("Default");
}

builder.Services.AddDbContext<RoadmapDbContext>(options => options.UseNpgsql(connStr));

// File storage: the Railway bucket when BLOB_* is set (see Storage/BlobStore.cs), else Postgres as
// before — so the app runs, and keeps writing files, whether or not the bucket is wired yet.
var blobSettings = BlobSettings.FromEnvironment();
builder.Services.AddSingleton(blobSettings);
builder.Services.AddSingleton<IBlobStore>(blobSettings.Complete
    ? new S3BlobStore(blobSettings)
    : new DisabledBlobStore(blobSettings.Prefix));
builder.Services.AddHostedService<BlobMaintenanceService>();

// HttpClient for server-side image fetches (add_article_image_from_url MCP tool).
builder.Services.AddHttpClient();
builder.Services.AddScoped<Roadmap.Api.Reading.ReadingService>();

// Portfolio tab: market data (Polygon end-of-day, ECB rates, optional Finnhub live quotes). The
// clients and their rate gate are singletons; the worker fills history and fetches each day's closes.
builder.Services.AddSingleton(Roadmap.Api.Investing.MarketDataSettings.FromEnvironment());
builder.Services.AddSingleton<Roadmap.Api.Investing.PolygonClient>();
builder.Services.AddSingleton<Roadmap.Api.Investing.FinnhubClient>();
builder.Services.AddSingleton<Roadmap.Api.Investing.PriceSheetClient>();
builder.Services.AddSingleton<Roadmap.Api.Investing.MarketData>();
builder.Services.AddHostedService<Roadmap.Api.Investing.MarketDataService>();
builder.Services.AddHostedService<Roadmap.Api.Research.PublicFeeds>();
builder.Services.AddHostedService<Roadmap.Api.Research.OpportunityCollector>();

builder.Services.AddHttpContextAccessor();
builder.Services.AddMcpServer()
    .WithHttpTransport(o => o.Stateless = true)
    .WithToolsFromAssembly(typeof(RoadmapMcpTools).Assembly)
    .WithRoadmapAccess(); // per-tool access levels and the audit row for each call (Auth/McpAccess.cs)

// Sign-in and access (Auth/). One scheme answers "who is this" for /api and the OAuth pages:
// a browser session cookie, an API key, or — while legacy access is on — an old bearer JWT.
var issuer = new TokenIssuer(jwtSecret);
builder.Services.AddSingleton(issuer);
builder.Services.AddSingleton(new Signer(jwtSecret));
builder.Services.AddSingleton<Throttle>();
builder.Services.AddSingleton(authConfig);
builder.Services.AddSingleton(oauth);
builder.Services.AddSingleton<GoogleSignIn>();
builder.Services.AddScoped<SecurityService>();
builder.Services.AddAuthentication(RoadmapAuthHandler.Scheme)
    .AddScheme<AuthenticationSchemeOptions, RoadmapAuthHandler>(RoadmapAuthHandler.Scheme, null);
builder.Services.AddAuthorization(o =>
{
    // Closed unless opened: a route that says nothing about sign-in needs one. Until 2026-12-22
    // the default was open, and eleven groups that never asked (tasks, nodes, sprints, habits,
    // work logs…) answered anyone who knew a roadmap id — one of which is a constant in Seeding/.
    // The few public routes (sign-in, OAuth, the SPA shell, /mcp with its own door) say AllowAnonymous.
    o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
    // The Security tab's endpoints: a signed-in browser only, so no key or token can mint another.
    o.AddPolicy(AuthEndpoints.SessionPolicy, p => p.RequireClaim("caller", Caller.Session));
});

// No cross-origin access to the API. The app is served from this origin, and scripts send a key,
// not a browser. The one exception is a one-posting CV link, which is fetched from inside an
// employer's application page and carries its own short-lived ticket.
builder.Services.AddCors(options =>
    options.AddPolicy(AuthEndpoints.PublicCorsPolicy, policy => policy.AllowAnyOrigin().WithMethods("GET")));

// A flood guard on the doors that answer strangers, per caller address. It is not what stops
// password guessing — the address is the caller's to forge — that is Throttle, which is global.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
    {
        var path = ctx.Request.Path;
        var who = SecurityService.Ip(ctx) ?? "unknown";
        if (path.StartsWithSegments("/oauth/register"))
            return RateLimitPartition.GetFixedWindowLimiter("register:" + who,
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromHours(1) });
        if (path.StartsWithSegments("/oauth") || path.StartsWithSegments("/api/auth") || path.StartsWithSegments("/auth")
            || path.StartsWithSegments("/api/public"))
            return RateLimitPartition.GetFixedWindowLimiter("door:" + who,
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 300, Window = TimeSpan.FromMinutes(1) });
        return RateLimitPartition.GetNoLimiter("none");
    });
});

var app = builder.Build();

// Auto-migrate on startup
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<RoadmapDbContext>();
    await db.Database.MigrateAsync();
    await SeedData.SeedDemoRoadmap(db);
    await SeedData.SeedMeals(db);
    await Recovery.ApplyAsync(db, authConfig, app.Logger);
}

// Headers every response carries. The Content-Security-Policy is deliberately short: articles and
// newsletters are shown in sandboxed frames that inherit it, and their own scripts and styles have
// to keep working there — the sandbox, not this policy, is what contains them.
app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h.XContentTypeOptions = "nosniff";
    h.XFrameOptions = "DENY";
    h["Referrer-Policy"] = "same-origin";
    h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=(), usb=()";
    h.ContentSecurityPolicy = "object-src 'none'; frame-ancestors 'none'";
    if (OAuthServer.BaseUrl(ctx, oauth).StartsWith("https://", StringComparison.Ordinal))
        h.StrictTransportSecurity = "max-age=31536000; includeSubDomains";
    await next();
});

app.UseRateLimiter();
app.UseCors();

// Serve frontend static files. index.html must never be cached: it names the hashed bundle, and
// a browser holding an old copy keeps loading the old app after a deploy (seen 2026-10-19). The
// hashed assets, by contrast, change name whenever their content does, so they can be cached for
// a year and marked immutable.
var staticFiles = new StaticFileOptions
{
    OnPrepareResponse = ctx =>
    {
        var headers = ctx.Context.Response.Headers;
        if (ctx.Context.Request.Path.StartsWithSegments("/assets"))
            headers.CacheControl = "public, max-age=31536000, immutable";
        else
            headers.CacheControl = "no-cache";
    }
};
app.UseDefaultFiles();
app.UseStaticFiles(staticFiles);

app.UseAuthentication();
app.UseAuthorization();

// What the caller may do on /api, after who they are is known.
// - A browser session can do everything, so a request that changes something must come from the
//   app's own pages: the cookie is SameSite=Lax, and this is the second lock (the Origin header,
//   which a browser sets and a page cannot forge).
// - An API key or legacy token is held to its access level and, for a limited key, its paths.
app.Use(async (ctx, next) =>
{
    var caller = Caller.Of(ctx);
    var req = ctx.Request;
    if (caller is not null && req.Path.StartsWithSegments("/api"))
    {
        string? refusal = null;
        if (!caller.IsSession) refusal = caller.RefusalForRequest(req.Method, req.Path);
        else if (Access.MethodLevel(req.Method) != AccessLevel.Read && !SameOrigin(ctx))
            refusal = "Cross-site request refused.";
        if (refusal is not null)
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            await ctx.Response.WriteAsJsonAsync(new { error = refusal });
            return;
        }
    }
    await next();
});

bool SameOrigin(HttpContext ctx)
{
    var origin = ctx.Request.Headers.Origin.ToString();
    if (origin.Length > 0)
    {
        if (string.Equals(origin, OAuthServer.BaseUrl(ctx, oauth), StringComparison.OrdinalIgnoreCase)) return true;
        // The Vite dev server proxies /api from its own port.
        return dev && Uri.TryCreate(origin, UriKind.Absolute, out var o) && o.IsLoopback;
    }
    var site = ctx.Request.Headers["Sec-Fetch-Site"].ToString();
    return site.Length == 0 || site is "same-origin" or "none";
}

// Sign-in, the Security tab's endpoints, Google, one-posting CV links.
app.MapAuthEndpoints(oauth);

// All roadmap endpoints require auth
app.MapRoadmapEndpoints();
app.MapCourseEndpoints();
app.MapExperienceEndpoints();
app.MapFoodLogEndpoints();
app.MapFlashcardEndpoints();
app.MapSignalEndpoints();
app.MapStorageEndpoints();
app.MapReadingEndpoints();
app.MapPortfolioEndpoints();
app.MapResearchEndpoints();

// OAuth for the MCP door: discovery, client registration, the consent page and the token endpoint.
app.MapOAuthEndpoints(oauth, issuer);

// MCP endpoint. Three keys open it: an OAuth access token issued for this resource (a connector
// that signed in), an API key, or — while legacy access is on — MCP_SECRET. None is ever read from
// the URL (query strings end up in logs and proxies, and the MCP spec forbids tokens there) and a
// browser session cookie does not count here. Who came in is left for the tool filters.
app.MapMcp("/mcp").AddEndpointFilter(async (ctx, next) =>
{
    if (authConfig.McpOpen) return await next(ctx);
    var http = ctx.HttpContext;
    var caller = await http.RequestServices.GetRequiredService<SecurityService>().AuthenticateAsync(http, mcp: true);
    if (caller is not null)
    {
        http.Items[Caller.ItemKey] = caller;
        return await next(ctx);
    }
    // The challenge names the protected-resource metadata, which is how a connector finds the sign-in.
    var presented = http.Request.Headers.Authorization.Count > 0 || http.Request.Headers.ContainsKey("X-Api-Key");
    http.Response.Headers.WWWAuthenticate = OAuthServer.Challenge(http, oauth, presented);
    return Results.Unauthorized();
}).AllowAnonymous(); // the filter above is this route's door

// An /api path nothing answers is a 404 (401 to a stranger) — not the app shell below, which a
// script would read as "200 OK" for a route that does not exist.
app.Map("/api/{**rest}", () => Results.NotFound());

// SPA fallback — any non-API, non-file request serves index.html
app.MapFallbackToFile("index.html", staticFiles).AllowAnonymous(); // same headers on the SPA fallback

app.Run();
