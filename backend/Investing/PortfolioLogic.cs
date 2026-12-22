using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Roadmap.Api.Data;
using Roadmap.Api.Entities;

namespace Roadmap.Api.Investing;

// ─── What the tab and the tools read ───

public record InstrumentDto(Guid Id, string Symbol, string Name, string Type, string? Exchange, string Currency,
    string PriceSource, string? Sector, decimal? LastPrice, string? LastPriceDate, DateTime? LastPriceAt, decimal? PrevClose,
    string? LastPriceSource, decimal? DayChange, decimal? DayChangePct, bool HistoryReady, string? SyncError);

/// <summary>One open buy. Quantity and price are in today's share count; <c>SplitFactor</c> says how far that is from what was typed.</summary>
public record LotDto(Guid BuyId, string Date, decimal Quantity, decimal BoughtQuantity, decimal Price, decimal CostBasis,
    decimal? MarketValue, decimal? Gain, decimal? GainPct, int DaysHeld, decimal SplitFactor, string? Note);

public record PositionDto(InstrumentDto Instrument, decimal Quantity, decimal AvgCost, decimal CostBasis, decimal? MarketValue,
    decimal? DayChange, decimal? DayChangePct, decimal? Gain, decimal? GainPct, decimal? Weight, decimal Realized, decimal Dividends,
    string FirstBought, List<LotDto> Lots);

/// <summary>
/// One sale matched to the buy it closed. <c>SinceSold</c> is what the same shares would have
/// gained (+) or lost (−) had they been kept until now — the "was the sale right" number.
/// </summary>
public record ClosedLotDto(Guid SellId, Guid BuyId, string Symbol, string Name, decimal Quantity, string BuyDate, decimal BuyPrice,
    string SellDate, decimal SellPrice, decimal Cost, decimal Proceeds, decimal Gain, decimal? GainPct, int DaysHeld,
    decimal? PriceNow, decimal? SinceSold, decimal? SinceSoldPct, string Currency);

public record SummaryDto(string BaseCurrency, decimal MarketValue, decimal? Cash, decimal TotalValue, decimal CostBasis,
    decimal Unrealized, decimal? UnrealizedPct, decimal Realized, decimal Dividends, decimal Fees, decimal TotalGain,
    decimal NetInvested, decimal? DayChange, decimal? DayChangePct, decimal? Xirr, int Positions, int OpenLots,
    string? PricesAsOf, DateTime? QuotedAt, bool Live, List<string> Unpriced, List<string> Warnings);

public record AllocationSlice(string Key, string Label, decimal Value, decimal Weight);
public record AllocationDto(List<AllocationSlice> ByHolding, List<AllocationSlice> ByType, List<AllocationSlice> BySector, List<AllocationSlice> ByCurrency);
public record YearDto(int Year, decimal Realized, decimal Dividends, int Sales, decimal Bought, decimal Sold);

public record PortfolioDto(Guid Id, string Name, string BaseCurrency, bool TracksCash, string? Benchmark, string? Note,
    SummaryDto Summary, List<PositionDto> Positions, List<ClosedLotDto> Closed, AllocationDto Allocation, List<YearDto> ByYear);

public record PortfolioListItemDto(Guid Id, string Name, string BaseCurrency, bool TracksCash, string? Benchmark, string? Note, int SortOrder, SummaryDto Summary);

public record TransactionDto(Guid Id, string Type, string Date, string? Symbol, string? Name, decimal Quantity, decimal Price,
    decimal Fees, decimal Amount, string Currency, Guid? LotId, string? Note, decimal CashEffect, decimal SplitFactor);

/// <summary>
/// One day of the portfolio. <c>Twr</c> is the time-weighted index (1 at the start; money moving
/// in or out does not move it), <c>Bench</c> the benchmark's close. <c>Estimated</c> marks days
/// before stored prices begin, where more than 5% of the value is drawn between the user's own
/// trade prices rather than read from a stored close.
/// </summary>
public record SeriesPoint(string Date, decimal Value, decimal Invested, decimal Gain, decimal Twr, decimal? Bench, bool Estimated);
public record RangeStat(string Range, string From, decimal? ReturnPct, decimal? BenchmarkPct, decimal Gain, bool Estimated);
public record PerformanceDto(string BaseCurrency, string? Benchmark, string? PricedFrom, List<SeriesPoint> Points, List<RangeStat> Stats);

public record InstrumentDetailDto(InstrumentDto Instrument, List<SeriesClose> Closes, List<SplitDto> Splits, List<TradeMark> Trades, decimal? High52, decimal? Low52);
public record SeriesClose(string Date, decimal Close);
public record SplitDto(string Date, decimal From, decimal To, string Source);
public record TradeMark(string Portfolio, string Type, string Date, decimal Quantity, decimal Price);

public record WatchlistItemDto(Guid Id, string Title, InstrumentDto? Instrument, string? Reason, int? Priority, decimal? TargetPrice,
    decimal? ToTargetPct, decimal HeldQuantity, DateTime CreatedAt);

// ─── What a write carries ───

public record SavePortfolioRequest(string? Name, string? BaseCurrency, bool? TracksCash, string? Benchmark, string? Note, int? SortOrder);
public record SaveTransactionRequest(string? Type, string? Date, string? Symbol, decimal? Quantity, decimal? Price, decimal? Fees,
    decimal? Amount, Guid? LotId, string? Note);
public record SaveInstrumentRequest(string? Symbol, string? Name, string? Type, string? Exchange, string? Currency, string? PriceSource,
    string? Sector, decimal? Price, string? PriceDate, string? ListedOn = null);
public record SaveWatchlistRequest(string? Symbol, string? Title, string? Reason, int? Priority, decimal? TargetPrice);
public record SetPriceRequest(decimal Price, string? Date);
/// <summary><c>PricesAdjusted</c>: the stored closes are already on the new share count (true for anything fetched from the provider after the split).</summary>
public record SaveSplitRequest(string? Date, decimal From, decimal To, bool? PricesAdjusted = null);

public sealed class LedgerException(string message) : Exception(message);

