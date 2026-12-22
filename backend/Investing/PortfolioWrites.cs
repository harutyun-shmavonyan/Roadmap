using Microsoft.EntityFrameworkCore;
using Roadmap.Api.Data;
using Roadmap.Api.Entities;

namespace Roadmap.Api.Investing;

/// <summary>One row of a bulk import. <c>Ref</c> names a buy so that a sell in the same batch can close it with <c>LotRef</c>.</summary>
public record ImportTransaction(string? Ref, string? Type, string? Date, string? Symbol, decimal? Quantity, decimal? Price,
    decimal? Fees, decimal? Amount, string? LotRef, string? Note);

public record ImportRequest(List<ImportTransaction>? Transactions, bool? Replace);
public record ImportPrice(string? Date, decimal Close);

/// <summary>
/// The Portfolio tab's writes, each used by both the REST endpoint and the MCP tool. Every one
/// that touches the ledger judges it as it would stand afterwards and refuses what would not add up.
/// </summary>
public static class PortfolioWrites
{
    public static async Task<(TransactionDto? Dto, string? Error)> AddTransactionAsync(RoadmapDbContext db, MarketData market, Portfolio portfolio, SaveTransactionRequest req, CancellationToken ct = default)
    {
        var t = new PortfolioTransaction { Id = Guid.NewGuid(), PortfolioId = portfolio.Id };
        var error = await PortfolioLogic.ApplyAsync(db, market, t, req, patch: false, ct)
            ?? await PortfolioLogic.ValidateAsync(db, portfolio, [t], null, ct);
        if (error is not null) return (null, error);
        db.PortfolioTransactions.Add(t);
        await db.SaveChangesAsync(ct);
        return (await DtoAsync(db, portfolio, t, ct), null);
    }

    public static async Task<(TransactionDto? Dto, string? Error, bool NotFound)> UpdateTransactionAsync(RoadmapDbContext db, MarketData market, Guid id, SaveTransactionRequest req, bool patch, CancellationToken ct = default)
    {
        var t = await db.PortfolioTransactions.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return (null, null, true);
        var portfolio = await db.Portfolios.FirstAsync(p => p.Id == t.PortfolioId, ct);
        var error = await PortfolioLogic.ApplyAsync(db, market, t, req, patch, ct)
            ?? await PortfolioLogic.ValidateAsync(db, portfolio, [t], null, ct);
        if (error is not null) return (null, error, false);
        await db.SaveChangesAsync(ct);
        return (await DtoAsync(db, portfolio, t, ct), null, false);
    }

    public static async Task<(bool Deleted, string? Error, bool NotFound)> DeleteTransactionAsync(RoadmapDbContext db, Guid id, CancellationToken ct = default)
    {
        var t = await db.PortfolioTransactions.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return (false, null, true);
        var portfolio = await db.Portfolios.FirstAsync(p => p.Id == t.PortfolioId, ct);
        if (t.Type == "buy" && await db.PortfolioTransactions.AnyAsync(x => x.LotId == t.Id, ct))
            return (false, "a sale closes this buy; delete or re-point the sale first.", false);
        var error = await PortfolioLogic.ValidateAsync(db, portfolio, [], [t.Id], ct);
        if (error is not null) return (false, "without this buy: " + error, false);
        db.PortfolioTransactions.Remove(t);
        await db.SaveChangesAsync(ct);
        return (true, null, false);
    }

    static async Task<TransactionDto> DtoAsync(RoadmapDbContext db, Portfolio portfolio, PortfolioTransaction t, CancellationToken ct)
    {
        var c = await PortfolioLogic.ContextForAsync(db, portfolio, [t], ct);
        return PortfolioLogic.ToDto(c, t);
    }

