namespace Roadmap.Api.Entities;

/// <summary>
/// The reader's own judgment of one newsletter story — the calibration set for the newsletter agent.
///
/// Rated from the card in the tab (or over MCP) on the agent's own bands: must read (90+), high value
/// (80s), worth a scan (70s), context (60s), or cut (should not have been shown). The agent reads every
/// rating before it scores the next edition and uses them as its worked examples, and a rated story
/// that comes round again takes the reader's band instead of a fresh guess (see
/// <c>NewsletterRatingLogic</c>).
///
/// Keyed by the story's normalised URL, so a story keeps its rating across the editions it appears in.
/// Never pruned with the editions: the ratings outlive the 14-day window on purpose.
/// </summary>
public class NewsletterRating
{
    /// <summary>The story's URL, normalised (<c>NewsletterRatingLogic.KeyOf</c>) — the identity across editions.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>The URL as the card carried it.</summary>
    public string Url { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    /// <summary>The edition's category key: tips, coding, models, agents, rag, local, data, craft.</summary>
    public string? Category { get; set; }

    public string? Source { get; set; }

    /// <summary>The story's own date as the card showed it (YYYY-MM-DD).</summary>
    public string? StoryDate { get; set; }

    /// <summary>The card's summary, kept so a rating stays a readable example once the edition is pruned.</summary>
    public string? Summary { get; set; }

    /// <summary>What the agent scored it, on the card the reader rated.</summary>
    public int? ModelScore { get; set; }

    /// <summary>must | high | scan | context | cut.</summary>
    public string Band { get; set; } = string.Empty;

    /// <summary>Why, in the reader's words — the most useful part of a rating.</summary>
    public string? Note { get; set; }

    /// <summary>The edition the card was rated in.</summary>
    public DateOnly? IssueDate { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
