using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Xml;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Roadmap.Api.Data;
using Roadmap.Api.Entities;

namespace Roadmap.Api.Investing;

/// <summary>
/// Where the Portfolio tab's prices come from. The rule is Screener's (docs/DATA_POLICY.md there):
/// documented access or nothing, every request says who is calling, rate limits are configured.
///
/// <list type="bullet">
/// <item><b>Polygon.io</b> (own key, free plan): end-of-day closes for every US stock and ETF in one
/// call per date, two years of split-adjusted history per symbol, splits, the ticker directory.
/// Five requests a minute. No intraday on that plan.</item>
/// <item><b>ECB</b> euro reference rates (public): currency conversion, one fix a day.</item>
/// <item><b>Finnhub</b> (optional, own key): the price right now for US symbols, sixty requests a
/// minute.</item>
/// <item><b>The price sheet</b> (optional, <c>PRICE_SHEET_CSV_URL</c>): a Google Sheet of the user's own,
/// one row per ticker with <c>GOOGLEFINANCE</c> formulas, read as CSV in one request. Current
/// prices for every listing Google covers, no key. See <see cref="PriceSheetClient"/>.</item>
/// </list>
///
/// Nothing here is on a page's critical path: every close is stored, so the tab renders from
/// Postgres whether or not a provider answers, and an instrument no provider covers is priced by hand.
/// </summary>
public sealed record MarketDataSettings(
    string? PolygonKey, string PolygonBaseUrl, string? FinnhubKey, string FinnhubBaseUrl,
    string EcbBaseUrl, string UserAgent, bool Background, string? PriceSheetCsvUrl = null)
{
    public bool HasSheet => !string.IsNullOrWhiteSpace(PriceSheetCsvUrl);
    /// <summary>Some source gives the price during the session, not only the last close.</summary>
    public bool HasLive => HasFinnhub || HasSheet;

    /// <summary>The sheet's own address, for a person to open: the CSV export URL names the same document.</summary>
    public string? PriceSheetEditUrl
    {
        get
        {
            if (!HasSheet) return null;
            var m = System.Text.RegularExpressions.Regex.Match(PriceSheetCsvUrl!, @"/spreadsheets/d/([A-Za-z0-9_-]+)");
            return m.Success ? $"https://docs.google.com/spreadsheets/d/{m.Groups[1].Value}/edit" : null;
        }
    }

    public bool HasPolygon => !string.IsNullOrWhiteSpace(PolygonKey);
    public bool HasFinnhub => !string.IsNullOrWhiteSpace(FinnhubKey);
    /// <summary>Some provider can price a US ticker: new instruments are priced automatically rather than by hand.</summary>
    public bool HasAny => HasPolygon || HasFinnhub || HasSheet;

    public static MarketDataSettings FromEnvironment()
    {
        static string? Env(string name)
        {
            var v = Environment.GetEnvironmentVariable(name);
            return string.IsNullOrWhiteSpace(v) ? null : v.Trim();
        }
        return new MarketDataSettings(
            Env("POLYGON_API_KEY"),
            (Env("POLYGON_BASE_URL") ?? "https://api.polygon.io").TrimEnd('/'),
            Env("FINNHUB_API_KEY"),
            (Env("FINNHUB_BASE_URL") ?? "https://finnhub.io/api/v1").TrimEnd('/'),
            (Env("ECB_BASE_URL") ?? "https://www.ecb.europa.eu/stats/eurofxref").TrimEnd('/'),
            Env("MARKET_DATA_USER_AGENT") ?? "roadmap-portfolio/1.0 (+https://github.com/harutyun-shmavonyan/Roadmap; personal portfolio tracker)",
            !string.Equals(Env("MARKET_DATA_BACKGROUND"), "false", StringComparison.OrdinalIgnoreCase),
            Env("PRICE_SHEET_CSV_URL"));
    }
}

/// <summary>
/// US Eastern time without the tz database (the runtime image has none): daylight time runs from
/// the second Sunday of March to the first Sunday of November, switching at 2 a.m. local.
/// </summary>
public static class UsMarketClock
{
    static DateTime NthSunday(int year, int month, int n)
    {
        var d = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
        while (d.DayOfWeek != DayOfWeek.Sunday) d = d.AddDays(1);
        return d.AddDays(7 * (n - 1));
    }

    public static TimeSpan Offset(DateTime utc)
    {
        var start = NthSunday(utc.Year, 3, 2).AddHours(7);   // 02:00 EST
        var end = NthSunday(utc.Year, 11, 1).AddHours(6);    // 02:00 EDT
        return utc >= start && utc < end ? TimeSpan.FromHours(-4) : TimeSpan.FromHours(-5);
    }

    public static DateTime Eastern(DateTime utc) => utc + Offset(utc);
    public static DateOnly Today(DateTime utc) => DateOnly.FromDateTime(Eastern(utc));

    public static bool IsWeekend(DateOnly d) => d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

    public static DateOnly PreviousWeekday(DateOnly d)
    {
        do d = d.AddDays(-1); while (IsWeekend(d));
        return d;
    }

    /// <summary>The latest weekday whose 4 p.m. close (plus a grace for the feed) is behind us. Holidays are not known here.</summary>
    public static DateOnly LastCloseDate(DateTime utc, int graceMinutes = 25)
    {
        var et = Eastern(utc);
        var d = DateOnly.FromDateTime(et);
        if (IsWeekend(d) || et.TimeOfDay < new TimeSpan(16, graceMinutes, 0)) d = PreviousWeekday(d);
        return d;
    }

    public static bool IsRegularSession(DateTime utc)
    {
        var et = Eastern(utc);
        return !IsWeekend(DateOnly.FromDateTime(et)) && et.TimeOfDay >= new TimeSpan(9, 30, 0) && et.TimeOfDay < new TimeSpan(16, 0, 0);
    }

    /// <summary>
    /// Trading day of a daily bar stamped in Unix milliseconds. Polygon stamps one at the start of
    /// the day in New York, which is 04:00 or 05:00 UTC — but not reliably: bars stamped 02:00 UTC
    /// turned up too (seen 2026-12-20). Every one of those is still the trading day's own date in
    /// UTC, so the UTC date is read and no offset is applied; subtracting New York's would put the
    /// 02:00 ones on the day before.
    /// </summary>
    public static DateOnly BarDate(long unixMs) => DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeMilliseconds(unixMs).UtcDateTime);
}