    /// <summary>
    /// Many transactions at once, all or nothing. With <paramref name="replace"/> they become the
    /// portfolio's whole ledger. Symbols must already exist as instruments or be known to the price
    /// provider; a row's <c>lotRef</c> points at the <c>ref</c> of a buy in the same batch.
    /// </summary>
    public static async Task<(object? Result, string? Error)> ImportAsync(RoadmapDbContext db, MarketData market, Portfolio portfolio, List<ImportTransaction> rows, bool replace, CancellationToken ct = default)
    {
        if (rows.Count == 0) return (null, "transactions is empty.");
        if (rows.Count > 5000) return (null, "at most 5000 transactions per import.");
        var created = new List<PortfolioTransaction>();
        var byRef = new Dictionary<string, PortfolioTransaction>(StringComparer.OrdinalIgnoreCase);
        var stamp = DateTime.UtcNow;
        for (var n = 0; n < rows.Count; n++)
        {
            var row = rows[n];
            // Rows keep their order within a day: CreatedAt breaks the tie when the ledger is replayed.
            var t = new PortfolioTransaction { Id = Guid.NewGuid(), PortfolioId = portfolio.Id, CreatedAt = stamp.AddTicks(n) };
            var req = new SaveTransactionRequest(row.Type, row.Date, row.Symbol, row.Quantity, row.Price, row.Fees, row.Amount, null, row.Note);
            var error = await PortfolioLogic.ApplyAsync(db, market, t, req, patch: false, ct);
            if (error is not null) return (null, $"row {n + 1} ({row.Type} {row.Symbol} {row.Date}): {error}");
            if (!string.IsNullOrWhiteSpace(row.Ref))
            {
                if (!byRef.TryAdd(row.Ref.Trim(), t)) return (null, $"row {n + 1}: ref '{row.Ref}' is used twice.");
            }
            created.Add(t);
        }
        for (var n = 0; n < rows.Count; n++)
        {
            if (string.IsNullOrWhiteSpace(rows[n].LotRef)) continue;
            if (created[n].Type != "sell") return (null, $"row {n + 1}: only a sell takes lotRef.");
            if (!byRef.TryGetValue(rows[n].LotRef!.Trim(), out var buy)) return (null, $"row {n + 1}: lotRef '{rows[n].LotRef}' matches no ref in this import.");
            created[n].LotId = buy.Id;
        }

        var existing = await db.PortfolioTransactions.Where(t => t.PortfolioId == portfolio.Id).ToListAsync(ct);
        var problem = await PortfolioLogic.ValidateAsync(db, portfolio, created, replace ? existing.Select(t => t.Id) : null, ct);
        if (problem is not null) return (null, problem);

        if (replace) db.PortfolioTransactions.RemoveRange(existing);
        db.PortfolioTransactions.AddRange(created);
        await db.SaveChangesAsync(ct);
        market.Kick();
        return (new { imported = created.Count, replaced = replace ? existing.Count : 0, portfolio = portfolio.Name }, null);
    }

    /// <summary>Daily closes loaded by hand or by an agent — for history no provider on the free plan reaches, or for a manual instrument.</summary>
    public static async Task<(object? Result, string? Error)> ImportPricesAsync(RoadmapDbContext db, Instrument inst, List<ImportPrice> prices, CancellationToken ct = default)
    {
        if (prices.Count == 0) return (null, "prices is empty.");
        var rows = new List<(Guid, DateOnly, decimal)>();
        var skipped = 0;
        foreach (var p in prices)
        {
            if (!PortfolioLogic.TryParseDate(p.Date, out var date)) return (null, $"'{p.Date}' is not a yyyy-MM-dd date.");
            if (p.Close <= 0) return (null, $"the close on {p.Date} must be above zero.");
            // Same rule as the provider backfill: before its listing day the ticker was something else.
            if (inst.ListedOn is DateOnly listed && date < listed) { skipped++; continue; }
            rows.Add((inst.Id, date, p.Close));
        }
        if (rows.Count == 0) return (null, $"every close is before {inst.Symbol}'s listing day ({PortfolioLogic.D(inst.ListedOn!.Value)}).");
        await MarketData.UpsertClosesAsync(db, rows, ct);
        await MarketData.ApplyLatestCloseAsync(db, inst, ct);
        await db.SaveChangesAsync(ct);
        var stored = await db.InstrumentPrices.Where(p => p.InstrumentId == inst.Id).GroupBy(p => 1)
            .Select(g => new { count = g.Count(), from = g.Min(p => p.Date), to = g.Max(p => p.Date) }).FirstAsync(ct);
        return (new { symbol = inst.Symbol, written = rows.Count, skippedBeforeListing = skipped, stored = stored.count, from = PortfolioLogic.D(stored.from), to = PortfolioLogic.D(stored.to) }, null);
    }