/// <summary>Currency conversion from stored ECB fixes: the last fix on or before a day.</summary>
public sealed class FxTable
{
    readonly Dictionary<string, (DateOnly[] Dates, decimal[] Rates)> _rates = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Missing { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static async Task<FxTable> LoadAsync(RoadmapDbContext db, IEnumerable<string> currencies, CancellationToken ct = default)
    {
        var table = new FxTable();
        var all = currencies.Select(c => c.ToUpperInvariant()).Distinct().ToList();
        if (all.Count <= 1) return table;   // one currency: nothing to convert
        var needed = all.Where(c => c != "EUR").ToList();
        var rows = await db.FxRates.AsNoTracking().Where(r => needed.Contains(r.Currency)).OrderBy(r => r.Date).ToListAsync(ct);
        foreach (var g in rows.GroupBy(r => r.Currency))
            table._rates[g.Key] = (g.Select(r => r.Date).ToArray(), g.Select(r => r.PerEur).ToArray());
        return table;
    }

    decimal? PerEur(string currency, DateOnly date)
    {
        if (currency.Equals("EUR", StringComparison.OrdinalIgnoreCase)) return 1m;
        if (!_rates.TryGetValue(currency, out var s) || s.Dates.Length == 0) return null;
        var i = Array.BinarySearch(s.Dates, date);
        if (i < 0) i = ~i - 1;
        return s.Rates[Math.Max(i, 0)];
    }

    /// <summary>Multiply an amount in <paramref name="from"/> by this to state it in <paramref name="to"/>. 1 (and a note in <see cref="Missing"/>) when a rate is not stored yet.</summary>
    public decimal Rate(string from, string to, DateOnly date)
    {
        if (from.Equals(to, StringComparison.OrdinalIgnoreCase)) return 1m;
        var a = PerEur(from, date);
        var b = PerEur(to, date);
        if (a is null) Missing.Add(from.ToUpperInvariant());
        if (b is null) Missing.Add(to.ToUpperInvariant());
        return a is null || b is null ? 1m : b.Value / a.Value;
    }
}

/// <summary>
/// The Portfolio tab's rules, shared by REST and MCP so they cannot drift on what a position is.
///
/// <para><b>The ledger is the truth.</b> A portfolio is a list of transactions exactly as they
/// happened; positions, lots, realised and unrealised gain, cash, the value-over-time series and
/// every return are computed from it on each read. Nothing is a stored running total, so an edited
/// or back-dated trade simply changes what is computed.</para>
///
/// <para><b>Lots.</b> Every buy is a lot. A sell closes the lot it names (specific identification)
/// or, when it names none, the oldest open ones first (FIFO). A sell of more than is open is refused
/// at write time, judged on the ledger as it would stand after the write.</para>
///
/// <para><b>Splits never rewrite the ledger.</b> A trade is stored in the share count of its own
/// day; reading scales it by the splits that came after (quantity × to/from, price ÷ the same),
/// which is the share count the stored closes are in.</para>
///
/// <para><b>Two kinds of portfolio.</b> One that records deposits and withdrawals has a cash
/// balance, and the money that came from outside is the deposits. One that records only trades has
/// no cash: each buy is money in and each sale money out. Returns are computed the same way on
/// either — time-weighted for comparing with a benchmark, money-weighted (XIRR) for what the
/// money actually earned.</para>
/// </summary>
public static class PortfolioLogic
{
    public static readonly string[] Types = ["buy", "sell", "dividend", "deposit", "withdrawal", "fee"];
    public const string DateFormat = "yyyy-MM-dd";