/// <summary>
/// Five requests in any sixty seconds, the free plan's limit. Background work stops at four so a
/// person searching for a ticker or pressing Refresh never waits behind a history backfill.
/// </summary>
public sealed class RateGate(int perMinute, int backgroundCap)
{
    readonly Queue<DateTime> _recent = new();
    readonly object _lock = new();
    static readonly TimeSpan Window = TimeSpan.FromSeconds(61);

    public async Task WaitAsync(bool interactive, CancellationToken ct)
    {
        while (true)
        {
            TimeSpan wait;
            lock (_lock)
            {
                var now = DateTime.UtcNow;
                while (_recent.Count > 0 && now - _recent.Peek() > Window) _recent.Dequeue();
                var cap = interactive ? perMinute : backgroundCap;
                if (_recent.Count < cap) { _recent.Enqueue(now); return; }
                // Whichever call has to leave the window for this one to fit.
                wait = Window - (now - _recent.ElementAt(_recent.Count - cap)) + TimeSpan.FromMilliseconds(50);
            }
            await Task.Delay(wait < TimeSpan.FromMilliseconds(100) ? TimeSpan.FromMilliseconds(100) : wait, ct);
        }
    }
}

public sealed class MarketDataException(string message) : Exception(message);

public sealed record TickerInfo(string Symbol, string Name, string Type, string? Exchange, string Currency, string? Sector, DateOnly? ListedOn = null);
public sealed record DailyClose(DateOnly Date, decimal Close);
public sealed record SplitInfo(string Symbol, DateOnly ExDate, decimal From, decimal To);
public sealed record LiveQuote(decimal Price, decimal? PrevClose, DateTime At);

public sealed class PolygonClient(IHttpClientFactory http, MarketDataSettings settings)
{
    readonly RateGate _gate = new(5, 4);

