using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Roadmap.Api.Data;
using Roadmap.Api.Investing;

namespace Roadmap.Api.Research;

// Only a fixed catalog of public URLs is fetched. Never derive requests from portfolio data.
public sealed class PublicFeeds(IServiceScopeFactory scopes, MarketDataSettings settings,
    ILogger<PublicFeeds> log) : BackgroundService
{
    public sealed class Snapshot
    {
        public string Feed { get; set; } = "";
        public DateTime Checked { get; set; }
        public DateTime? Fetched { get; set; }
        public string? Payload { get; set; }
        public string? Failure { get; set; }
    }

    public static async Task<Dictionary<string,Snapshot>> Read(RoadmapDbContext db) =>
        (await db.Database.SqlQuery<Snapshot>($"""
            SELECT feed AS "Feed", checked_at AS "Checked", fetched AS "Fetched",
                   payload AS "Payload", failure AS "Failure" FROM research_feeds
            """).ToListAsync()).ToDictionary(x => x.Feed);

    public static async Task<byte[]> Download(HttpClient client, string url, CancellationToken ct)
    {
        for (int i = 0; ; i++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            try { return await client.GetByteArrayAsync(url, timeout.Token); }
            catch (Exception e) when (i == 0 && !ct.IsCancellationRequested &&
                e is OperationCanceledException or HttpRequestException { StatusCode: null or HttpStatusCode.RequestTimeout or >= HttpStatusCode.InternalServerError })
            {
                await Task.Delay(2000, ct);
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (!settings.Background) return;
        using var http = new HttpClient(new HttpClientHandler {
            AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All
        }) { MaxResponseContentBufferSize = 16_000_000 };
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", settings.UserAgent);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<RoadmapDbContext>();
                var saved = await Read(db);
                foreach (var key in FundData.Urls.Keys.Prepend("annual").Prepend("sec"))
                {
                    if (saved.TryGetValue(key, out var last) &&
                        last.Checked.AddHours(last.Failure == null ? 6 : 1) > DateTime.UtcNow &&
                        // Refresh an older annual snapshot once to populate the cash-flow screen.
                        (key!="annual" || last.Failure!=null || last.Payload?.Contains("\"operatingCash\"")==true)) continue;
                    string? payload = null, failure = null;
                    try
                    {
                        payload = key switch {
                            "sec" => await CompanyScreen.Quarterly(http, ct),
                            "annual" => CompanyScreen.Annual(await Download(http, CompanyScreen.AnnualUrl, ct)),
                            _ => JsonSerializer.Serialize(FundData.Parse(key, await Download(http, FundData.Urls[key], ct)))
                        };
                        if (last?.Payload != null && FundData.Urls.ContainsKey(key) &&
                            JsonSerializer.Deserialize<FundData>(payload)!.AsOf < JsonSerializer.Deserialize<FundData>(last.Payload)!.AsOf)
                            throw new InvalidDataException("Provider date regressed");
                    }
                    catch (Exception e) when (!ct.IsCancellationRequested && e is not OutOfMemoryException)
                    {
                        payload = null;
                        failure = e is HttpRequestException { StatusCode: {} code } ? $"HTTP {(int)code}" : e.GetType().Name;
                        log.LogWarning("Research feed {Key} failed ({Reason}). Retaining prior snapshot.", key, failure);
                    }
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO research_feeds(feed,checked_at,fetched,payload,failure)
                        VALUES ({key}, now(), CASE WHEN {payload != null} THEN now() END, {payload}, {failure})
                        ON CONFLICT (feed) DO UPDATE SET checked_at=now(), failure=excluded.failure,
                          fetched=coalesce(excluded.fetched,research_feeds.fetched),
                          payload=coalesce(excluded.payload,research_feeds.payload)
                        """, ct);
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested && e is not OutOfMemoryException)
            {
                log.LogWarning("Feed refresh interrupted ({Kind})", e.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromMinutes(15), ct);
        }
    }
}