    public static async Task<(object? Result, string? Error)> AddSplitAsync(RoadmapDbContext db, MarketData market, Instrument inst, SaveSplitRequest req, CancellationToken ct = default)
    {
        if (!PortfolioLogic.TryParseDate(req.Date, out var date)) return (null, "date must be yyyy-MM-dd.");
        if (req.From <= 0 || req.To <= 0 || req.From == req.To) return (null, "from and to must be positive and different, e.g. from 1 to 10 for a 10-for-1 split.");
        if (await db.InstrumentSplits.AnyAsync(s => s.InstrumentId == inst.Id && s.ExDate == date, ct)) return (null, $"{inst.Symbol} already has a split on {req.Date}.");
        db.InstrumentSplits.Add(new InstrumentSplit
        {
            Id = Guid.NewGuid(), InstrumentId = inst.Id, ExDate = date, From = req.From, To = req.To, Source = "manual",
            PricesAdjusted = req.PricesAdjusted == true,
        });
        await db.SaveChangesAsync(ct);
        await market.ApplyDueSplitsAsync(db, ct);
        return (new { symbol = inst.Symbol, date = req.Date, from = req.From, to = req.To }, null);
    }

    /// <summary>Where prices stand: which providers are configured, how fresh the quotes are, what is still being fetched.</summary>
    public static async Task<object> StatusAsync(RoadmapDbContext db, MarketData market, CancellationToken ct = default)
    {
        var instruments = await db.Instruments.AsNoTracking().OrderBy(i => i.Symbol).ToListAsync(ct);
        var provider = instruments.Where(i => i.PriceSource == "polygon").ToList();
        var s = market.Status;
        return new
        {
            providers = new
            {
                polygon = market.Settings.HasPolygon ? "configured (end-of-day closes, history, splits, ticker directory)" : "not configured: set POLYGON_API_KEY",
                finnhub = market.Settings.HasFinnhub ? "configured (live quotes during the session; each day's last quote is stored as its close)" : "not configured: prices are the last close; set FINNHUB_API_KEY for live quotes",
                priceSheet = market.Settings.HasSheet ? "configured (current prices from the user's Google Sheet of GOOGLEFINANCE formulas, one request)" : "not configured: set PRICE_SHEET_CSV_URL",
                ecb = "public reference rates, fetched when a second currency is in use",
            },
            priceSheetUrl = market.Settings.PriceSheetEditUrl,
            priceSheetReadAt = s.LastSheetAt,
            missingFromPriceSheet = market.Settings.HasSheet ? s.MissingFromSheet : null,
            marketOpen = UsMarketClock.IsRegularSession(DateTime.UtcNow),
            latestCloseExpected = PortfolioLogic.D(UsMarketClock.LastCloseDate(DateTime.UtcNow)),
            latestCloseStored = provider.Max(i => i.LastPriceDate) is DateOnly d ? PortfolioLogic.D(d) : null,
            lastRefreshAt = s.LastRefreshAt,
            lastLiveQuoteAt = s.LastLiveAt,
            lastFxAt = s.LastFxAt,
            lastError = s.LastError,
            lastErrorAt = s.LastErrorAt,
            instruments = instruments.Count,
            manuallyPriced = instruments.Where(i => i.PriceSource == "manual").Select(i => new { i.Symbol, lastPrice = i.LastPrice, lastPriceDate = i.LastPriceDate is DateOnly ld ? PortfolioLogic.D(ld) : null }),
            awaitingHistory = provider.Where(i => i.HistorySyncedAt is null).Select(i => i.Symbol),
            awaitingSplits = provider.Where(i => i.HistorySyncedAt is not null && i.SplitsSyncedAt is null).Select(i => i.Symbol),
            syncErrors = instruments.Where(i => i.SyncError is not null).Select(i => new { i.Symbol, error = i.SyncError }),
            behind = provider.Where(i => i.LastPriceDate is null || i.LastPriceDate < UsMarketClock.LastCloseDate(DateTime.UtcNow)).Select(i => i.Symbol),
        };
    }
}