    public static string D(DateOnly d) => d.ToString(DateFormat, CultureInfo.InvariantCulture);
    public static bool TryParseDate(string? text, out DateOnly date) =>
        DateOnly.TryParseExact(text, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    static decimal R2(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);
    static decimal R4(decimal v) => Math.Round(v, 4, MidpointRounding.AwayFromZero);
    static decimal R6(decimal v) => Math.Round(v, 6, MidpointRounding.AwayFromZero);
    static decimal? Pct(decimal part, decimal whole) => whole == 0 ? null : R2(part / whole * 100m);

    public static string NormalizeSymbol(string? symbol) => (symbol ?? "").Trim().ToUpperInvariant();

    // ─── Ledger ───

    public sealed class OpenLot
    {
        public required PortfolioTransaction Buy { get; init; }
        public required Instrument Instrument { get; init; }
        /// <summary>Today's share count over the count on the buy's day.</summary>
        public required decimal Factor { get; init; }
        public required decimal Quantity { get; init; }   // as bought, in today's shares
        public decimal Remaining { get; set; }
        public required decimal Price { get; init; }      // per share, today's shares, instrument currency
        public required decimal FeePerShare { get; init; }
        public required decimal FxAtBuy { get; init; }    // instrument currency → base on the buy's day
        public decimal CostPerShareBase => (Price + FeePerShare) * FxAtBuy;
    }

    public sealed record ClosedLot(PortfolioTransaction Sell, OpenLot Lot, decimal Quantity, decimal SellPrice, decimal Cost, decimal Proceeds);

    /// <summary>Money crossing the portfolio's edge, in base currency. Positive = paid in.</summary>
    public sealed record Flow(DateOnly Date, decimal Amount);

    public sealed class Ledger
    {
        public List<OpenLot> Lots { get; } = [];
        public List<ClosedLot> Closed { get; } = [];
        public List<Flow> Flows { get; } = [];
        public Dictionary<Guid, decimal> Dividends { get; } = [];
        public decimal Cash { get; set; }
        public decimal Fees { get; set; }
        public decimal DividendTotal { get; set; }
        public List<string> Errors { get; } = [];
        public IEnumerable<OpenLot> Open => Lots.Where(l => l.Remaining > 0);
    }

    public sealed record Context(Portfolio Portfolio, List<PortfolioTransaction> Transactions, Dictionary<Guid, Instrument> Instruments,
        ILookup<Guid, InstrumentSplit> Splits, FxTable Fx, DateOnly Today);

    static int TypeOrder(string type) => type switch { "deposit" => 0, "buy" => 1, "sell" => 2, "dividend" => 3, "fee" => 4, _ => 5 };

    public static List<PortfolioTransaction> Ordered(IEnumerable<PortfolioTransaction> txs) =>
        txs.OrderBy(t => t.Date).ThenBy(t => TypeOrder(t.Type)).ThenBy(t => t.CreatedAt).ThenBy(t => t.Id).ToList();

    /// <summary>How many of today's shares one share on <paramref name="date"/> has become.</summary>
    public static decimal SplitFactor(IEnumerable<InstrumentSplit> splits, DateOnly date, DateOnly today)
    {
        var f = 1m;
        foreach (var s in splits)
            if (s.ExDate > date && s.ExDate <= today && s.From > 0) f *= s.To / s.From;
        return f;
    }

    public static async Task<Context> LoadAsync(RoadmapDbContext db, Portfolio portfolio, CancellationToken ct = default)
    {
        var txs = await db.PortfolioTransactions.AsNoTracking().Where(t => t.PortfolioId == portfolio.Id).ToListAsync(ct);
        return await ContextForAsync(db, portfolio, txs, ct);
    }

    public static async Task<Context> ContextForAsync(RoadmapDbContext db, Portfolio portfolio, List<PortfolioTransaction> txs, CancellationToken ct = default)
    {
        var ids = txs.Where(t => t.InstrumentId is not null).Select(t => t.InstrumentId!.Value).Distinct().ToList();
        var instruments = await db.Instruments.AsNoTracking().Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        var splits = (await db.InstrumentSplits.AsNoTracking().Where(s => ids.Contains(s.InstrumentId)).ToListAsync(ct)).ToLookup(s => s.InstrumentId);
        var fx = await FxTable.LoadAsync(db, instruments.Values.Select(i => i.Currency).Append(portfolio.BaseCurrency), ct);
        // Yerevan's date is never behind New York's, so it is the later "today" of the two.
        return new Context(portfolio, Ordered(txs), instruments, splits, fx, AppClock.Today());
    }

    /// <summary>Replay the transactions up to and including <paramref name="until"/> (default: all).</summary>
    public static Ledger Build(Context c, DateOnly? until = null)
    {
        var ledger = new Ledger();
        var lotsByBuy = new Dictionary<Guid, OpenLot>();
        var baseCur = c.Portfolio.BaseCurrency;
        var cashBook = c.Portfolio.TracksCash;

        foreach (var t in c.Transactions)
        {
            if (until is DateOnly cut && t.Date > cut) break;
            var inst = t.InstrumentId is Guid iid ? c.Instruments.GetValueOrDefault(iid) : null;
            var fx = inst is null ? 1m : c.Fx.Rate(inst.Currency, baseCur, t.Date);
            switch (t.Type)
            {
                case "buy" when inst is not null && t.Quantity > 0:
                {
                    var f = SplitFactor(c.Splits[inst.Id], t.Date, c.Today);
                    var qty = t.Quantity * f;
                    var lot = new OpenLot
                    {
                        Buy = t, Instrument = inst, Factor = f, Quantity = qty, Remaining = qty,
                        Price = t.Price / f, FeePerShare = t.Fees / qty, FxAtBuy = fx,
                    };
                    ledger.Lots.Add(lot);
                    lotsByBuy[t.Id] = lot;
                    var cost = (t.Quantity * t.Price + t.Fees) * fx;
                    ledger.Cash -= cost;
                    if (!cashBook) ledger.Flows.Add(new Flow(t.Date, cost));
                    break;
                }
                case "sell" when inst is not null && t.Quantity > 0:
                {
                    var f = SplitFactor(c.Splits[inst.Id], t.Date, c.Today);
                    var qty = t.Quantity * f;
                    var price = t.Price / f;
                    var feePerShare = t.Fees / qty;
                    var left = qty;
                    IEnumerable<OpenLot> order = t.LotId is Guid named && lotsByBuy.TryGetValue(named, out var target) && target.Instrument.Id == inst.Id
                        ? [target]
                        : ledger.Lots.Where(l => l.Instrument.Id == inst.Id && l.Remaining > 0);
                    foreach (var lot in order.ToList())
                    {
                        if (left <= 0) break;
                        var take = Math.Min(lot.Remaining, left);
                        if (take <= 0) continue;
                        lot.Remaining -= take;
                        left -= take;
                        ledger.Closed.Add(new ClosedLot(t, lot, take, price, take * lot.CostPerShareBase, take * (price - feePerShare) * fx));
                    }
                    // A hair of rounding from a split ratio is not an oversell.
                    if (left > 0.000001m * Math.Max(1m, qty))
                        ledger.Errors.Add(t.LotId is null
                            ? $"The sale of {Trim(t.Quantity)} {inst.Symbol} on {D(t.Date)} is {Trim(left / f)} more than was held that day."
                            : $"The sale of {Trim(t.Quantity)} {inst.Symbol} on {D(t.Date)} is {Trim(left / f)} more than is left in the lot it names.");
                    var proceeds = (t.Quantity * t.Price - t.Fees) * fx;
                    ledger.Cash += proceeds;
                    if (!cashBook) ledger.Flows.Add(new Flow(t.Date, -proceeds));
                    break;
                }
                case "dividend":
                {
                    var amount = t.Amount * fx;
                    ledger.Cash += amount;
                    ledger.DividendTotal += amount;
                    if (inst is not null) ledger.Dividends[inst.Id] = ledger.Dividends.GetValueOrDefault(inst.Id) + amount;
                    if (!cashBook) ledger.Flows.Add(new Flow(t.Date, -amount));
                    break;
                }
                case "fee":
                    ledger.Cash -= t.Amount;
                    ledger.Fees += t.Amount;
                    if (!cashBook) ledger.Flows.Add(new Flow(t.Date, t.Amount));
                    break;
                case "deposit":
                    ledger.Cash += t.Amount;
                    if (cashBook) ledger.Flows.Add(new Flow(t.Date, t.Amount));
                    break;
                case "withdrawal":
                    ledger.Cash -= t.Amount;
                    if (cashBook) ledger.Flows.Add(new Flow(t.Date, -t.Amount));
                    break;
            }
        }
        return ledger;
    }

    static string Trim(decimal v) => v.ToString("0.######", CultureInfo.InvariantCulture);

    // ─── Reading ───

    public static InstrumentDto ToDto(Instrument i)
    {
        decimal? change = i.LastPrice is decimal p && i.PrevClose is decimal pc ? p - pc : null;
        return new InstrumentDto(i.Id, i.Symbol, i.Name, i.Type, i.Exchange, i.Currency, i.PriceSource, i.Sector,
            i.LastPrice is decimal lp ? R4(lp) : null, i.LastPriceDate is DateOnly d ? D(d) : null, i.LastPriceAt,
            i.PrevClose is decimal c ? R4(c) : null, i.LastPriceSource,
            change is decimal ch ? R4(ch) : null, change is decimal ch2 && i.PrevClose is decimal pc2 ? Pct(ch2, pc2) : null,
            i.PriceSource == "manual" || i.HistorySyncedAt is not null, i.SyncError);
    }

    public static async Task<PortfolioDto> OverviewAsync(RoadmapDbContext db, Portfolio portfolio, CancellationToken ct = default)
    {
        var c = await LoadAsync(db, portfolio, ct);
        return Overview(c, Build(c));
    }

    public static PortfolioDto Overview(Context c, Ledger ledger)
    {
        var baseCur = c.Portfolio.BaseCurrency;
        var positions = new List<PositionDto>();
        var unpriced = new List<string>();
        decimal marketValue = 0, costBasis = 0, pricedCost = 0, dayChange = 0, dayBase = 0;
        var anyDay = false;
        DateOnly? asOf = null;
        DateTime? quotedAt = null;
        var live = false;

        var realizedBy = ledger.Closed.GroupBy(x => x.Lot.Instrument.Id).ToDictionary(g => g.Key, g => g.Sum(x => x.Proceeds - x.Cost));

        foreach (var g in ledger.Open.GroupBy(l => l.Instrument.Id))
        {
            var inst = g.First().Instrument;
            var fxNow = c.Fx.Rate(inst.Currency, baseCur, c.Today);
            var qty = g.Sum(l => l.Remaining);
            var cost = g.Sum(l => l.Remaining * l.CostPerShareBase);
            var nativeCost = g.Sum(l => l.Remaining * (l.Price + l.FeePerShare));
            decimal? mv = inst.LastPrice is decimal price ? qty * price * fxNow : null;
            decimal? posDay = null;
            if (inst.LastPrice is decimal p && inst.PrevClose is decimal pc)
            {
                // A lot bought on the quote's own day has moved from its purchase price, not from yesterday's close.
                posDay = g.Sum(l => l.Remaining * (p - (inst.LastPriceDate is DateOnly qd && l.Buy.Date >= qd ? l.Price : pc))) * fxNow;
                dayChange += posDay.Value; dayBase += qty * pc * fxNow; anyDay = true;
            }
            if (mv is decimal v)
            {
                marketValue += v; pricedCost += cost;
                if (inst.LastPriceDate is DateOnly d && (asOf is null || d > asOf)) asOf = d;
                if (inst.LastPriceAt is DateTime at && (quotedAt is null || at > quotedAt)) quotedAt = at;
                // "Live" is a claim about now: a quote taken during a session that has since ended is a close.
                live |= inst.LastPriceSource is "finnhub" or "sheet" && UsMarketClock.IsRegularSession(DateTime.UtcNow);
            }
            else unpriced.Add(inst.Symbol);
            costBasis += cost;

            var lots = g.OrderBy(l => l.Buy.Date).ThenBy(l => l.Buy.CreatedAt).Select(l =>
            {
                var lotCost = l.Remaining * l.CostPerShareBase;
                decimal? lotValue = inst.LastPrice is decimal lp ? l.Remaining * lp * fxNow : null;
                return new LotDto(l.Buy.Id, D(l.Buy.Date), R6(l.Remaining), R6(l.Quantity), R4(l.Price), R2(lotCost),
                    lotValue is decimal lv ? R2(lv) : null, lotValue is decimal lv2 ? R2(lv2 - lotCost) : null,
                    lotValue is decimal lv3 ? Pct(lv3 - lotCost, lotCost) : null,
                    c.Today.DayNumber - l.Buy.Date.DayNumber, R6(l.Factor), l.Buy.Note);
            }).ToList();

            positions.Add(new PositionDto(ToDto(inst), R6(qty), qty == 0 ? 0 : R4(nativeCost / qty), R2(cost),
                mv is decimal m ? R2(m) : null, posDay is decimal pd ? R2(pd) : null,
                posDay is decimal pd2 && mv is decimal m2 && m2 - pd2 != 0 ? Pct(pd2, m2 - pd2) : null,
                mv is decimal m3 ? R2(m3 - cost) : null, mv is decimal m4 ? Pct(m4 - cost, cost) : null,
                null, R2(realizedBy.GetValueOrDefault(inst.Id)), R2(ledger.Dividends.GetValueOrDefault(inst.Id)),
                D(g.Min(l => l.Buy.Date)), lots));
        }

        positions = positions.Select(p => p with { Weight = p.MarketValue is decimal v && marketValue > 0 ? Pct(v, marketValue) : null })
            .OrderByDescending(p => p.MarketValue ?? -1).ThenBy(p => p.Instrument.Symbol).ToList();

        var closed = ledger.Closed.OrderByDescending(x => x.Sell.Date).ThenBy(x => x.Lot.Instrument.Symbol).Select(x =>
        {
            var inst = x.Lot.Instrument;
            var fxNow = c.Fx.Rate(inst.Currency, baseCur, c.Today);
            decimal? since = inst.LastPrice is decimal p ? (p - x.SellPrice) * x.Quantity * fxNow : null;
            return new ClosedLotDto(x.Sell.Id, x.Lot.Buy.Id, inst.Symbol, inst.Name, R6(x.Quantity), D(x.Lot.Buy.Date), R4(x.Lot.Price),
                D(x.Sell.Date), R4(x.SellPrice), R2(x.Cost), R2(x.Proceeds), R2(x.Proceeds - x.Cost), Pct(x.Proceeds - x.Cost, x.Cost),
                x.Sell.Date.DayNumber - x.Lot.Buy.Date.DayNumber, inst.LastPrice is decimal lp ? R4(lp) : null,
                since is decimal s ? R2(s) : null, inst.LastPrice is decimal lp2 && x.SellPrice != 0 ? Pct(lp2 - x.SellPrice, x.SellPrice) : null,
                inst.Currency);
        }).ToList();

        var realized = ledger.Closed.Sum(x => x.Proceeds - x.Cost);
        var unrealized = marketValue - pricedCost;
        var cash = c.Portfolio.TracksCash ? ledger.Cash : (decimal?)null;
        var totalValue = marketValue + (cash ?? 0);
        var netInvested = ledger.Flows.Sum(f => f.Amount);
        var totalGain = unrealized + realized + ledger.DividendTotal - ledger.Fees;

        var warnings = new List<string>(ledger.Errors);
        if (unpriced.Count > 0) warnings.Add($"No price yet for {string.Join(", ", unpriced)}: left out of the market value and the gain.");
        if (c.Fx.Missing.Count > 0) warnings.Add($"No exchange rate stored yet for {string.Join(", ", c.Fx.Missing)}: converted 1:1 until the ECB rates are in.");
        if (cash is decimal cashNow && cashNow < -0.005m) warnings.Add($"Cash comes out at {R2(cashNow)} {baseCur}: a deposit is missing from the ledger, or a sale.");

        var summary = new SummaryDto(baseCur, R2(marketValue), cash is decimal cv ? R2(cv) : null, R2(totalValue), R2(costBasis),
            R2(unrealized), Pct(unrealized, pricedCost), R2(realized), R2(ledger.DividendTotal), R2(ledger.Fees), R2(totalGain),
            R2(netInvested), anyDay ? R2(dayChange) : null, anyDay ? Pct(dayChange, dayBase) : null,
            // A return on a value that leaves positions out would be a number about nothing.
            unpriced.Count > 0 ? null : Xirr(ledger.Flows, totalValue, c.Today), positions.Count, ledger.Open.Count(),
            asOf is DateOnly a ? D(a) : null, quotedAt, live, unpriced, warnings);

        return new PortfolioDto(c.Portfolio.Id, c.Portfolio.Name, baseCur, c.Portfolio.TracksCash, c.Portfolio.Benchmark, c.Portfolio.Note,
            summary, positions, closed, Allocation(positions, marketValue), ByYear(c, ledger));
    }

    static AllocationDto Allocation(List<PositionDto> positions, decimal total)
    {
        var priced = positions.Where(p => p.MarketValue is > 0).ToList();
        List<AllocationSlice> Group(Func<PositionDto, (string Key, string Label)> by) => priced
            .GroupBy(by).Select(g => new AllocationSlice(g.Key.Key, g.Key.Label, R2(g.Sum(p => p.MarketValue!.Value)),
                total > 0 ? R2(g.Sum(p => p.MarketValue!.Value) / total * 100m) : 0))
            .OrderByDescending(s => s.Value).ToList();
        return new AllocationDto(
            Group(p => (p.Instrument.Symbol, p.Instrument.Name)),
            Group(p => p.Instrument.Type == "etf" ? ("etf", "ETFs") : ("stock", "Stocks")),
            Group(p => p.Instrument.Type == "etf" ? ("etf", "ETFs") : (p.Instrument.Sector ?? "other", p.Instrument.Sector ?? "Not classified")),
            Group(p => (p.Instrument.Currency, p.Instrument.Currency)));
    }

    static List<YearDto> ByYear(Context c, Ledger ledger)
    {
        var baseCur = c.Portfolio.BaseCurrency;
        var years = new SortedDictionary<int, (decimal Realized, decimal Dividends, int Sales, decimal Bought, decimal Sold)>();
        void Add(int year, decimal realized = 0, decimal dividends = 0, int sales = 0, decimal bought = 0, decimal sold = 0)
        {
            var y = years.GetValueOrDefault(year);
            years[year] = (y.Realized + realized, y.Dividends + dividends, y.Sales + sales, y.Bought + bought, y.Sold + sold);
        }
        foreach (var x in ledger.Closed) Add(x.Sell.Date.Year, realized: x.Proceeds - x.Cost);
        foreach (var t in c.Transactions)
        {
            var inst = t.InstrumentId is Guid id ? c.Instruments.GetValueOrDefault(id) : null;
            var fx = inst is null ? 1m : c.Fx.Rate(inst.Currency, baseCur, t.Date);
            if (t.Type == "buy") Add(t.Date.Year, bought: (t.Quantity * t.Price + t.Fees) * fx);
            else if (t.Type == "sell") Add(t.Date.Year, sales: 1, sold: (t.Quantity * t.Price - t.Fees) * fx);
            else if (t.Type == "dividend") Add(t.Date.Year, dividends: t.Amount * fx);
        }
        return years.Reverse().Select(y => new YearDto(y.Key, R2(y.Value.Realized), R2(y.Value.Dividends), y.Value.Sales, R2(y.Value.Bought), R2(y.Value.Sold))).ToList();
    }

    /// <summary>
    /// Money-weighted annual return: the one rate at which every payment in, grown to today, adds up
    /// to what is there now. Null under ninety days of history — annualising a month says nothing.
    /// </summary>
    public static decimal? Xirr(List<Flow> flows, decimal valueNow, DateOnly today)
    {
        if (flows.Count == 0) return null;
        var first = flows.Min(f => f.Date);
        if (today.DayNumber - first.DayNumber < 90) return null;
        // Investor's side: paying in is negative, taking out and what is left today are positive.
        var cash = flows.Select(f => (Years: (f.Date.DayNumber - first.DayNumber) / 365.0, Amount: -(double)f.Amount)).ToList();
        cash.Add(((today.DayNumber - first.DayNumber) / 365.0, (double)valueNow));
        if (!cash.Any(x => x.Amount < 0) || !cash.Any(x => x.Amount > 0)) return null;
        double Npv(double rate) => cash.Sum(x => x.Amount / Math.Pow(1 + rate, x.Years));
        double lo = -0.9999, hi = 20;
        var fLo = Npv(lo);
        var fHi = Npv(hi);
        if (double.IsNaN(fLo) || double.IsNaN(fHi) || fLo * fHi > 0) return null;
        for (var i = 0; i < 200 && hi - lo > 1e-7; i++)
        {
            var mid = (lo + hi) / 2;
            var fMid = Npv(mid);
            if (fLo * fMid <= 0) { hi = mid; } else { lo = mid; fLo = fMid; }
        }
        return R2((decimal)((lo + hi) / 2 * 100));
    }

    // ─── Value over time ───

    /// <summary>
    /// An instrument's price on any day: the stored close (carried over days the market was shut)
    /// from the first stored day on; before that, a straight line between the prices the user
    /// actually traded at — flagged as estimated.
    /// </summary>
    public sealed class PriceSeries
    {
        readonly DateOnly[] _dates;
        readonly decimal[] _closes;
        readonly List<(DateOnly Date, decimal Price)> _anchors;

        public PriceSeries(List<InstrumentPrice> stored, IEnumerable<(DateOnly Date, decimal Price)> tradePrices, Instrument inst)
        {
            // A quote newer than the last stored close (a live price, or one set by hand) is the series' last point.
            if (inst.LastPrice is decimal quote && inst.LastPriceDate is DateOnly quoted && stored.Count > 0 && quoted > stored[^1].Date)
                stored = [.. stored, new InstrumentPrice { InstrumentId = inst.Id, Date = quoted, Close = quote }];
            _dates = stored.Select(p => p.Date).ToArray();
            _closes = stored.Select(p => p.Close).ToArray();
            DateOnly? firstStored = _dates.Length > 0 ? _dates[0] : null;
            var anchors = tradePrices.Where(a => a.Price > 0 && (firstStored is null || a.Date < firstStored))
                .GroupBy(a => a.Date).Select(g => (Date: g.Key, Price: g.Average(a => a.Price))).ToList();
            if (firstStored is DateOnly fs) anchors.Add((fs, _closes[0]));
            else if (inst.LastPrice is decimal lp && inst.LastPriceDate is DateOnly ld && anchors.All(a => a.Date != ld)) anchors.Add((ld, lp));
            _anchors = anchors.OrderBy(a => a.Date).ToList();
        }

        public DateOnly? FirstStored => _dates.Length > 0 ? _dates[0] : null;

        public (decimal? Price, bool Estimated) At(DateOnly d)
        {
            if (_dates.Length > 0 && d >= _dates[0])
            {
                var i = Array.BinarySearch(_dates, d);
                if (i < 0) i = ~i - 1;
                return (_closes[i], false);
            }
            if (_anchors.Count == 0) return (null, true);
            if (d <= _anchors[0].Date) return (_anchors[0].Price, true);
            for (var i = 1; i < _anchors.Count; i++)
            {
                if (d > _anchors[i].Date) continue;
                var (d0, p0) = _anchors[i - 1];
                var (d1, p1) = _anchors[i];
                var span = d1.DayNumber - d0.DayNumber;
                return (span == 0 ? p1 : p0 + (p1 - p0) * (d.DayNumber - d0.DayNumber) / span, true);
            }
            return (_anchors[^1].Price, true);
        }
    }

    public static async Task<PerformanceDto> PerformanceAsync(RoadmapDbContext db, Portfolio portfolio, CancellationToken ct = default)
    {
        var c = await LoadAsync(db, portfolio, ct);
        var baseCur = portfolio.BaseCurrency;
        if (c.Transactions.Count == 0) return new PerformanceDto(baseCur, portfolio.Benchmark, null, [], []);

        var ids = c.Instruments.Keys.ToList();
        var stored = (await db.InstrumentPrices.AsNoTracking().Where(p => ids.Contains(p.InstrumentId)).OrderBy(p => p.Date).ToListAsync(ct))
            .GroupBy(p => p.InstrumentId).ToDictionary(g => g.Key, g => g.ToList());
        var series = new Dictionary<Guid, PriceSeries>();
        foreach (var inst in c.Instruments.Values)
        {
            var trades = c.Transactions.Where(t => t.InstrumentId == inst.Id && t.Type is "buy" or "sell")
                .Where(t => t.InstrumentId == inst.Id)
                .Select(t => (t.Date, t.Price / SplitFactor(c.Splits[inst.Id], t.Date, c.Today)));
            series[inst.Id] = new PriceSeries(stored.GetValueOrDefault(inst.Id) ?? [], trades, inst);
        }

        PriceSeries? bench = null;
        var benchSymbol = NormalizeSymbol(portfolio.Benchmark);
        if (benchSymbol.Length > 0)
        {
            var b = await db.Instruments.AsNoTracking().FirstOrDefaultAsync(i => i.Symbol == benchSymbol, ct);
            if (b is not null)
            {
                var closes = await db.InstrumentPrices.AsNoTracking().Where(p => p.InstrumentId == b.Id).OrderBy(p => p.Date).ToListAsync(ct);
                if (closes.Count > 0) bench = new PriceSeries(closes, [], b);
            }
        }

        var first = c.Transactions[0].Date;
        var points = new List<SeriesPoint>();
        var holdings = new Dictionary<Guid, decimal>();   // today's shares held
        decimal cash = 0, invested = 0, twr = 1m, prevValue = 0;
        var cashBook = portfolio.TracksCash;
        var ti = 0;
        DateOnly? pricedFrom = null;

        for (var day = first; day <= c.Today; day = day.AddDays(1))
        {
            decimal flow = 0;
            var traded = false;
            while (ti < c.Transactions.Count && c.Transactions[ti].Date <= day)
            {
                var t = c.Transactions[ti++];
                traded = true;
                var inst = t.InstrumentId is Guid id ? c.Instruments.GetValueOrDefault(id) : null;
                var fx = inst is null ? 1m : c.Fx.Rate(inst.Currency, baseCur, t.Date);
                switch (t.Type)
                {
                    case "buy" when inst is not null:
                    {
                        var f = SplitFactor(c.Splits[inst.Id], t.Date, c.Today);
                        holdings[inst.Id] = holdings.GetValueOrDefault(inst.Id) + t.Quantity * f;
                        var cost = (t.Quantity * t.Price + t.Fees) * fx;
                        cash -= cost; if (!cashBook) flow += cost;
                        break;
                    }
                    case "sell" when inst is not null:
                    {
                        var f = SplitFactor(c.Splits[inst.Id], t.Date, c.Today);
                        holdings[inst.Id] = Math.Max(0, holdings.GetValueOrDefault(inst.Id) - t.Quantity * f);
                        var proceeds = (t.Quantity * t.Price - t.Fees) * fx;
                        cash += proceeds; if (!cashBook) flow -= proceeds;
                        break;
                    }
                    case "dividend": cash += t.Amount * fx; if (!cashBook) flow -= t.Amount * fx; break;
                    case "fee": cash -= t.Amount; if (!cashBook) flow += t.Amount; break;
                    case "deposit": cash += t.Amount; if (cashBook) flow += t.Amount; break;
                    case "withdrawal": cash -= t.Amount; if (cashBook) flow -= t.Amount; break;
                }
            }
            // One point per weekday, plus any weekend day something was booked on.
            if (UsMarketClock.IsWeekend(day) && !traded && day != c.Today) continue;

            decimal value = cashBook ? cash : 0;
            decimal guessed = 0;
            foreach (var (id, qty) in holdings)
            {
                if (qty <= 0.0000001m) continue;
                var inst = c.Instruments[id];
                var (price, est) = series[id].At(day);
                if (price is null) continue;
                var worth = qty * price.Value * c.Fx.Rate(inst.Currency, baseCur, day);
                value += worth;
                if (est) guessed += worth;
            }
            // A day is "estimated" when a real share of it is: one small holding priced by hand
            // should not put the whole chart in doubt.
            var estimated = value > 0 && guessed / value > 0.05m;
            invested += flow;

            // Time-weighted: the day's return on what was there at the start of it, with the day's
            // money in or out taken off the end. A day that starts from nothing is measured on the money put in.
            if (prevValue > 0.005m) twr *= (value - flow) / prevValue;
            else if (flow > 0.005m) twr *= value / flow;
            prevValue = value;

            if (!estimated && pricedFrom is null && holdings.Values.Any(q => q > 0)) pricedFrom = day;
            if (estimated) pricedFrom = null;

            decimal? benchClose = bench is not null && bench.FirstStored is DateOnly bf && day >= bf ? bench.At(day).Price : null;
            points.Add(new SeriesPoint(D(day), R2(value), R2(invested), R2(value - invested), Math.Round(twr, 6), benchClose is decimal bc ? R4(bc) : null, estimated));
        }

        return new PerformanceDto(baseCur, bench is null ? null : benchSymbol, pricedFrom is DateOnly pf ? D(pf) : null, points, Stats(points, c.Today));
    }

    static List<RangeStat> Stats(List<SeriesPoint> points, DateOnly today)
    {
        var stats = new List<RangeStat>();
        if (points.Count < 2) return stats;
        var last = points[^1];
        (string Name, DateOnly From)[] ranges =
        [
            ("1W", today.AddDays(-7)), ("1M", today.AddMonths(-1)), ("3M", today.AddMonths(-3)), ("6M", today.AddMonths(-6)),
            ("YTD", new DateOnly(today.Year, 1, 1).AddDays(-1)), ("1Y", today.AddYears(-1)), ("ALL", DateOnly.MinValue),
        ];
        foreach (var (name, from) in ranges)
        {
            var fromText = from == DateOnly.MinValue ? points[0].Date : D(from);
            // The last point on or before the range's first day is what the range starts from.
            var start = points.LastOrDefault(p => string.CompareOrdinal(p.Date, fromText) <= 0) ?? points[0];
            if (name != "ALL" && ReferenceEquals(start, points[0]) && string.CompareOrdinal(points[0].Date, fromText) > 0) continue;
            var ret = start.Twr == 0 ? (decimal?)null : R2((last.Twr / start.Twr - 1) * 100m);
            if (name == "ALL") ret = R2((last.Twr - 1) * 100m);
            decimal? benchRet = start.Bench is decimal b0 && last.Bench is decimal b1 && b0 != 0 ? R2((b1 / b0 - 1) * 100m) : null;
            var estimated = points.Any(p => p.Estimated && string.CompareOrdinal(p.Date, start.Date) >= 0);
            stats.Add(new RangeStat(name, start.Date, ret, benchRet, R2(last.Gain - (name == "ALL" ? 0 : start.Gain)), estimated));
        }
        return stats;
    }

    // ─── Portfolios ───

    public static async Task<Portfolio?> FindPortfolioAsync(RoadmapDbContext db, string? idOrName, CancellationToken ct = default)
    {
        var all = await db.Portfolios.OrderBy(p => p.SortOrder).ThenBy(p => p.CreatedAt).ToListAsync(ct);
        if (string.IsNullOrWhiteSpace(idOrName)) return all.Count == 1 ? all[0] : all.FirstOrDefault();
        var key = idOrName.Trim();
        if (Guid.TryParse(key, out var id)) return all.FirstOrDefault(p => p.Id == id);
        return all.FirstOrDefault(p => p.Name.Equals(key, StringComparison.OrdinalIgnoreCase));
    }

    public static async Task<List<PortfolioListItemDto>> ListAsync(RoadmapDbContext db, CancellationToken ct = default)
    {
        var list = new List<PortfolioListItemDto>();
        foreach (var p in await db.Portfolios.AsNoTracking().OrderBy(p => p.SortOrder).ThenBy(p => p.CreatedAt).ToListAsync(ct))
        {
            var o = await OverviewAsync(db, p, ct);
            list.Add(new PortfolioListItemDto(p.Id, p.Name, p.BaseCurrency, p.TracksCash, p.Benchmark, p.Note, p.SortOrder, o.Summary));
        }
        return list;
    }

    /// <summary>Write a request onto a portfolio. Null keeps a field (so one method serves create, PUT and the MCP patch).</summary>
    public static async Task<string?> ApplyAsync(RoadmapDbContext db, Portfolio p, SavePortfolioRequest req, CancellationToken ct = default)
    {
        if (req.Name is not null)
        {
            var name = req.Name.Trim();
            if (name.Length is 0 or > 100) return "name is required (up to 100 characters).";
            if (await db.Portfolios.AnyAsync(x => x.Id != p.Id && x.Name.ToLower() == name.ToLower(), ct)) return $"a portfolio named '{name}' already exists.";
            p.Name = name;
        }
        if (req.BaseCurrency is not null)
        {
            var cur = req.BaseCurrency.Trim().ToUpperInvariant();
            if (cur.Length != 3 || !cur.All(char.IsAsciiLetter)) return "baseCurrency must be a three-letter code, e.g. USD.";
            p.BaseCurrency = cur;
        }
        if (req.TracksCash is bool tracks) p.TracksCash = tracks;
        if (req.Benchmark is not null) p.Benchmark = NormalizeSymbol(req.Benchmark) is { Length: > 0 } b ? b : null;
        if (req.Note is not null) p.Note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim();
        if (req.SortOrder is int order) p.SortOrder = order;
        if (p.Name.Length == 0) return "name is required.";
        p.UpdatedAt = DateTime.UtcNow;
        return null;
    }

    // ─── Instruments ───

    /// <summary>
    /// The instrument for a symbol, created on first use. A US symbol is looked up in the provider's
    /// directory (name, stock or ETF, exchange) and queued for history; anything it does not list
    /// has to be created by hand first, with a currency and a price source of "manual".
    /// </summary>
    public static async Task<(Instrument? Instrument, string? Error)> ResolveInstrumentAsync(RoadmapDbContext db, MarketData market, string? symbol, CancellationToken ct = default)
    {
        var s = NormalizeSymbol(symbol);
        if (s.Length is 0 or > 20) return (null, "symbol is required, e.g. AAPL.");
        var existing = await db.Instruments.FirstOrDefaultAsync(i => i.Symbol == s, ct);
        if (existing is not null) return (existing, null);

        TickerInfo? info = null;
        if (market.Settings.HasPolygon)
        {
            try { info = await market.LookupAsync(s, ct); }
            catch (MarketDataException e) { return (null, $"could not look {s} up: {e.Message}"); }
            if (info is null)
                return (null, $"'{s}' is not a US-listed stock or ETF the price provider knows. For anything else, create the instrument first with a name, a currency and price source 'manual'.");
        }
        else if (market.Settings.HasSheet)
        {
            // The price sheet has no directory to check a ticker against, and the server cannot add
            // a row to it: the ticker is taken as given and reported as missing until someone does.
        }
        else if (market.Settings.HasFinnhub)
        {
            // No directory on this source: the name stays the ticker until it is edited.
            bool known;
            try { known = await market.HasLiveQuoteAsync(s, ct); }
            catch (MarketDataException e) { return (null, $"could not look {s} up: {e.Message}"); }
            if (!known)
                return (null, $"the price source has no quote for '{s}'. For anything it does not cover, create the instrument first with a name, a currency and price source 'manual'.");
        }
        var inst = new Instrument
        {
            Id = Guid.NewGuid(), Symbol = s, Name = info?.Name is { Length: > 0 } n ? n : s, Type = info?.Type ?? "stock",
            Exchange = info?.Exchange, Currency = info?.Currency ?? "USD", Sector = info?.Sector,
            // "polygon" in this column means "priced by whichever provider is configured"; it predates the second one.
            PriceSource = market.Settings.HasAny ? "polygon" : "manual",
            ListedOn = info?.ListedOn,
            DetailsSyncedAt = info is null ? null : DateTime.UtcNow,
        };
        db.Instruments.Add(inst);
        // Splits now rather than when the worker gets to it: a trade dated before one would
        // otherwise sit in the ledger at the wrong share count until then.
        await market.FetchSplitsNowAsync(db, inst, ct);
        market.Kick();
        return (inst, null);
    }

    /// <summary>Create or edit an instrument by hand — the way in for anything the provider does not cover. Null keeps a field.</summary>
    public static async Task<(Instrument? Instrument, string? Error)> SaveInstrumentAsync(RoadmapDbContext db, MarketData market, string symbol, SaveInstrumentRequest req, CancellationToken ct = default)
    {
        var s = NormalizeSymbol(symbol);
        if (s.Length is 0 or > 20) return (null, "symbol is required.");
        var inst = await db.Instruments.FirstOrDefaultAsync(i => i.Symbol == s, ct);
        var created = inst is null;
        if (inst is null)
        {
            inst = new Instrument { Id = Guid.NewGuid(), Symbol = s, Name = s, PriceSource = req.PriceSource is null && market.Settings.HasAny ? "polygon" : "manual" };
            db.Instruments.Add(inst);
        }
        if (req.Name is not null) { if (req.Name.Trim().Length == 0) return (null, "name cannot be empty."); inst.Name = req.Name.Trim(); }
        if (req.Type is not null)
        {
            var type = req.Type.Trim().ToLowerInvariant();
            if (type is not ("stock" or "etf")) return (null, "type must be stock or etf.");
            inst.Type = type;
        }
        if (req.Exchange is not null) inst.Exchange = string.IsNullOrWhiteSpace(req.Exchange) ? null : req.Exchange.Trim();
        if (req.ListedOn is not null)
        {
            if (req.ListedOn.Trim().Length == 0) inst.ListedOn = null;
            else if (TryParseDate(req.ListedOn, out var listed)) inst.ListedOn = listed;
            else return (null, "listedOn must be yyyy-MM-dd.");
        }
        if (req.Sector is not null) inst.Sector = string.IsNullOrWhiteSpace(req.Sector) ? null : req.Sector.Trim();
        if (req.Currency is not null)
        {
            var cur = req.Currency.Trim().ToUpperInvariant();
            if (cur.Length != 3 || !cur.All(char.IsAsciiLetter)) return (null, "currency must be a three-letter code.");
            inst.Currency = cur;
        }
        if (req.PriceSource is not null)
        {
            var source = req.PriceSource.Trim().ToLowerInvariant();
            if (source is not ("polygon" or "manual")) return (null, "priceSource must be polygon or manual.");
            if (source == "polygon" && inst.PriceSource != "polygon") { inst.HistorySyncedAt = null; inst.SplitsSyncedAt = null; inst.SyncError = null; }
            inst.PriceSource = source;
        }
        if (req.Price is decimal price)
        {
            var error = await SetPriceAsync(db, inst, price, req.PriceDate, ct);
            if (error is not null) return (null, error);
        }
        if (created || req.PriceSource is not null) market.Kick();
        return (inst, null);
    }

    /// <summary>A price entered by hand: becomes the quote when it is the newest day, and a stored close either way.</summary>
    public static async Task<string?> SetPriceAsync(RoadmapDbContext db, Instrument inst, decimal price, string? date, CancellationToken ct = default)
    {
        if (price <= 0) return "price must be above zero.";
        var day = AppClock.Today();
        if (!string.IsNullOrWhiteSpace(date) && !TryParseDate(date, out day)) return "date must be yyyy-MM-dd.";
        if (day > AppClock.Today().AddDays(1)) return "date cannot be in the future.";
        // The instrument has to be a row before a close can point at it.
        await db.SaveChangesAsync(ct);
        await MarketData.UpsertClosesAsync(db, [(inst.Id, day, price)], ct);
        if (inst.LastPriceDate is null || day >= inst.LastPriceDate)
        {
            var previous = await db.InstrumentPrices.AsNoTracking().Where(p => p.InstrumentId == inst.Id && p.Date < day)
                .OrderByDescending(p => p.Date).Select(p => (decimal?)p.Close).FirstOrDefaultAsync(ct);
            inst.LastPrice = price; inst.LastPriceDate = day; inst.PrevClose = previous;
            inst.LastPriceAt = DateTime.UtcNow; inst.LastPriceSource = "manual";
        }
        return null;
    }

    public static async Task<InstrumentDetailDto> InstrumentDetailAsync(RoadmapDbContext db, Instrument inst, int days = 0, CancellationToken ct = default)
    {
        var query = db.InstrumentPrices.AsNoTracking().Where(p => p.InstrumentId == inst.Id);
        if (days > 0) { var from = AppClock.Today().AddDays(-days); query = query.Where(p => p.Date >= from); }
        var closes = await query.OrderBy(p => p.Date).ToListAsync(ct);
        var splits = await db.InstrumentSplits.AsNoTracking().Where(s => s.InstrumentId == inst.Id).OrderByDescending(s => s.ExDate).ToListAsync(ct);
        var today = AppClock.Today();
        var txs = await db.PortfolioTransactions.AsNoTracking().Where(t => t.InstrumentId == inst.Id && (t.Type == "buy" || t.Type == "sell")).OrderBy(t => t.Date).ToListAsync(ct);
        var names = await db.Portfolios.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Name, ct);
        var marks = txs.Select(t =>
        {
            var f = SplitFactor(splits, t.Date, today);
            return new TradeMark(names.GetValueOrDefault(t.PortfolioId, ""), t.Type, D(t.Date), R6(t.Quantity * f), R4(t.Price / f));
        }).ToList();
        var yearAgo = today.AddYears(-1);
        var year = (await db.InstrumentPrices.AsNoTracking().Where(p => p.InstrumentId == inst.Id && p.Date >= yearAgo).Select(p => p.Close).ToListAsync(ct));
        return new InstrumentDetailDto(ToDto(inst), closes.Select(p => new SeriesClose(D(p.Date), R4(p.Close))).ToList(),
            splits.Select(s => new SplitDto(D(s.ExDate), s.From, s.To, s.Source)).ToList(), marks,
            year.Count > 0 ? R4(year.Max()) : null, year.Count > 0 ? R4(year.Min()) : null);
    }

