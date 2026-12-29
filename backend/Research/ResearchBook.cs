using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Roadmap.Api.Data;
using Roadmap.Api.Entities;
using Roadmap.Api.Investing;

namespace Roadmap.Api.Research;

public record Citation(string Title, string Url, DateOnly Date);
public record Scenarios(string Currency, decimal Bear, decimal Base, decimal Bull, string Method);
public record EquityModel(decimal CashPerShare, decimal Growth, decimal Discount, decimal Terminal);
// The price band is an analyst judgment in the same currency as the scenarios.
// ValidThrough is retained for reading legacy reports. Only an explicit CloseOn ends a card by date.
public record EntryBand(decimal Low, decimal High, string Rationale, DateOnly? ValidThrough = null);
public record ClosedIdea(string Symbol, string Reason, Citation[] Sources);
public record IdeaRef(Guid BriefId, DateOnly Day, string Symbol, string Action, string CloseWhen, DateOnly? CloseOn);
public record Viewpoint(string Symbol, string Action, string Priority, string Change, string Thesis,
    string BearCase, string Invalidation, string Catalyst, string Horizon, Citation[] Sources,
    string? Fundamentals = null, string? Expectations = null, string? Funding = null, decimal? TargetPct = null,
    Scenarios? Value = null, EquityModel? Dcf = null, decimal? ReferencePrice = null,
    DateOnly? PriceDate = null, string? Currency = null, EntryBand? Entry = null,
    string? CloseWhen = null, DateOnly? CloseOn = null);
public record BriefInput(string RunKey, string SnapshotKey, DateOnly Day, string Headline, string Summary,
    string Macro, string Risk, string[] Warnings, Viewpoint[] Calls, Citation[] Sources, ClosedIdea[]? ClosedIdeas = null);
public record Feedback(string Choice, string? Note);
public record Holding(string Symbol, decimal Quantity, decimal? Weight, string Currency, decimal? Price, string? PriceDate);
public record Snapshot(string Key, string Currency, string? Benchmark, decimal? Cash, Holding[] Holdings, IdeaRef[]? Continuing = null);

