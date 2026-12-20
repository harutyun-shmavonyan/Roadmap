namespace Roadmap.Api.Entities;

/// <summary>
/// One pot of money in the Portfolio tab — "Long term", "Family". Everything the tab shows for it is
/// derived from its <see cref="PortfolioTransaction"/> ledger; nothing here is a running total.
/// </summary>
public class Portfolio
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";

    /// <summary>ISO code every total is reported in. Trades in another currency are converted at the ECB rate of their own day.</summary>
    public string BaseCurrency { get; set; } = "USD";

    /// <summary>
    /// True when deposits and withdrawals are recorded, so cash is a balance the ledger can state
    /// and the money that came in from outside is the deposits. False for a ledger of trades only:
    /// there, each buy is money in and each sale is money out.
    /// </summary>
    public bool TracksCash { get; set; }

    /// <summary>Symbol the return is compared with (an instrument that has stored prices), e.g. VOO.</summary>
    public string? Benchmark { get; set; }

    public string? Note { get; set; }
    public int SortOrder { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// A stock or an ETF, once, whoever holds or watches it. Carries the last quote; the daily closes
/// are <see cref="InstrumentPrice"/> rows, kept so that no chart depends on a provider answering.
/// </summary>
public class Instrument
{
    public Guid Id { get; set; }

    /// <summary>Upper-case ticker, unique. US symbols as the exchange writes them (BRK.B).</summary>
    public string Symbol { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>stock | etf — free text in the column so another kind is not a migration.</summary>
    public string Type { get; set; } = "stock";
    public string? Exchange { get; set; }
    public string Currency { get; set; } = "USD";

    /// <summary>polygon (priced by the market-data service) | manual (priced by hand: no documented free source).</summary>
    public string PriceSource { get; set; } = "polygon";

    /// <summary>Industry as the provider words it (SIC description); ETFs have none.</summary>
    public string? Sector { get; set; }

    /// <summary>
    /// The day this security started trading under this ticker. Tickers get reused — a fund's old
    /// symbol handed to a newly listed company — and a provider's history for the symbol runs straight through both.
    /// Closes before this day belong to something else and are not stored.
    /// </summary>
    public DateOnly? ListedOn { get; set; }

    public decimal? LastPrice { get; set; }
    /// <summary>The trading day <see cref="LastPrice"/> belongs to.</summary>
    public DateOnly? LastPriceDate { get; set; }
    /// <summary>When the quote was taken or entered (UTC).</summary>
    public DateTime? LastPriceAt { get; set; }
    /// <summary>The close before <see cref="LastPriceDate"/> — what "today's change" is measured from.</summary>
    public decimal? PrevClose { get; set; }
    /// <summary>polygon-eod | finnhub | manual | import.</summary>
    public string? LastPriceSource { get; set; }

    public DateTime? HistorySyncedAt { get; set; }
    public DateTime? SplitsSyncedAt { get; set; }
    public DateTime? DetailsSyncedAt { get; set; }
    /// <summary>The last thing the market-data service could not do for this instrument, in words.</summary>
    public string? SyncError { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>One daily close, split-adjusted to today's share count.</summary>
public class InstrumentPrice
{
    public Guid InstrumentId { get; set; }
    public DateOnly Date { get; set; }
    public decimal Close { get; set; }
}

/// <summary>
/// A share split: <see cref="From"/> old shares became <see cref="To"/> new ones on
/// <see cref="ExDate"/>. Trades are stored as they were made and scaled by the splits after them
/// when positions are computed, so a split never rewrites the ledger.
/// </summary>
public class InstrumentSplit
{
    public Guid Id { get; set; }
    public Guid InstrumentId { get; set; }
    public DateOnly ExDate { get; set; }
    public decimal From { get; set; }
    public decimal To { get; set; }
    /// <summary>polygon | manual.</summary>
    public string Source { get; set; } = "polygon";
    /// <summary>
    /// True once the closes stored before <see cref="ExDate"/> are on the new share count — at once
    /// when they were fetched after the split (the provider adjusts at query time), otherwise when
    /// the market-data service rescales them on the split's day.
    /// </summary>
    public bool PricesAdjusted { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// One line of a portfolio's ledger, exactly as it happened. Buys and sells carry
/// <see cref="Quantity"/> and <see cref="Price"/> in the instrument's currency and in the share
/// count of their own day; deposits, withdrawals, dividends and fees carry <see cref="Amount"/>.
/// </summary>
public class PortfolioTransaction
{
    public Guid Id { get; set; }
    public Guid PortfolioId { get; set; }
    public Guid? InstrumentId { get; set; }

    /// <summary>buy | sell | dividend | deposit | withdrawal | fee.</summary>
    public string Type { get; set; } = "buy";
    public DateOnly Date { get; set; }

    public decimal Quantity { get; set; }
    public decimal Price { get; set; }
    /// <summary>Commission on a buy or a sell, in the instrument's currency.</summary>
    public decimal Fees { get; set; }
    /// <summary>Cash amount for deposit / withdrawal / dividend / fee (dividends in the instrument's currency, the rest in the portfolio's).</summary>
    public decimal Amount { get; set; }

    /// <summary>
    /// On a sell: the buy it closes (specific identification). Null = first in, first out over
    /// whatever is still open.
    /// </summary>
    public Guid? LotId { get; set; }

    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Something worth buying one day: usually an instrument, sometimes only an idea in words.</summary>
public class WatchlistItem
{
    public Guid Id { get; set; }
    public Guid? InstrumentId { get; set; }
    /// <summary>What it is called in the list — the symbol, or the idea when there is no ticker.</summary>
    public string Title { get; set; } = "";
    public string? Reason { get; set; }
    /// <summary>1 = first in line. Null = not ranked.</summary>
    public int? Priority { get; set; }
    /// <summary>A price worth acting at, in the instrument's currency.</summary>
    public decimal? TargetPrice { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>ECB euro reference rate: one euro buys <see cref="PerEur"/> of <see cref="Currency"/> on <see cref="Date"/>.</summary>
public class FxRate
{
    public string Currency { get; set; } = "";
    public DateOnly Date { get; set; }
    public decimal PerEur { get; set; }
}