    // ─── Transactions ───

    public static async Task<List<TransactionDto>> TransactionsAsync(RoadmapDbContext db, Portfolio portfolio, CancellationToken ct = default)
    {
        var c = await LoadAsync(db, portfolio, ct);
        return c.Transactions.AsEnumerable().Reverse().Select(t => ToDto(c, t)).ToList();
    }

    public static TransactionDto ToDto(Context c, PortfolioTransaction t)
    {
        var inst = t.InstrumentId is Guid id ? c.Instruments.GetValueOrDefault(id) : null;
        var fx = inst is null ? 1m : c.Fx.Rate(inst.Currency, c.Portfolio.BaseCurrency, t.Date);
        var effect = t.Type switch
        {
            "buy" => -(t.Quantity * t.Price + t.Fees) * fx,
            "sell" => (t.Quantity * t.Price - t.Fees) * fx,
            "dividend" => t.Amount * fx,
            "deposit" => t.Amount,
            _ => -t.Amount,
        };
        var factor = inst is not null && (t.Type == "buy" || t.Type == "sell") ? SplitFactor(c.Splits[inst.Id], t.Date, c.Today) : 1m;
        return new TransactionDto(t.Id, t.Type, D(t.Date), inst?.Symbol, inst?.Name, R6(t.Quantity), R4(t.Price), R2(t.Fees), R2(t.Amount),
            inst?.Currency ?? c.Portfolio.BaseCurrency, t.LotId, t.Note, R2(effect), R6(factor));
    }