public static class ResearchBook
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
        { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    public static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(4));
    public static BriefInput Parse(string data) => JsonSerializer.Deserialize<BriefInput>(data, Json)
        ?? throw new ArgumentException("Missing report.");
    public static Snapshot Capture(PortfolioDto book)
    {
        var rows = book.Positions.OrderBy(x => x.Instrument.Symbol, StringComparer.Ordinal).Select(x =>
            new Holding(x.Instrument.Symbol, x.Quantity, x.Weight, x.Instrument.Currency,
                x.Instrument.LastPrice, x.Instrument.LastPriceDate)).ToArray();
        // Quote changes should not invalidate a long-running review. Ledger changes should.
        var state = new { book.Id, book.BaseCurrency, book.Benchmark, book.Summary.Cash,
            positions = rows.Select(x => new { x.Symbol, x.Quantity, x.Currency }) };
        var key = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(state)));
        return new(key, book.BaseCurrency, book.Benchmark, book.Summary.Cash, rows);
    }
    public static object Detail(InvestmentBrief b) => new { b.Id, b.Published, b.PortfolioId,
        report = Parse(b.Report), snapshot = JsonSerializer.Deserialize<Snapshot>(b.Snapshot, Json) };
    // Keep only references on the new snapshot. Historical calls remain in their original
    // report and never become fresh recommendations or new observations in performance metrics.
    public static IdeaRef[] OpenIdeas(InvestmentBrief brief, DateOnly day)
    {
        var report = Parse(brief.Report);
        var prior = JsonSerializer.Deserialize<Snapshot>(brief.Snapshot, Json)?.Continuing ?? [];
        return report.Calls.Where(c => c.Action is "watch" or "buy")
            .Select(c => new IdeaRef(brief.Id, report.Day, c.Symbol, c.Action, c.CloseWhen ?? c.Invalidation, c.CloseOn))
            .Concat(prior).Where(i => i.CloseOn == null || i.CloseOn > day).DistinctBy(i => i.Symbol).ToArray();
    }

    public static (IdeaRef[] Continuing, string? Error) Carry(IdeaRef[] open, BriefInput next)
    {
        var replaced = next.Calls.Select(c => c.Symbol).ToHashSet();
        foreach (var close in next.ClosedIdeas ?? [])
        {
            if (close == null || !open.Any(i => i.Symbol == close.Symbol) || !replaced.Add(close.Symbol) ||
                (close.Reason?.Trim().Length ?? 0) is < 16 or > 2000 ||
                close.Sources is not { Length: > 0 } || Bad(close.Sources, next.Day))
                return ([], "Close only an open idea, once, with a specific reason and dated sources. Omit it from current calls.");
        }
        return (open.Where(i => !replaced.Contains(i.Symbol) && (i.CloseOn == null || i.CloseOn > next.Day)).ToArray(), null);
    }

    static bool Blank(string? s) => string.IsNullOrWhiteSpace(s);
    static bool Bad(Citation[]? sources, DateOnly day) => sources == null || sources.Length > 20 ||
        sources.Any(s => s == null || Blank(s.Title) || s.Date == default || s.Date > day ||
            !Uri.TryCreate(s.Url, UriKind.Absolute, out var u) || u.Scheme != "https" || u.Host.Length == 0 || u.UserInfo != "");

    public static string? CheckEntry(Viewpoint c, Holding? holding, DateOnly day)
    {
        if ((c.CloseOn != null || c.CloseWhen != null) && (c.Action is not ("buy" or "watch") ||
            c.CloseOn <= day || c.CloseWhen != null && c.CloseWhen.Trim().Length is < 16 or > 1000))
            return $"{c.Symbol}: only opportunities take a specific closeWhen condition or future closeOn date.";
        bool proposed = c.Action is "buy" or "add";
        if (c.Entry is not {} band)
            return proposed ? $"{c.Symbol}: supply an evidence-based entry range, or use watch/review." : null;
        if ((!proposed && c.Action != "watch") || c.Value is not {} v || band.Low <= 0 ||
            band.Low >= band.High || band.High >= v.Base || band.High <= v.Bear ||
            decimal.Round(band.Low, 4) != band.Low || decimal.Round(band.High, 4) != band.High ||
            (band.ValidThrough != null && band.ValidThrough != day) || (band.Rationale?.Trim().Length ?? 0) is < 40 or > 2000)
            return $"{c.Symbol}: check entry prices, valuation, rationale and report day.";
        var quote = holding?.Price ?? c.ReferencePrice;
        if (proposed && (quote == null || quote < band.Low || quote > band.High))
            return $"{c.Symbol}: quote outside the entry range. Use watch/review.";
        return null;
    }

    static string? Check(BriefInput b, Snapshot snap)
    {
        if (b.SnapshotKey != snap.Key) return "Holdings changed. Fetch context again.";
        if (b.Day != Today) return "Use today's date in Asia/Yerevan.";
        if (Blank(b.RunKey) || !Regex.IsMatch(b.RunKey, @"\A[A-Za-z0-9._-]{1,100}\z") ||
            Blank(b.Headline) || b.Headline.Length > 180 || Blank(b.Summary) || Blank(b.Macro) || Blank(b.Risk))
            return "Provide runKey, headline (180 characters max), summary, macro and risk.";
        if (b.Calls == null || b.Calls.Length > 250 || b.Warnings == null || b.Warnings.Any(Blank) ||
            Bad(b.Sources, b.Day) || (b.Sources.Length == 0 && b.Warnings.Length == 0))
            return "Provide calls, warnings and dated HTTPS sources. Explain any missing evidence.";
        var held = snap.Holdings.ToDictionary(x => x.Symbol);
        var seen = new HashSet<string>();
        decimal targets = 0;
        foreach (var c in b.Calls)
        {
            if (c == null || Blank(c.Symbol) || !Regex.IsMatch(c.Symbol, @"\A[A-Z0-9.^_-]{1,20}\z") || !seen.Add(c.Symbol))
                return "Use one unique uppercase symbol per call.";
            held.TryGetValue(c.Symbol, out var h);
            if (h == null ? c.Action is not ("buy" or "watch") : c.Action is not ("add" or "hold" or "trim" or "exit" or "review"))
                return $"Action conflicts with holdings for {c.Symbol}.";
            if (c.Priority is not ("high" or "normal" or "low") ||
                new[] { c.Change, c.Thesis, c.BearCase, c.Invalidation, c.Catalyst, c.Horizon }.Any(Blank))
                return $"Incomplete case for {c.Symbol}.";
            if (Bad(c.Sources, b.Day) || (c.Sources.Length == 0 && (c.Action != "review" || b.Warnings.Length == 0)))
                return $"Include dated HTTPS evidence for {c.Symbol} or mark review with warning.";
            if (c.Currency != null && !Regex.IsMatch(c.Currency, @"\A[A-Z]{3}\z")) return "Use ISO currency codes.";
            if (c.ReferencePrice != null && (c.ReferencePrice <= 0 || c.PriceDate is null || c.PriceDate == default(DateOnly)
                || c.PriceDate > b.Day || c.Currency == null || h != null)) return "Only new ideas take a positive dated quote with currency.";
            if (c.Value is {} v && (v.Bear < 0 || v.Base <= 0 || v.Bear > v.Base || v.Base > v.Bull ||
                Blank(v.Method) || Blank(v.Currency) || v.Currency != (h?.Currency ?? c.Currency)))
                return $"Invalid bear/base/bull values or currency for {c.Symbol}.";
            if (CheckEntry(c, h, b.Day) is {} issue) return issue;
            if (c.Dcf != null && (!Valuation.Valid(c.Dcf) || c.Value == null)) return "Invalid DCF assumptions or missing value.";
            if (c.Action is "buy" or "add" or "exit" or "trim")
            {
                if (Blank(c.Funding) || Blank(c.Fundamentals) || Blank(c.Expectations))
                    return $"Explain fundamentals, pricing and capital allocation for {c.Symbol}.";
                if ((c.Action is "buy" or "add") && c.Value == null) return "New exposure requires valuation scenarios.";
                var date = h?.PriceDate ?? c.PriceDate?.ToString("yyyy-MM-dd");
                if ((h?.Price ?? c.ReferencePrice ?? 0) <= 0 || !DateOnly.TryParse(date, out var d) || d > b.Day || d < b.Day.AddDays(-5))
                    return $"Missing or stale quote for {c.Symbol}. Use review or watch.";
            }
            if (c.TargetPct is decimal target)
            {
                if (target < 0 || target > 100 || c.Action is "review" or "watch" ||
                    (c.Action == "exit" && target != 0) || (c.Action == "buy" && target == 0) ||
                    (h != null && (h.Weight == null || c.Action == "add" && target <= h.Weight ||
                     c.Action == "trim" && (target >= h.Weight || target == 0) || c.Action == "hold" && target != h.Weight)))
                    return $"Invalid target for {c.Symbol}.";
                targets += target;
            }
        }
        var missing = held.Keys.Except(seen).ToArray();
        if (missing.Length > 0) return "Missing holdings: " + string.Join(", ", missing);
        if (b.Calls.Any(c => c.TargetPct != null) &&
            (targets > 100.01m || b.Calls.Any(c => c.Action != "watch" && c.TargetPct == null) ||
             snap.Holdings.Any(h => h.Weight == null))) return "Use complete, priced targets up to 100% or omit all targets.";
        return null;
    }

    public static async Task<object> Publish(RoadmapDbContext db, Guid id, string input)
    {
        if (input.Length > 250000) return new { error = "Report larger than 250000 characters." };
        BriefInput b;
        try { b = Parse(input); }
        catch (Exception ex) when (ex is JsonException or ArgumentException) { return new { error = ex.Message }; }
        var data = JsonSerializer.Serialize(b, Json);
        async Task<object?> Retry()
        {
            var prior = await db.InvestmentBriefs.AsNoTracking().SingleOrDefaultAsync(x => x.PortfolioId == id && x.RunKey == b.RunKey);
            if (prior == null) return null;
            if (JsonSerializer.Serialize(Parse(prior.Report), Json) == data) return new { prior.Id, prior.Published, reused = true };
            return new { error = "This runKey already exists with different content. Publish a new revision." };
        }
        if (await Retry() is {} retry) return retry;
        var p = await db.Portfolios.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id);
        if (p == null) return new { error = "Unknown portfolio." };
        var snap = Capture(await PortfolioLogic.OverviewAsync(db, p));
        if (Check(b, snap) is {} problem) return new { error = problem };
        // Committee reports and standalone reports have separate publication histories.
        var desk = b.RunKey.StartsWith("desk-", StringComparison.Ordinal);
        var previous = await db.InvestmentBriefs.AsNoTracking().Where(x => x.PortfolioId == id &&
                x.RunKey.StartsWith("desk-") == desk)
            .OrderByDescending(x => x.Published).ThenBy(x => x.Id).FirstOrDefaultAsync();
        var (continuing, error) = Carry(previous == null ? [] : OpenIdeas(previous, b.Day), b);
        if (error != null) return new { error };
        snap = snap with { Continuing = continuing };
        var row = new InvestmentBrief { PortfolioId = id, Day = b.Day, RunKey = b.RunKey, Headline = b.Headline,
            Report = data, Snapshot = JsonSerializer.Serialize(snap, Json) };
        db.InvestmentBriefs.Add(row);
        try { await db.SaveChangesAsync(); }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: "23505" })
        {
            db.Entry(row).State = EntityState.Detached;
            if (await Retry() is {} saved) return saved;
            throw;
        }
        return new { row.Id, row.Published, reused = false };
    }

    public static async Task<object> Context(RoadmapDbContext db, Guid id)
    {
        var p = await db.Portfolios.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id);
        if (p == null) return new { error = "Unknown portfolio." };
        var current = await PortfolioLogic.OverviewAsync(db, p);
        var latest = await db.InvestmentBriefs.AsNoTracking().Where(b => b.PortfolioId == id)
            .OrderByDescending(x => x.Published).FirstOrDefaultAsync();
        var decisions = await (from d in db.ResearchDecisions.AsNoTracking() join b in db.InvestmentBriefs on d.BriefId equals b.Id
                               where b.PortfolioId == id orderby d.Created descending select d).Take(25).ToListAsync();
        return new { day = Today, id, p.Name, snapshot = Capture(current), current.Summary, current.Allocation,
            latest = latest == null ? null : Detail(latest), decisions };
    }
}
