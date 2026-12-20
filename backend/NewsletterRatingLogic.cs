using Microsoft.EntityFrameworkCore;
using Roadmap.Api.Data;
using Roadmap.Api.Entities;

namespace Roadmap.Api;

/// <summary>A band the reader can put a story in, on the newsletter agent's own scale.</summary>
public record NewsletterBand(string Key, string Label, int Min, int Max, int Target);

/// <summary>A rating as written from the tab (REST PUT) or over MCP.</summary>
/// <remarks>
/// Upsert by URL. <c>Band</c> is required for a story not rated yet; afterwards null keeps it, so a note can be
/// added on its own. <c>Note</c>: null keeps, "" clears. The descriptive fields (title, summary, …) are refreshed
/// whenever they are sent, so the stored example matches the card the reader last saw.
/// </remarks>
public record RateNewsletterStoryRequest(string? Url, string? Band, string? Title, string? Category, string? Source,
    string? StoryDate, string? Summary, int? ModelScore, string? Note, string? IssueDate);

public record NewsletterRatingDto(string Key, string Url, string Title, string? Category, string? Source,
    string? StoryDate, string? Summary, int? ModelScore, string Band, string BandLabel, int BandMin, int BandMax,
    int BandTarget, string? Note, string? IssueDate, DateTime CreatedAt, DateTime UpdatedAt);

/// <summary>
/// The rules behind newsletter ratings, shared by the REST endpoints and the MCP tools so they cannot
/// drift on what a band means or which URL is "the same story".
/// </summary>
public static class NewsletterRatingLogic
{
    /// <summary>The newsletter's own bands (skills/ai-engineering-daily). Cut = should not have been shown at all.</summary>
    public static readonly IReadOnlyList<NewsletterBand> Bands =
    [
        new("must", "Must read (90+)", 90, 100, 95),
        new("high", "High value (80s)", 80, 89, 85),
        new("scan", "Worth a scan (70s)", 70, 79, 75),
        new("context", "Context (60s)", 60, 69, 65),
        new("cut", "Cut — should not be in the newsletter", 0, 59, 40),
    ];