    /// <summary>
    /// Write a request onto a transaction. With <paramref name="patch"/> a null keeps the stored
    /// value (MCP); without it the request is the whole transaction (the tab's form, PUT).
    /// The instrument is resolved — and created on first use — here.
    /// </summary>
    public static async Task<string?> ApplyAsync(RoadmapDbContext db, MarketData market, PortfolioTransaction t, SaveTransactionRequest req, bool patch, CancellationToken ct = default)
    {
        if (!patch || req.Type is not null)
        {
            var type = (req.Type ?? "").Trim().ToLowerInvariant();
            if (!Types.Contains(type)) return $"type must be one of: {string.Join(", ", Types)}.";
            t.Type = type;
        }
        if (!patch || req.Date is not null)
        {
            if (!TryParseDate(req.Date, out var date)) return "date must be yyyy-MM-dd.";
            if (date > AppClock.Today().AddDays(1)) return "date cannot be in the future.";
            if (date.Year < 1990) return "date is too far back.";
            t.Date = date;
        }
        var trade = t.Type is "buy" or "sell";
        if (!patch || req.Symbol is not null)
        {
            if (trade || t.Type == "dividend" || !string.IsNullOrWhiteSpace(req.Symbol))
            {
                var (inst, error) = await ResolveInstrumentAsync(db, market, req.Symbol, ct);
                if (inst is null) return error;
                t.InstrumentId = inst.Id;
            }
            else t.InstrumentId = null;
        }
        if (!trade && t.Type != "dividend") t.InstrumentId = null;
        if ((trade || t.Type == "dividend") && t.InstrumentId is null) return "symbol is required.";

        if (!patch || req.Quantity is not null) t.Quantity = req.Quantity ?? 0;
        if (!patch || req.Price is not null) t.Price = req.Price ?? 0;
        if (!patch || req.Fees is not null) t.Fees = req.Fees ?? 0;
        if (!patch || req.Amount is not null) t.Amount = req.Amount ?? 0;
        if (!patch || req.LotId is not null) t.LotId = req.LotId == Guid.Empty ? null : req.LotId;
        if (!patch || req.Note is not null) t.Note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim();

        if (trade)
        {
            if (t.Quantity <= 0) return "quantity must be above zero.";
            if (t.Price < 0) return "price cannot be negative.";
            if (t.Fees < 0) return "fees cannot be negative.";
            t.Amount = 0;
            if (t.Type != "sell") t.LotId = null;
        }
        else
        {
            if (t.Amount <= 0) return "amount must be above zero.";
            t.Quantity = 0; t.Price = 0; t.Fees = 0; t.LotId = null;
        }
        if (t.Note is { Length: > 1000 }) return "note is too long (1000 characters).";
        t.UpdatedAt = DateTime.UtcNow;
        return null;
    }

