namespace Roadmap.Api.Entities;

// Publication is immutable. The snapshot lives with the analysis so later ledger
// edits, FX moves and re-pricing cannot rewrite what the reviewer actually saw.
public sealed class InvestmentBrief
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid PortfolioId { get; set; }
    public DateOnly Day { get; set; }
    public DateTime Published { get; set; } = DateTime.UtcNow;
    public string RunKey { get; set; } = "";
    public string Headline { get; set; } = "";
    public string Report { get; set; } = "";
    public string Snapshot { get; set; } = "";
}

// A decision is never a transaction. Preserve changes of mind as separate events.
public sealed class ResearchDecision
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid BriefId { get; set; }
    public DateTime Created { get; set; } = DateTime.UtcNow;
    public string Symbol { get; set; } = "";
    public string Choice { get; set; } = "";
    public string Note { get; set; } = "";
}