    public static NewsletterBand? BandOf(string? key) =>
        Bands.FirstOrDefault(b => string.Equals(b.Key, key?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The identity of a story across editions: scheme and host lower-cased, "www." dropped, the fragment and
    /// utm_* tracking parameters removed, a trailing slash trimmed. Mirrored by <c>nlKey</c> in NewsletterPage.tsx.
    /// </summary>
    public static string KeyOf(string url)
    {
        var raw = url.Trim();
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var u)) return raw.ToLowerInvariant();
        var host = u.Host.ToLowerInvariant();
        if (host.StartsWith("www.")) host = host[4..];
        var path = u.AbsolutePath.TrimEnd('/');
        var query = string.Join("&", u.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !p.StartsWith("utm_", StringComparison.OrdinalIgnoreCase)));
        var port = u.IsDefaultPort ? "" : $":{u.Port}";
        return $"{u.Scheme.ToLowerInvariant()}://{host}{port}{path}{(query.Length > 0 ? "?" + query : "")}";
    }

    public static NewsletterRatingDto ToDto(NewsletterRating r)
    {
        var b = BandOf(r.Band) ?? Bands[Bands.Count - 1];
        return new(r.Key, r.Url, r.Title, r.Category, r.Source, r.StoryDate, r.Summary, r.ModelScore, b.Key, b.Label,
            b.Min, b.Max, b.Target, r.Note, r.IssueDate?.ToString("yyyy-MM-dd"), r.CreatedAt, r.UpdatedAt);
    }

    public static async Task<List<NewsletterRatingDto>> ListAsync(RoadmapDbContext db, string? category = null)
    {
        var q = db.NewsletterRatings.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(category)) q = q.Where(r => r.Category == category.Trim().ToLower());
        var rows = await q.OrderByDescending(r => r.UpdatedAt).ToListAsync();
        return rows.Select(ToDto).ToList();
    }

    /// <summary>Insert or update one rating. Returns the error to show, or the stored rating.</summary>
    public static async Task<(string? Error, NewsletterRatingDto? Rating, bool Created)> UpsertAsync(
        RoadmapDbContext db, RateNewsletterStoryRequest x)
    {
        if (string.IsNullOrWhiteSpace(x.Url)) return ("url is required.", null, false);
        NewsletterBand? band = null;
        if (!string.IsNullOrWhiteSpace(x.Band))
        {
            band = BandOf(x.Band);
            if (band is null) return ($"Unknown band '{x.Band}'. Use one of: {string.Join(", ", Bands.Select(b => b.Key))}.", null, false);
        }
        if (x.ModelScore is < 0 or > 100) return ("model_score must be 0-100.", null, false);
        DateOnly? issueDate = null;
        if (!string.IsNullOrWhiteSpace(x.IssueDate))
        {
            if (!DateOnly.TryParse(x.IssueDate, out var d)) return ("Invalid issue date (YYYY-MM-DD).", null, false);
            issueDate = d;
        }

        var url = x.Url.Trim();
        var key = KeyOf(url);
        if (key.Length > 2048) return ("url is too long.", null, false);
        var r = await db.NewsletterRatings.FindAsync(key);
        var created = r is null;
        if (r is null)
        {
            if (band is null) return ("band is required to rate a story for the first time.", null, false);
            r = new NewsletterRating { Key = key, Url = url, Title = url };
            db.NewsletterRatings.Add(r);
        }

        static string? Cap(string? s, int n) => s is null ? null : (s.Length > n ? s[..n] : s);
        if (band is not null) r.Band = band.Key;
        r.Url = url;
        if (!string.IsNullOrWhiteSpace(x.Title)) r.Title = Cap(x.Title.Trim(), 512)!;
        if (!string.IsNullOrWhiteSpace(x.Category)) r.Category = Cap(x.Category.Trim().ToLowerInvariant(), 32);
        if (!string.IsNullOrWhiteSpace(x.Source)) r.Source = Cap(x.Source.Trim(), 256);
        if (!string.IsNullOrWhiteSpace(x.StoryDate)) r.StoryDate = Cap(x.StoryDate.Trim(), 32);
        if (!string.IsNullOrWhiteSpace(x.Summary)) r.Summary = Cap(x.Summary.Trim(), 4000);
        if (x.ModelScore is not null) r.ModelScore = x.ModelScore;
        if (issueDate is not null) r.IssueDate = issueDate;
        if (x.Note is not null) r.Note = x.Note.Trim().Length == 0 ? null : Cap(x.Note.Trim(), 2000);
        r.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync();
        return (null, ToDto(r), created);
    }

    public static async Task<bool> DeleteAsync(RoadmapDbContext db, string url)
    {
        var r = await db.NewsletterRatings.FindAsync(KeyOf(url));
        if (r is null) return false;
        db.NewsletterRatings.Remove(r);
        await db.SaveChangesAsync();
        return true;
    }

    /// <summary>
    /// Where the agent and the reader disagree, per band: how many stories the reader put there and what the
    /// agent had scored them. A band whose model scores sit outside its range is the calibration error to fix.
    /// </summary>
    public static object Calibration(IReadOnlyList<NewsletterRatingDto> ratings) => Bands.Select(b =>
    {
        var inBand = ratings.Where(r => r.Band == b.Key).ToList();
        var scored = inBand.Where(r => r.ModelScore is not null).Select(r => r.ModelScore!.Value).ToList();
        return new
        {
            band = b.Key,
            label = b.Label,
            readerCount = inBand.Count,
            modelScoreAvg = scored.Count > 0 ? Math.Round(scored.Average(), 1) : (double?)null,
            modelScoreMin = scored.Count > 0 ? scored.Min() : (int?)null,
            modelScoreMax = scored.Count > 0 ? scored.Max() : (int?)null,
            modelTooLow = scored.Count(s => s < b.Min),
            modelTooHigh = scored.Count(s => s > b.Max),
        };
    }).ToList();
}