    /// <summary>
    /// The ledger as it would stand with <paramref name="changed"/> in place of what is stored
    /// (and without <paramref name="removed"/>): the first reason it would not add up, or null.
    /// </summary>
    public static async Task<string?> ValidateAsync(RoadmapDbContext db, Portfolio portfolio, IEnumerable<PortfolioTransaction> changed, IEnumerable<Guid>? removed = null, CancellationToken ct = default)
    {
        var replace = changed.ToDictionary(t => t.Id);
        var gone = removed?.ToHashSet() ?? [];
        var txs = await db.PortfolioTransactions.AsNoTracking().Where(t => t.PortfolioId == portfolio.Id).ToListAsync(ct);
        txs = txs.Where(t => !gone.Contains(t.Id) && !replace.ContainsKey(t.Id)).Concat(replace.Values).ToList();
        var byId = txs.ToDictionary(t => t.Id);
        foreach (var t in txs.Where(t => t.Type == "sell" && t.LotId is not null))
        {
            if (!byId.TryGetValue(t.LotId!.Value, out var buy) || buy.Type != "buy") return "the lot a sale names must be a buy in the same portfolio.";
            if (buy.InstrumentId != t.InstrumentId) return "the lot a sale names is a different instrument.";
            if (buy.Date > t.Date) return $"a sale on {D(t.Date)} cannot close a lot bought on {D(buy.Date)}.";
        }
        // Instruments created in this unit of work are not in the database yet; read them from the context.
        var c = await ContextForAsync(db, portfolio, txs, ct);
        foreach (var local in db.Instruments.Local) c.Instruments.TryAdd(local.Id, local);
        return Build(c).Errors.FirstOrDefault();
    }