    async Task<JsonDocument?> GetAsync(string pathAndQuery, bool interactive, CancellationToken ct, bool notFoundIsNull = false)
    {
        if (!settings.HasPolygon) throw new MarketDataException("POLYGON_API_KEY is not set.");
        for (var attempt = 0; ; attempt++)
        {
            await _gate.WaitAsync(interactive, ct);
            using var req = new HttpRequestMessage(HttpMethod.Get, settings.PolygonBaseUrl + pathAndQuery);
            // The key rides in a header, never in the URL: URLs end up in logs.
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + settings.PolygonKey);
            req.Headers.TryAddWithoutValidation("User-Agent", settings.UserAgent);
            var client = http.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(45);
            using var res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (res.StatusCode == HttpStatusCode.TooManyRequests && attempt < 2)
            {
                await Task.Delay(TimeSpan.FromSeconds(15), ct);
                continue;
            }
            if (res.StatusCode == HttpStatusCode.NotFound && notFoundIsNull) return null;
            if (!res.IsSuccessStatusCode)
            {
                var body = await res.Content.ReadAsStringAsync(ct);
                throw new MarketDataException($"Polygon answered {(int)res.StatusCode}: {Short(body)}");
            }
            await using var stream = await res.Content.ReadAsStreamAsync(ct);
            return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
        }
    }

    static string Short(string s) => s.Length > 200 ? s[..200] : s;

    static IEnumerable<JsonElement> Results(JsonDocument? doc) =>
        doc is not null && doc.RootElement.TryGetProperty("results", out var r) && r.ValueKind == JsonValueKind.Array
            ? r.EnumerateArray() : [];

    /// <summary>Every US stock and ETF's close for one trading day, in one request. Empty on a day the market was shut.</summary>
    public async Task<Dictionary<string, decimal>> GroupedDailyAsync(DateOnly date, bool interactive, CancellationToken ct)
    {
        using var doc = await GetAsync($"/v2/aggs/grouped/locale/us/market/stocks/{date:yyyy-MM-dd}?adjusted=true", interactive, ct);
        var map = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in Results(doc))
            if (r.TryGetProperty("T", out var t) && r.TryGetProperty("c", out var c) && c.TryGetDecimal(out var close) && close > 0)
                map[t.GetString() ?? ""] = close;
        return map;
    }

    /// <summary>Split-adjusted daily closes for one symbol. The free plan reaches back two years, whatever <paramref name="from"/> says.</summary>
    public async Task<List<DailyClose>> RangeAsync(string symbol, DateOnly from, DateOnly to, bool interactive, CancellationToken ct)
    {
        using var doc = await GetAsync(
            $"/v2/aggs/ticker/{Uri.EscapeDataString(symbol)}/range/1/day/{from:yyyy-MM-dd}/{to:yyyy-MM-dd}?adjusted=true&sort=asc&limit=50000",
            interactive, ct);
        var list = new List<DailyClose>();
        foreach (var r in Results(doc))
            if (r.TryGetProperty("t", out var t) && t.TryGetInt64(out var ms) && r.TryGetProperty("c", out var c) && c.TryGetDecimal(out var close) && close > 0)
                list.Add(new DailyClose(UsMarketClock.BarDate(ms), close));
        return list;
    }

    static SplitInfo? ParseSplit(JsonElement r)
    {
        if (!r.TryGetProperty("ticker", out var t) || !r.TryGetProperty("execution_date", out var d)) return null;
        if (!DateOnly.TryParseExact(d.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return null;
        if (!r.TryGetProperty("split_from", out var f) || !f.TryGetDecimal(out var from) || from <= 0) return null;
        if (!r.TryGetProperty("split_to", out var o) || !o.TryGetDecimal(out var to) || to <= 0) return null;
        return new SplitInfo((t.GetString() ?? "").ToUpperInvariant(), date, from, to);
    }

    public async Task<List<SplitInfo>> SplitsAsync(string symbol, bool interactive, CancellationToken ct)
    {
        using var doc = await GetAsync($"/v3/reference/splits?ticker={Uri.EscapeDataString(symbol)}&limit=1000", interactive, ct);
        return Results(doc).Select(ParseSplit).OfType<SplitInfo>().ToList();
    }

    /// <summary>Every split in the market since a date — one request covers all held symbols at once.</summary>
    public async Task<List<SplitInfo>> SplitsSinceAsync(DateOnly since, bool interactive, CancellationToken ct)
    {
        using var doc = await GetAsync($"/v3/reference/splits?execution_date.gte={since:yyyy-MM-dd}&limit=1000", interactive, ct);
        return Results(doc).Select(ParseSplit).OfType<SplitInfo>().ToList();
    }

    static readonly Dictionary<string, string> Exchanges = new(StringComparer.OrdinalIgnoreCase)
    {
        ["XNAS"] = "NASDAQ", ["XNYS"] = "NYSE", ["ARCX"] = "NYSE Arca", ["BATS"] = "Cboe BZX", ["XASE"] = "NYSE American", ["IEXG"] = "IEX",
    };

    static readonly string[] NameTails =
    [
        " Class A Common Stock", " Class B Common Stock", " Class C Capital Stock", " Common Stock", " Common Shares",
        " Ordinary Shares", " American Depositary Shares", " Capital Stock",
    ];

    static TickerInfo ParseTicker(JsonElement r)
    {
        string Str(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        var name = Str("name").Trim();
        foreach (var tail in NameTails)
            if (name.EndsWith(tail, StringComparison.OrdinalIgnoreCase)) { name = name[..^tail.Length].TrimEnd(' ', ','); break; }
        var type = Str("type").ToUpperInvariant() is "ETF" or "ETN" or "ETV" or "ETS" ? "etf" : "stock";
        var mic = Str("primary_exchange");
        var currency = Str("currency_name").ToUpperInvariant();
        var sector = Str("sic_description");
        DateOnly? listed = DateOnly.TryParseExact(Str("list_date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var ld) ? ld : null;
        return new TickerInfo(Str("ticker").ToUpperInvariant(), name, type,
            mic.Length == 0 ? null : Exchanges.GetValueOrDefault(mic, mic),
            currency.Length == 3 ? currency : "USD",
            sector.Length == 0 ? null : Tidy(sector), listed);
    }

    /// <summary>SIC descriptions arrive in capitals ("SEMICONDUCTORS &amp; RELATED DEVICES"); sentence case reads better in a table.</summary>
    static string Tidy(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..].ToLowerInvariant();

    public async Task<TickerInfo?> DetailsAsync(string symbol, bool interactive, CancellationToken ct)
    {
        using var doc = await GetAsync($"/v3/reference/tickers/{Uri.EscapeDataString(symbol)}", interactive, ct, notFoundIsNull: true);
        if (doc is null || !doc.RootElement.TryGetProperty("results", out var r) || r.ValueKind != JsonValueKind.Object) return null;
        return ParseTicker(r);
    }

    public async Task<List<TickerInfo>> SearchAsync(string query, bool interactive, CancellationToken ct)
    {
        using var doc = await GetAsync($"/v3/reference/tickers?search={Uri.EscapeDataString(query)}&market=stocks&active=true&limit=12", interactive, ct);
        return Results(doc).Select(ParseTicker).Where(t => t.Symbol.Length > 0).ToList();
    }
}

/// <summary>Optional: the price right now for a US symbol (documented API, own key, 60 requests a minute).</summary>
public sealed class FinnhubClient(IHttpClientFactory http, MarketDataSettings settings)
{
    public async Task<LiveQuote?> QuoteAsync(string symbol, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{settings.FinnhubBaseUrl}/quote?symbol={Uri.EscapeDataString(symbol)}");
        req.Headers.TryAddWithoutValidation("X-Finnhub-Token", settings.FinnhubKey);
        req.Headers.TryAddWithoutValidation("User-Agent", settings.UserAgent);
        var client = http.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(15);
        using var res = await client.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode) throw new MarketDataException($"Finnhub answered {(int)res.StatusCode} for {symbol}");
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
        var r = doc.RootElement;
        // An unknown symbol answers 200 with zeros.
        if (!r.TryGetProperty("c", out var c) || !c.TryGetDecimal(out var price) || price <= 0) return null;
        decimal? prev = r.TryGetProperty("pc", out var pc) && pc.TryGetDecimal(out var p) && p > 0 ? p : null;
        var at = r.TryGetProperty("t", out var t) && t.TryGetInt64(out var unix) && unix > 0
            ? DateTimeOffset.FromUnixTimeSeconds(unix).UtcDateTime : DateTime.UtcNow;
        return new LiveQuote(price, prev, at);
    }
}

public sealed record SheetQuote(string Symbol, decimal? Price, decimal? PrevClose, string? Currency, DateOnly? Day, string? Name);

/// <summary>
/// The price sheet: a Google Sheet the user owns, shared "anyone with the link can view", holding
/// nothing but tickers and <c>GOOGLEFINANCE</c> formulas, fetched as CSV
/// (<c>…/spreadsheets/d/{id}/export?format=csv&amp;gid=0</c>). One request prices everything in it —
/// US tickers in real time, other exchanges up to twenty minutes behind, as Google states per row.
///
/// Columns are found by header, so they can be reordered: <c>Symbol</c> (what the instrument is
/// called here), <c>Price</c>, <c>Previous close</c>, <c>Currency</c>, <c>Trade time…</c>
/// (<c>yyyy-MM-dd HH:mm:ss</c> in the exchange's own time, which is what makes its date the trading
/// day) and <c>Name</c>. A "Google symbol" column is the sheet's own business (ETR:RHM for RHM).
/// The server cannot write to the sheet: a ticker it does not list is reported as missing.
/// </summary>
public sealed class PriceSheetClient(IHttpClientFactory http, MarketDataSettings settings)
{
    public async Task<List<SheetQuote>> FetchAsync(CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, settings.PriceSheetCsvUrl);
        req.Headers.TryAddWithoutValidation("User-Agent", settings.UserAgent);
        var client = http.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(30);
        using var res = await client.SendAsync(req, ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode) throw new MarketDataException($"the price sheet answered {(int)res.StatusCode}");
        // A sheet that is not shared by link answers 200 with Google's sign-in page.
        if (body.TrimStart().StartsWith('<')) throw new MarketDataException("the price sheet returned a web page, not CSV: is it shared as 'anyone with the link can view'?");
        return Parse(body);
    }

    public static List<SheetQuote> Parse(string csv)
    {
        var rows = ReadCsv(csv);
        var quotes = new List<SheetQuote>();
        if (rows.Count < 2) return quotes;
        int Col(params string[] starts) => rows[0].FindIndex(h => starts.Any(s => h.Trim().StartsWith(s, StringComparison.OrdinalIgnoreCase)));
        int symbol = Col("symbol"), price = Col("price"), prev = Col("previous close", "prev"), currency = Col("currency"), time = Col("trade time"), name = Col("name");
        if (symbol < 0 || price < 0) throw new MarketDataException("the price sheet needs 'Symbol' and 'Price' columns in its first row.");
        string Cell(List<string> r, int i) => i >= 0 && i < r.Count ? r[i].Trim() : "";
        static decimal? Num(string s) => decimal.TryParse(s, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : null;
        foreach (var r in rows.Skip(1))
        {
            var s = Cell(r, symbol).ToUpperInvariant();
            if (s.Length == 0) continue;
            var t = Cell(r, time);
            DateOnly? day = t.Length >= 10 && DateOnly.TryParseExact(t[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
            var cur = Cell(r, currency).ToUpperInvariant();
            var n = Cell(r, name);
            quotes.Add(new SheetQuote(s, Num(Cell(r, price)), Num(Cell(r, prev)), cur.Length == 3 ? cur : null, day, n.Length > 0 ? n : null));
        }
        return quotes;
    }

    /// <summary>CSV as Google writes it: comma-separated, a field with a comma or a quote wrapped in quotes, a quote doubled.</summary>
    static List<List<string>> ReadCsv(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else field.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { row.Add(field.ToString()); field.Clear(); }
            else if (c == '\n' || c == '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(field.ToString()); field.Clear();
                rows.Add(row); row = new List<string>();
            }
            else field.Append(c);
        }
        if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add(row); }
        return rows;
    }
}

/// <summary>What the market-data service last did, for the tab's "prices as of" line and the status tool.</summary>
public sealed class MarketDataStatus
{
    public DateTime? LastRefreshAt { get; set; }
    public DateOnly? LastCloseStored { get; set; }
    public DateTime? LastLiveAt { get; set; }
    public DateTime? LastFxAt { get; set; }
    public DateTime? LastSheetAt { get; set; }
    /// <summary>Provider-priced instruments the price sheet has no priced row for, as of its last read.</summary>
    public List<string> MissingFromSheet { get; set; } = [];
    public string? LastError { get; set; }
    public DateTime? LastErrorAt { get; set; }
    /// <summary>Dates asked for and found empty (market holidays, or the feed not ready yet) and when.</summary>
    public Dictionary<DateOnly, DateTime> EmptyDates { get; } = new();
    public DateOnly? SplitsCheckedFor { get; set; }

    public void Fail(string what, Exception e)
    {
        LastError = $"{what}: {e.Message}";
        LastErrorAt = DateTime.UtcNow;
    }
}

public sealed record RefreshResult(bool PolygonConfigured, bool LiveConfigured, string? CloseDate, int ClosesUpdated, int LiveUpdated, List<string> Notes,
    List<string>? MissingFromSheet = null, string? PriceSheetUrl = null);

/// <summary>
/// Every write the market-data providers cause. A singleton: the rate gate and the status live
/// here; the database context is passed in by whoever is calling (a request or the worker).
/// </summary>
public sealed class MarketData(MarketDataSettings settings, PolygonClient polygon, FinnhubClient finnhub, PriceSheetClient sheet, IHttpClientFactory http, ILogger<MarketData> log)
{
    public MarketDataSettings Settings => settings;
    public MarketDataStatus Status { get; } = new();

    readonly SemaphoreSlim _refreshLock = new(1, 1);
    /// <summary>Instruments a day's file had no close for (halted, delisted): not asked for again for that day.</summary>
    readonly Dictionary<Guid, DateOnly> _absentOn = new();
    /// <summary>Instruments the live source answered nothing for: not a reason to keep asking out of hours.</summary>
    readonly HashSet<Guid> _noLiveQuote = new();
    readonly SemaphoreSlim _kick = new(0, 1);

    HashSet<string>? _sheetSymbols;

    /// <summary>What to tell whoever just used a ticker the price sheet does not list, or null when there is nothing to say.</summary>
    public string? SheetNoteFor(string? symbol)
    {
        if (!settings.HasSheet || _sheetSymbols is null || string.IsNullOrWhiteSpace(symbol) || _sheetSymbols.Contains(symbol)) return null;
        var where = settings.PriceSheetEditUrl is { } url ? $" at {url}" : "";
        return $"{symbol} is not in the price sheet yet, so it has no price: add a row for it{where} " +
               "(the ticker in columns A and B — B takes Google's form, e.g. ETR:RHM for a Frankfurt listing — and the formulas copied from the row above).";
    }

    /// <summary>Wake the worker now (an instrument was just added).</summary>
    public void Kick() { try { _kick.Release(); } catch (SemaphoreFullException) { } }
    public Task<bool> WaitForKickAsync(TimeSpan timeout, CancellationToken ct) => _kick.WaitAsync(timeout, ct);

    // ─── Directory ───

    public async Task<TickerInfo?> LookupAsync(string symbol, CancellationToken ct) =>
        settings.HasPolygon ? await polygon.DetailsAsync(symbol, interactive: true, ct) : null;

    /// <summary>With only the live source configured there is no directory to look a ticker up in; a quote coming back is the proof it exists.</summary>
    public async Task<bool> HasLiveQuoteAsync(string symbol, CancellationToken ct)
    {
        try { return settings.HasFinnhub && await finnhub.QuoteAsync(symbol, ct) is not null; }
        catch (Exception e) when (e is MarketDataException or HttpRequestException or TaskCanceledException or JsonException) { throw new MarketDataException(e.Message); }
    }

    public async Task<List<TickerInfo>> SearchAsync(string query, CancellationToken ct) =>
        settings.HasPolygon ? await polygon.SearchAsync(query, interactive: true, ct) : [];

    // ─── Prices ───

    /// <summary>Insert or replace daily closes in one statement per thousand rows.</summary>
    public static async Task UpsertClosesAsync(RoadmapDbContext db, IEnumerable<(Guid InstrumentId, DateOnly Date, decimal Close)> rows, CancellationToken ct)
    {
        foreach (var chunk in rows.Chunk(1000))
        {
            var sql = new StringBuilder("INSERT INTO instrument_prices (\"InstrumentId\", \"Date\", \"Close\") VALUES ");
            var args = new List<object>(chunk.Length * 3);
            for (var i = 0; i < chunk.Length; i++)
            {
                if (i > 0) sql.Append(',');
                sql.Append($"(@p{i * 3}, @p{i * 3 + 1}, @p{i * 3 + 2})");
                args.Add(new NpgsqlParameter($"p{i * 3}", chunk[i].InstrumentId));
                args.Add(new NpgsqlParameter($"p{i * 3 + 1}", chunk[i].Date));
                args.Add(new NpgsqlParameter($"p{i * 3 + 2}", chunk[i].Close));
            }
            sql.Append(" ON CONFLICT (\"InstrumentId\", \"Date\") DO UPDATE SET \"Close\" = EXCLUDED.\"Close\"");
            await db.Database.ExecuteSqlRawAsync(sql.ToString(), args, ct);
        }
    }

    /// <summary>
    /// Point an instrument's quote at its two newest stored closes — unless a live quote for a later
    /// day is already there. The official close replaces a live quote for the same day.
    /// </summary>
    public static async Task ApplyLatestCloseAsync(RoadmapDbContext db, Instrument i, CancellationToken ct)
    {
        var latest = await db.InstrumentPrices.AsNoTracking().Where(p => p.InstrumentId == i.Id)
            .OrderByDescending(p => p.Date).Take(2).ToListAsync(ct);
        if (latest.Count == 0) return;
        if (i.LastPriceDate is DateOnly have && have > latest[0].Date && i.LastPrice is not null) return;
        i.LastPrice = latest[0].Close;
        i.LastPriceDate = latest[0].Date;
        i.PrevClose = latest.Count > 1 ? latest[1].Close : null;
        i.LastPriceAt = DateTime.UtcNow;
        i.LastPriceSource = i.PriceSource == "manual" ? "manual" : "polygon-eod";
    }

    /// <summary>
    /// Bring quotes up to date: the newest end-of-day close from Polygon when one is missing, then
    /// live quotes from Finnhub when that key is set. Safe to call as often as anyone likes — it
    /// asks a provider only for what is not already stored.
    /// </summary>
    public async Task<RefreshResult> RefreshQuotesAsync(RoadmapDbContext db, bool interactive, CancellationToken ct)
    {
        var notes = new List<string>();
        string? closeDate = null;
        int closes = 0, live = 0;
        await _refreshLock.WaitAsync(ct);
        try
        {
            var all = await db.Instruments.ToListAsync(ct);
            var instruments = all.Where(i => i.PriceSource == "polygon").ToList();
            if (all.Count == 0 || (instruments.Count == 0 && !settings.HasSheet))
                return new RefreshResult(settings.HasPolygon, settings.HasLive, null, 0, 0, ["No instruments are priced by a provider yet."]);

            if (!settings.HasAny) notes.Add("No price source is configured (PRICE_SHEET_CSV_URL, FINNHUB_API_KEY or POLYGON_API_KEY): prices are not fetched.");
            if (settings.HasPolygon)
            {
                var now = DateTime.UtcNow;
                var target = UsMarketClock.LastCloseDate(now);
                for (var step = 0; step < 5; step++, target = UsMarketClock.PreviousWeekday(target))
                {
                    var missing = instruments.Where(i => (i.LastPriceDate is null || i.LastPriceDate < target)
                        && !(_absentOn.TryGetValue(i.Id, out var absentDay) && absentDay >= target)).ToList();
                    if (missing.Count == 0) { closeDate ??= target.ToString("yyyy-MM-dd"); break; }
                    // A date already found empty is a holiday unless it was asked within two hours of
                    // being due, in which case the feed may simply not have had it yet.
                    if (Status.EmptyDates.TryGetValue(target, out var askedAt) && (now - askedAt < TimeSpan.FromMinutes(30) || askedAt > Due(target).AddHours(2)))
                        continue;
                    Dictionary<string, decimal> day;
                    try { day = await polygon.GroupedDailyAsync(target, interactive, ct); }
                    catch (MarketDataException e) { Status.Fail("closes", e); notes.Add(e.Message); break; }
                    if (day.Count == 0) { Status.EmptyDates[target] = DateTime.UtcNow; continue; }

                    var rows = new List<(Guid, DateOnly, decimal)>();
                    foreach (var i in instruments)
                        if (day.TryGetValue(i.Symbol, out var close)) rows.Add((i.Id, target, close));
                    await UpsertClosesAsync(db, rows, ct);
                    foreach (var i in instruments.Where(i => day.ContainsKey(i.Symbol))) await ApplyLatestCloseAsync(db, i, ct);
                    await db.SaveChangesAsync(ct);
                    closes = rows.Count;
                    closeDate = target.ToString("yyyy-MM-dd");
                    Status.LastCloseStored = target;
                    foreach (var i in instruments.Where(i => !day.ContainsKey(i.Symbol))) _absentOn[i.Id] = target;
                    var absent = instruments.Where(i => !day.ContainsKey(i.Symbol)).Select(i => i.Symbol).ToList();
                    if (absent.Count > 0) notes.Add($"No close on {closeDate} for {string.Join(", ", absent)}.");
                    break;
                }
            }

            var nowUtc = DateTime.UtcNow;

            // The price sheet: one request for everything in it, so it is simply read (at most
            // every 45 seconds). It prices any instrument it lists — one that was priced by hand
            // until now included — and what it does not list is reported, since only a person or an
            // agent with access to the sheet can add a row.
            if (settings.HasSheet && (Status.LastSheetAt is null || nowUtc - Status.LastSheetAt > TimeSpan.FromSeconds(45)))
            {
                try
                {
                    var rows = await sheet.FetchAsync(ct);
                    var bySymbol = rows.Where(r => r.Price is not null).GroupBy(r => r.Symbol).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                    var writes = new List<(Guid, DateOnly, decimal)>();
                    foreach (var i in all)
                    {
                        if (!bySymbol.TryGetValue(i.Symbol, out var q)) continue;
                        var day = q.Day ?? UsMarketClock.Today(nowUtc);
                        if (i.LastPriceDate is DateOnly have && have > day) continue;
                        var changed = i.LastPrice != q.Price || i.LastPriceDate != day;
                        i.LastPrice = q.Price;
                        i.PrevClose = q.PrevClose ?? i.PrevClose;
                        i.LastPriceDate = day;
                        if (changed || i.LastPriceSource != "sheet") i.LastPriceAt = nowUtc;
                        i.LastPriceSource = "sheet";
                        i.PriceSource = "polygon";   // priced automatically from here on
                        if ((i.Name.Length == 0 || i.Name == i.Symbol) && q.Name is not null) i.Name = q.Name.Length > 200 ? q.Name[..200] : q.Name;
                        if (changed) { writes.Add((i.Id, day, q.Price!.Value)); live++; }
                    }
                    await db.SaveChangesAsync(ct);
                    // The day's row in the price history: it moves with the session and is the close once it ends.
                    await UpsertClosesAsync(db, writes, ct);
                    Status.LastSheetAt = Status.LastLiveAt = DateTime.UtcNow;
                    Status.MissingFromSheet = all.Where(i => i.PriceSource == "polygon" && !bySymbol.ContainsKey(i.Symbol)).Select(i => i.Symbol).OrderBy(s => s).ToList();
                    _sheetSymbols = bySymbol.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
                }
                catch (Exception e) when (e is MarketDataException or HttpRequestException or TaskCanceledException)
                {
                    Status.Fail("price sheet", e);
                    notes.Add(e.Message);
                }
            }

            // Live quotes: during the session at most once a minute; out of hours once after the
            // close (that quote IS the close) and then not again until the next session — unless
            // something was just added and has no price at all.
            var lastClose = Due(UsMarketClock.LastCloseDate(nowUtc, 0)).AddMinutes(10);
            var wanted = UsMarketClock.IsRegularSession(nowUtc)
                ? Status.LastLiveAt is null || nowUtc - Status.LastLiveAt > TimeSpan.FromSeconds(60)
                : Status.LastLiveAt is null || Status.LastLiveAt < lastClose
                  || instruments.Any(i => i.LastPrice is null && !_noLiveQuote.Contains(i.Id));
            if (settings.HasFinnhub && !settings.HasSheet && wanted)
            {
                var failures = 0;
                var quoted = new System.Collections.Concurrent.ConcurrentBag<(Guid Id, DateOnly Day, decimal Price)>();
                await Parallel.ForEachAsync(instruments, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, async (i, token) =>
                {
                    try
                    {
                        var q = await finnhub.QuoteAsync(i.Symbol, token);
                        if (q is null) { lock (_noLiveQuote) _noLiveQuote.Add(i.Id); return; }
                        var day = UsMarketClock.Today(q.At);
                        // Never let an older live quote replace a newer stored close.
                        if (i.LastPriceDate is DateOnly have && have > day) return;
                        i.LastPrice = q.Price;
                        i.PrevClose = q.PrevClose ?? i.PrevClose;
                        i.LastPriceDate = day;
                        i.LastPriceAt = q.At;
                        i.LastPriceSource = "finnhub";
                        quoted.Add((i.Id, day, q.Price));
                        Interlocked.Increment(ref live);
                    }
                    catch (Exception e) when (e is MarketDataException or HttpRequestException or TaskCanceledException or JsonException)
                    {
                        if (Interlocked.Increment(ref failures) == 1) Status.Fail("live quotes", e);
                    }
                });
                await db.SaveChangesAsync(ct);
                // The quote is also the day's row in the price history: it moves with the session and
                // is the close once the session ends, so the charts keep growing on this source alone.
                // An official end-of-day close for the same day, when one is fetched, overwrites it.
                await UpsertClosesAsync(db, quoted.Select(q => (q.Id, q.Day, q.Price)), ct);
                Status.LastLiveAt = DateTime.UtcNow;
                if (failures > 0) notes.Add($"{failures} live quote(s) failed.");
            }
            else if (!settings.HasLive)
                notes.Add("Prices are end-of-day closes: no live source (PRICE_SHEET_CSV_URL or FINNHUB_API_KEY) is set.");

            Status.LastRefreshAt = DateTime.UtcNow;
            return new RefreshResult(settings.HasPolygon, settings.HasLive, closeDate, closes, live, notes,
                settings.HasSheet ? Status.MissingFromSheet : null, settings.PriceSheetEditUrl);
        }
        finally { _refreshLock.Release(); }

        // When a trading day's close is due: 4 p.m. Eastern, as a UTC instant.
        static DateTime Due(DateOnly d)
        {
            var noonUtc = d.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc);
            return d.ToDateTime(new TimeOnly(16, 0), DateTimeKind.Utc) - UsMarketClock.Offset(noonUtc);
        }
    }

    /// <summary>History, splits and (when the name is still the bare symbol) the directory entry for one instrument.</summary>
    public async Task SyncInstrumentAsync(RoadmapDbContext db, Instrument i, bool interactive, CancellationToken ct)
    {
        if (i.PriceSource != "polygon" || !settings.HasPolygon) return;
        try
        {
            if (i.DetailsSyncedAt is null && (i.Name.Length == 0 || i.Name == i.Symbol))
            {
                var info = await polygon.DetailsAsync(i.Symbol, interactive, ct);
                if (info is not null)
                {
                    i.Name = info.Name.Length > 0 ? info.Name : i.Symbol;
                    i.Type = info.Type; i.Exchange = info.Exchange ?? i.Exchange; i.Currency = info.Currency; i.Sector = info.Sector;
                    i.ListedOn ??= info.ListedOn;
                }
                i.DetailsSyncedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
            }

            if (i.HistorySyncedAt is null)
            {
                var today = UsMarketClock.Today(DateTime.UtcNow);
                var closes = await polygon.RangeAsync(i.Symbol, today.AddYears(-5), today, interactive, ct);
                // A reused ticker's history runs through whatever held the symbol before.
                if (i.ListedOn is DateOnly listed) closes = closes.Where(c => c.Date >= listed).ToList();
                await UpsertClosesAsync(db, closes.Select(c => (i.Id, c.Date, c.Close)), ct);
                i.HistorySyncedAt = DateTime.UtcNow;
                // The provider adjusts at query time: what was just stored is on today's share count,
                // so every split up to today is in it, and none after.
                foreach (var s in await db.InstrumentSplits.Where(s => s.InstrumentId == i.Id).ToListAsync(ct))
                    s.PricesAdjusted = s.ExDate <= today;
                await ApplyLatestCloseAsync(db, i, ct);
                await db.SaveChangesAsync(ct);
            }

            if (i.SplitsSyncedAt is null)
            {
                var splits = await polygon.SplitsAsync(i.Symbol, interactive, ct);
                await StoreSplitsAsync(db, i, splits, ct);
                i.SplitsSyncedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
            }
            if (i.SyncError is not null) { i.SyncError = null; await db.SaveChangesAsync(ct); }
        }
        catch (MarketDataException e)
        {
            Status.Fail($"sync {i.Symbol}", e);
            i.SyncError = e.Message.Length > 480 ? e.Message[..480] : e.Message;
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>The splits of a just-created instrument, fetched in the request that created it. A provider failure leaves them to the worker.</summary>
    public async Task FetchSplitsNowAsync(RoadmapDbContext db, Instrument i, CancellationToken ct)
    {
        if (!settings.HasPolygon || i.PriceSource != "polygon") return;
        try
        {
            await StoreSplitsAsync(db, i, await polygon.SplitsAsync(i.Symbol, interactive: true, ct), ct);
            i.SplitsSyncedAt = DateTime.UtcNow;
        }
        catch (Exception e) when (e is MarketDataException or HttpRequestException or TaskCanceledException) { Status.Fail($"splits {i.Symbol}", e); }
    }

    /// <summary>
    /// Record splits not yet known. A split whose day is not after the day the closes were fetched
    /// is already in them (the provider adjusts at query time) — and with no closes fetched yet,
    /// any split up to today will be in them when they are. A later one is applied to the stored
    /// closes by <see cref="ApplyDueSplitsAsync"/> on its day.
    /// </summary>
    static async Task<int> StoreSplitsAsync(RoadmapDbContext db, Instrument i, IEnumerable<SplitInfo> splits, CancellationToken ct)
    {
        var known = (await db.InstrumentSplits.Where(s => s.InstrumentId == i.Id).Select(s => s.ExDate).ToListAsync(ct)).ToHashSet();
        foreach (var local in db.InstrumentSplits.Local.Where(s => s.InstrumentId == i.Id)) known.Add(local.ExDate);
        DateOnly? fetchedOn = i.HistorySyncedAt is DateTime h ? UsMarketClock.Today(h) : UsMarketClock.Today(DateTime.UtcNow);
        var added = 0;
        foreach (var s in splits.Where(s => !known.Contains(s.ExDate)))
        {
            db.InstrumentSplits.Add(new InstrumentSplit
            {
                Id = Guid.NewGuid(), InstrumentId = i.Id, ExDate = s.ExDate, From = s.From, To = s.To, Source = "polygon",
                PricesAdjusted = fetchedOn is DateOnly f && s.ExDate <= f,
            });
            known.Add(s.ExDate);
            added++;
        }
        return added;
    }

    /// <summary>
    /// On or after a split's day, bring the closes stored before it onto the new share count.
    /// Happens once per split, and is why a split never leaves a cliff in a chart.
    /// </summary>
    public async Task<int> ApplyDueSplitsAsync(RoadmapDbContext db, CancellationToken ct)
    {
        var today = UsMarketClock.Today(DateTime.UtcNow);
        var due = await db.InstrumentSplits.Where(s => !s.PricesAdjusted && s.ExDate <= today).OrderBy(s => s.ExDate).ToListAsync(ct);
        foreach (var s in due)
        {
            var factor = s.From / s.To;
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE instrument_prices SET \"Close\" = \"Close\" * {factor} WHERE \"InstrumentId\" = {s.InstrumentId} AND \"Date\" < {s.ExDate}", ct);
            var i = await db.Instruments.FirstOrDefaultAsync(x => x.Id == s.InstrumentId, ct);
            if (i is not null)
            {
                if (i.LastPriceDate is DateOnly d && d < s.ExDate && i.LastPrice is decimal p) i.LastPrice = p * factor;
                if (i.PrevClose is decimal pc && i.LastPriceDate is DateOnly d2 && d2 <= s.ExDate) i.PrevClose = pc * factor;
            }
            s.PricesAdjusted = true;
            log.LogInformation("Portfolio: applied split {From}:{To} of {Date} to stored closes of instrument {Id}", s.From, s.To, s.ExDate, s.InstrumentId);
        }
        if (due.Count > 0) await db.SaveChangesAsync(ct);
        return due.Count;
    }

    /// <summary>One request for every split in the market over the last weeks and the months ahead; ours are kept.</summary>
    public async Task CheckRecentSplitsAsync(RoadmapDbContext db, bool interactive, CancellationToken ct)
    {
        if (!settings.HasPolygon) return;
        var instruments = await db.Instruments.Where(i => i.PriceSource == "polygon").ToListAsync(ct);
        if (instruments.Count == 0) return;
        var today = UsMarketClock.Today(DateTime.UtcNow);
        var recent = await polygon.SplitsSinceAsync(today.AddDays(-21), interactive, ct);
        var bySymbol = instruments.ToDictionary(i => i.Symbol, StringComparer.OrdinalIgnoreCase);
        var added = 0;
        foreach (var group in recent.GroupBy(s => s.Symbol))
            if (bySymbol.TryGetValue(group.Key, out var i)) added += await StoreSplitsAsync(db, i, group, ct);
        if (added > 0) await db.SaveChangesAsync(ct);
        Status.SplitsCheckedFor = today;
    }

    // ─── Currency ───

    /// <summary>The non-euro currencies in use (when more than one currency is), and those of them with no rate stored yet.</summary>
    public static async Task<(List<string> Needed, List<string> Lacking)> FxNeedsAsync(RoadmapDbContext db, CancellationToken ct)
    {
        var inUse = (await db.Instruments.Select(i => i.Currency).Distinct().ToListAsync(ct))
            .Concat(await db.Portfolios.Select(p => p.BaseCurrency).Distinct().ToListAsync(ct))
            .Select(c => c.ToUpperInvariant()).Distinct().ToList();
        if (inUse.Count <= 1) return ([], []);
        var needed = inUse.Where(c => c != "EUR").ToList();
        var have = await db.FxRates.Select(r => r.Currency).Distinct().ToListAsync(ct);
        return (needed, needed.Where(c => !have.Contains(c)).ToList());
    }

    /// <summary>
    /// ECB reference rates for every currency in use. The full history once per currency, the
    /// ninety-day file after that. Nothing is fetched while everything is in one currency.
    /// </summary>
    public async Task SyncFxAsync(RoadmapDbContext db, CancellationToken ct)
    {
        var (needed, lacking) = await FxNeedsAsync(db, ct);
        if (needed.Count == 0) return;
        var file = lacking.Count > 0 ? "eurofxref-hist.xml" : "eurofxref-hist-90d.xml";

        using var req = new HttpRequestMessage(HttpMethod.Get, $"{settings.EcbBaseUrl}/{file}");
        req.Headers.TryAddWithoutValidation("User-Agent", settings.UserAgent);
        var client = http.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(60);
        using var res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!res.IsSuccessStatusCode) throw new MarketDataException($"ECB answered {(int)res.StatusCode} for {file}");

        // Read as a stream: the full history is several megabytes of XML and this process runs on a small heap.
        // <Cube time="2026-12-18"><Cube currency="USD" rate="1.0704"/>…</Cube>
        var floor = new DateOnly(2015, 1, 1);
        var rows = new List<(string Currency, DateOnly Date, decimal Rate)>();
        await using (var stream = await res.Content.ReadAsStreamAsync(ct))
        using (var xml = XmlReader.Create(stream, new XmlReaderSettings { Async = true, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
        {
            DateOnly? day = null;
            while (await xml.ReadAsync())
            {
                if (xml.NodeType != XmlNodeType.Element || xml.LocalName != "Cube") continue;
                var time = xml.GetAttribute("time");
                if (time is not null)
                {
                    day = DateOnly.TryParseExact(time, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d >= floor ? d : null;
                    continue;
                }
                var code = xml.GetAttribute("currency")?.ToUpperInvariant();
                if (day is DateOnly date && code is not null && needed.Contains(code)
                    && decimal.TryParse(xml.GetAttribute("rate"), NumberStyles.Number, CultureInfo.InvariantCulture, out var rate) && rate > 0)
                    rows.Add((code, date, rate));
            }
        }
        foreach (var chunk in rows.Chunk(1000))
        {
            var sql = new StringBuilder("INSERT INTO fx_rates (\"Currency\", \"Date\", \"PerEur\") VALUES ");
            var args = new List<object>();
            for (var i = 0; i < chunk.Length; i++)
            {
                if (i > 0) sql.Append(',');
                sql.Append($"(@p{i * 3}, @p{i * 3 + 1}, @p{i * 3 + 2})");
                args.Add(new NpgsqlParameter($"p{i * 3}", chunk[i].Currency));
                args.Add(new NpgsqlParameter($"p{i * 3 + 1}", chunk[i].Date));
                args.Add(new NpgsqlParameter($"p{i * 3 + 2}", chunk[i].Rate));
            }
            sql.Append(" ON CONFLICT (\"Currency\", \"Date\") DO UPDATE SET \"PerEur\" = EXCLUDED.\"PerEur\"");
            await db.Database.ExecuteSqlRawAsync(sql.ToString(), args, ct);
        }
        Status.LastFxAt = DateTime.UtcNow;
    }
}

/// <summary>
/// The worker: fills in history for new instruments, fetches each day's closes once they exist,
/// keeps live quotes warm during the session when that key is set, applies splits, updates FX.
/// A provider being down only logs — requests never wait on this.
/// </summary>
public sealed class MarketDataService(IServiceScopeFactory scopes, MarketData market, ILogger<MarketDataService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var s = market.Settings;
        if (!s.Background) { log.LogInformation("Portfolio market data: background work is off (MARKET_DATA_BACKGROUND=false)."); return; }
        log.LogInformation("Portfolio market data: polygon {Polygon}, finnhub {Finnhub}", s.HasPolygon ? "configured" : "not configured", s.HasFinnhub ? "configured" : "not configured");
        try { await Task.Delay(TimeSpan.FromSeconds(15), stop); } catch (OperationCanceledException) { return; }

        DateTime lastQuotes = DateTime.MinValue, lastFx = DateTime.MinValue;
        var attempts = new Dictionary<Guid, DateTime>();
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<RoadmapDbContext>();
                var now = DateTime.UtcNow;

                // Every six hours — or within a few minutes of a currency turning up that has no rate yet.
                var fxLacking = now - lastFx > TimeSpan.FromMinutes(5) && (await MarketData.FxNeedsAsync(db, stop)).Lacking.Count > 0;
                if (now - lastFx > TimeSpan.FromHours(6) || fxLacking)
                {
                    lastFx = now;
                    try { await market.SyncFxAsync(db, stop); }
                    catch (Exception e) when (e is MarketDataException or HttpRequestException or TaskCanceledException or XmlException) { market.Status.Fail("fx", e); log.LogWarning("Portfolio FX sync failed: {Message}", e.Message); }
                }

                if (s.HasAny)
                {
                    // Quotes first: one request prices everything, so a fresh deploy shows numbers
                    // before the per-symbol backfill has got anywhere.
                    var session = UsMarketClock.IsRegularSession(now);
                    var every = s.HasLive && session ? TimeSpan.FromMinutes(5) : TimeSpan.FromMinutes(15);
                    // …or straight away when something has just been added and has no price at all
                    // (RefreshQuotesAsync itself asks a provider only for what is worth asking).
                    var unpriced = await db.Instruments.AnyAsync(i => i.PriceSource == "polygon" && i.LastPriceDate == null, stop);
                    if (now - lastQuotes > every || unpriced)
                    {
                        lastQuotes = now;
                        await market.RefreshQuotesAsync(db, interactive: false, stop);
                    }
                }

                if (s.HasPolygon)
                {

                    var pending = await db.Instruments
                        .Where(i => i.PriceSource == "polygon" && (i.HistorySyncedAt == null || i.SplitsSyncedAt == null))
                        .OrderBy(i => i.HistorySyncedAt != null).ThenBy(i => i.CreatedAt).ToListAsync(stop);
                    foreach (var i in pending)
                    {
                        if (stop.IsCancellationRequested) break;
                        // Do not hammer a symbol the provider refuses: one attempt an hour.
                        if (i.SyncError is not null && attempts.TryGetValue(i.Id, out var at) && DateTime.UtcNow - at < TimeSpan.FromHours(1)) continue;
                        attempts[i.Id] = DateTime.UtcNow;
                        await market.SyncInstrumentAsync(db, i, interactive: false, stop);
                    }

                    var today = UsMarketClock.Today(now);
                    if (market.Status.SplitsCheckedFor != today && UsMarketClock.Eastern(now).Hour >= 6)
                    {
                        try { await market.CheckRecentSplitsAsync(db, interactive: false, stop); }
                        catch (MarketDataException e) { market.Status.Fail("splits", e); market.Status.SplitsCheckedFor = today; }
                    }
                    await market.ApplyDueSplitsAsync(db, stop);
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { market.Status.Fail("worker", e); log.LogError(e, "Portfolio market data pass failed"); }

            // Idle until something is added (a kick) or five minutes pass: nothing here is due sooner.
            try { await market.WaitForKickAsync(TimeSpan.FromMinutes(5), stop); } catch (OperationCanceledException) { return; }
        }
    }
}