    // ─── Watchlist ───

    public static async Task<List<WatchlistItemDto>> WatchlistAsync(RoadmapDbContext db, CancellationToken ct = default)
    {
        var items = await db.Watchlist.AsNoTracking().ToListAsync(ct);
        var ids = items.Where(w => w.InstrumentId is not null).Select(w => w.InstrumentId!.Value).Distinct().ToList();
        var instruments = await db.Instruments.AsNoTracking().Where(i => ids.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
        // What is already held, across every portfolio, in today's share count.
        var splits = (await db.InstrumentSplits.AsNoTracking().Where(s => ids.Contains(s.InstrumentId)).ToListAsync(ct)).ToLookup(s => s.InstrumentId);
        var today = AppClock.Today();
        var held = (await db.PortfolioTransactions.AsNoTracking()
                .Where(t => t.InstrumentId != null && ids.Contains(t.InstrumentId!.Value) && (t.Type == "buy" || t.Type == "sell"))
                .Select(t => new { t.InstrumentId, t.Type, t.Quantity, t.Date }).ToListAsync(ct))
            .GroupBy(t => t.InstrumentId!.Value)
            .ToDictionary(g => g.Key, g => g.Sum(t => (t.Type == "buy" ? t.Quantity : -t.Quantity) * SplitFactor(splits[g.Key], t.Date, today)));
        return items.OrderBy(w => w.Priority ?? int.MaxValue).ThenBy(w => w.CreatedAt).Select(w =>
        {
            var inst = w.InstrumentId is Guid id ? instruments.GetValueOrDefault(id) : null;
            decimal? toTarget = inst?.LastPrice is decimal p && w.TargetPrice is decimal target && p != 0 ? Pct(target - p, p) : null;
            return new WatchlistItemDto(w.Id, w.Title, inst is null ? null : ToDto(inst), w.Reason, w.Priority, w.TargetPrice, toTarget,
                inst is null ? 0 : Math.Max(0, R6(held.GetValueOrDefault(inst.Id))), w.CreatedAt);
        }).ToList();
    }

    /// <summary>Write a request onto a watchlist item; null keeps a field, an empty string clears it. A symbol that is not a known ticker stays an idea in words.</summary>
    public static async Task<string?> ApplyAsync(RoadmapDbContext db, MarketData market, WatchlistItem w, SaveWatchlistRequest req, CancellationToken ct = default)
    {
        if (req.Symbol is not null)
        {
            if (string.IsNullOrWhiteSpace(req.Symbol)) w.InstrumentId = null;
            else
            {
                var (inst, error) = await ResolveInstrumentAsync(db, market, req.Symbol, ct);
                if (inst is null) return error;
                if (await db.Watchlist.AnyAsync(x => x.Id != w.Id && x.InstrumentId == inst.Id, ct)) return $"{inst.Symbol} is already on the watchlist.";
                w.InstrumentId = inst.Id;
                if (string.IsNullOrWhiteSpace(req.Title) && w.Title.Length == 0) w.Title = inst.Symbol;
            }
        }
        if (req.Title is not null && req.Title.Trim().Length > 0) w.Title = req.Title.Trim();
        if (w.Title.Length is 0 or > 200) return "a watchlist item needs a symbol or a title (up to 200 characters).";
        if (req.Reason is not null) w.Reason = string.IsNullOrWhiteSpace(req.Reason) ? null : req.Reason.Trim();
        if (req.Priority is int priority) w.Priority = priority <= 0 ? null : priority;
        if (req.TargetPrice is decimal target) w.TargetPrice = target <= 0 ? null : target;
        w.UpdatedAt = DateTime.UtcNow;
        return null;
    }
}
