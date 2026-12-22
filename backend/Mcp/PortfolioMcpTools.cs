using System.ComponentModel;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Server;
using Roadmap.Api.Data;
using Roadmap.Api.Entities;
using Roadmap.Api.Investing;

namespace Roadmap.Api.Mcp;

/// <summary>
/// The Portfolio tab over MCP: the same ledger, positions and prices the tab shows, through the
/// same <see cref="PortfolioLogic"/> and <see cref="PortfolioWrites"/>.
///
/// Differences from REST, the same as elsewhere in this app: a portfolio is named by its name as
/// readily as by its id (an assistant says "the family portfolio"), and updates patch — a null
/// argument keeps the stored value.
/// </summary>
[McpServerToolType]
public sealed class PortfolioMcpTools(RoadmapDbContext db, MarketData market)
{
    static readonly JsonSerializerOptions Out = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    static readonly JsonSerializerOptions In = new() { PropertyNameCaseInsensitive = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString };
    static string J(object? v) => JsonSerializer.Serialize(v, Out);
    static string Err(string message) => J(new { error = message });

    const string PortfolioHelp = "Portfolio name or id (see list_portfolios). May be omitted when there is only one; otherwise the first is used.";

    async Task<Portfolio?> Find(string? portfolio) => await PortfolioLogic.FindPortfolioAsync(db, portfolio);

    async Task<Instrument?> FindInstrument(string symbol)
    {
        var s = PortfolioLogic.NormalizeSymbol(symbol);
        return await db.Instruments.FirstOrDefaultAsync(i => i.Symbol == s);
    }

    // ─── Reading ───

    [McpServerTool(Name = "list_portfolios"), Description(
        "The portfolios in the Portfolio tab (stocks and ETFs), each with its summary: market value, cash (when it " +
        "tracks deposits), cost basis, unrealised and realised gain, today's change, money-weighted annual return " +
        "(xirr) and the trading day the prices are from. Amounts are in each portfolio's base currency.")]
    public async Task<string> ListPortfolios() => J(new { portfolios = await PortfolioLogic.ListAsync(db) });

    [McpServerTool(Name = "get_portfolio"), Description(
        "One portfolio in full: summary, every open position (quantity, average cost, price, market value, weight, " +
        "today's change, unrealised gain, realised gain so far), allocation by holding / stock-vs-ETF / sector / " +
        "currency, and realised gain by year. include_lots adds each position's open buys; include_closed adds every " +
        "sale matched to the buy it closed, with since_sold = what those shares would have gained (+) or lost (−) had " +
        "they been kept until now. Quantities and prices are in today's share count (splits applied). Prices are the " +
        "last close unless summary.live is true; summary.pricesAsOf says which day.")]
    public async Task<string> GetPortfolio(
        [Description(PortfolioHelp)] string? portfolio = null,
        [Description("Include each position's open lots")] bool include_lots = false,
        [Description("Include closed lots (sales)")] bool include_closed = false)
    {
        var p = await Find(portfolio);
        if (p is null) return Err("portfolio not found. Use list_portfolios.");
        var o = await PortfolioLogic.OverviewAsync(db, p);
        return J(new
        {
            o.Id, o.Name, o.BaseCurrency, o.TracksCash, o.Benchmark, o.Note, o.Summary,
            positions = include_lots ? o.Positions : o.Positions.Select(x => x with { Lots = [] }).ToList(),
            closed = include_closed ? o.Closed : null,
            closedCount = o.Closed.Count,
            o.Allocation, o.ByYear,
        });
    }

    [McpServerTool(Name = "get_portfolio_performance"), Description(
        "How a portfolio has done over time. stats gives, per range (1W, 1M, 3M, 6M, YTD, 1Y, ALL), the " +
        "time-weighted return in percent (money moving in or out does not move it), the benchmark's price return " +
        "over the same days, and the gain in money. series is the value over time, thinned to at most `points` " +
        "rows: value, invested (net money put in), gain (value − invested = realised + unrealised), returnPct since " +
        "the range began and the benchmark's. estimated=true marks days before stored prices begin (pricedFrom), " +
        "where the value is drawn between the user's own trade prices — treat those returns as rough.")]
    public async Task<string> GetPerformance(
        [Description(PortfolioHelp)] string? portfolio = null,
        [Description("1W | 1M | 3M | 6M | YTD | 1Y | ALL; default 1Y")] string range = "1Y",
        [Description("Rows in the series, 2–400; default 60")] int points = 60)
    {
        var p = await Find(portfolio);
        if (p is null) return Err("portfolio not found. Use list_portfolios.");
        var perf = await PortfolioLogic.PerformanceAsync(db, p);
        var stat = perf.Stats.FirstOrDefault(s => s.Range.Equals(range, StringComparison.OrdinalIgnoreCase)) ?? perf.Stats.LastOrDefault();
        if (stat is null) return J(new { portfolio = p.Name, perf.BaseCurrency, stats = perf.Stats, series = Array.Empty<object>() });
        var slice = perf.Points.Where(x => string.CompareOrdinal(x.Date, stat.From) >= 0).ToList();
        var start = slice[0];
        var step = Math.Max(1, (int)Math.Ceiling(slice.Count / (double)Math.Clamp(points, 2, 400)));
        var benchStart = slice.FirstOrDefault(x => x.Bench is not null);
        var series = slice.Where((_, i) => i % step == 0 || i == slice.Count - 1).Select(x => new
        {
            x.Date, x.Value, x.Invested, x.Gain,
            returnPct = start.Twr == 0 ? (decimal?)null : Math.Round((x.Twr / start.Twr - 1) * 100m, 2),
            benchmarkPct = benchStart?.Bench is decimal b0 && x.Bench is decimal b1 && b0 != 0 ? Math.Round((b1 / b0 - 1) * 100m, 2) : (decimal?)null,
            estimated = x.Estimated ? true : (bool?)null,
        });
        return J(new { portfolio = p.Name, perf.BaseCurrency, perf.Benchmark, perf.PricedFrom, range = stat.Range, from = stat.From, stats = perf.Stats, series });
    }

    [McpServerTool(Name = "list_portfolio_transactions"), Description(
        "A portfolio's ledger, newest first: buys, sells, dividends, deposits, withdrawals and fees exactly as " +
        "recorded (quantity and price in the share count of the trade's own day; splitFactor says what one of those " +
        "shares is today). cashEffect is the signed amount in the portfolio's currency. Filter by symbol, type or dates.")]
    public async Task<string> ListTransactions(
        [Description(PortfolioHelp)] string? portfolio = null,
        [Description("Only this ticker")] string? symbol = null,
        [Description("buy | sell | dividend | deposit | withdrawal | fee")] string? type = null,
        [Description("yyyy-MM-dd, first day")] string? from = null,
        [Description("yyyy-MM-dd, last day")] string? to = null,
        [Description("How many at most; default 100")] int limit = 100)
    {
        var p = await Find(portfolio);
        if (p is null) return Err("portfolio not found. Use list_portfolios.");
        var all = await PortfolioLogic.TransactionsAsync(db, p);
        var s = PortfolioLogic.NormalizeSymbol(symbol);
        var filtered = all.Where(t => (s.Length == 0 || t.Symbol == s)
            && (string.IsNullOrWhiteSpace(type) || t.Type.Equals(type.Trim(), StringComparison.OrdinalIgnoreCase))
            && (string.IsNullOrWhiteSpace(from) || string.CompareOrdinal(t.Date, from) >= 0)
            && (string.IsNullOrWhiteSpace(to) || string.CompareOrdinal(t.Date, to) <= 0)).ToList();
        return J(new { portfolio = p.Name, total = filtered.Count, transactions = filtered.Take(Math.Clamp(limit, 1, 2000)) });
    }

    // ─── Ledger writes ───

    [McpServerTool(Name = "add_portfolio_transaction"), Description(
        "Record a transaction in a portfolio. buy / sell take symbol, quantity and price (per share, in the " +
        "instrument's currency, as on the broker's confirmation — not adjusted for later splits) and optional fees. " +
        "When the result carries priceSheet, the ticker has no row in the user's price sheet yet: add one there " +
        "(or tell the user to) or it stays unpriced. " +
        "A sell closes the oldest open shares first (FIFO) unless lot_id names the buy it closes (see get_portfolio " +
        "with include_lots). dividend takes symbol and amount; deposit, withdrawal and fee take amount. A US ticker " +
        "new to the app is looked up and added automatically (history follows in the background); anything else " +
        "must be created first with save_instrument. A sale of more than is held is refused. Date defaults to today.")]
    public async Task<string> AddTransaction(
        [Description("buy | sell | dividend | deposit | withdrawal | fee")] string type,
        [Description(PortfolioHelp)] string? portfolio = null,
        [Description("Ticker, e.g. AAPL or BRK.B (buy, sell, dividend)")] string? symbol = null,
        [Description("yyyy-MM-dd; default today")] string? date = null,
        [Description("Shares (buy, sell). Fractions are fine.")] decimal? quantity = null,
        [Description("Price per share (buy, sell)")] decimal? price = null,
        [Description("Commission on the trade, if any")] decimal? fees = null,
        [Description("Cash amount (dividend, deposit, withdrawal, fee)")] decimal? amount = null,
        [Description("On a sell: id of the buy to close instead of FIFO")] Guid? lot_id = null,
        [Description("Optional note")] string? note = null)
    {
        var p = await Find(portfolio);
        if (p is null) return Err("portfolio not found. Use list_portfolios or create_portfolio.");
        var req = new SaveTransactionRequest(type, date ?? PortfolioLogic.D(AppClock.Today()), symbol, quantity, price, fees, amount, lot_id, note);
        var (dto, error) = await PortfolioWrites.AddTransactionAsync(db, market, p, req);
        if (error is not null) return Err(error);
        var o = await PortfolioLogic.OverviewAsync(db, p);
        var position = dto!.Symbol is null ? null : o.Positions.FirstOrDefault(x => x.Instrument.Symbol == dto.Symbol);
        return J(new
        {
            status = "recorded", portfolio = p.Name, transaction = dto, position = position is null ? null : position with { Lots = [] }, cash = o.Summary.Cash,
            // Only someone with access to the sheet can add the row — an assistant with a Google Sheets connector included.
            priceSheet = market.SheetNoteFor(dto.Symbol),
        });
    }

    [McpServerTool(Name = "update_portfolio_transaction"), Description(
        "Change a recorded transaction. Patch semantics: only the arguments given change; an empty note clears it, " +
        "and lot_id 00000000-0000-0000-0000-000000000000 puts a sell back on FIFO. Refused if the ledger would no " +
        "longer add up (a sale left with nothing to close).")]
    public async Task<string> UpdateTransaction(
        [Description("Transaction id (see list_portfolio_transactions)")] Guid id,
        string? type = null, string? symbol = null,
        [Description("yyyy-MM-dd")] string? date = null,
        decimal? quantity = null, decimal? price = null, decimal? fees = null, decimal? amount = null,
        Guid? lot_id = null, string? note = null)
    {
        var req = new SaveTransactionRequest(type, date, symbol, quantity, price, fees, amount, lot_id, note);
        var (dto, error, notFound) = await PortfolioWrites.UpdateTransactionAsync(db, market, id, req, patch: true);
        if (notFound) return Err("transaction not found.");
        return error is not null ? Err(error) : J(new { status = "updated", transaction = dto });
    }

    [McpServerTool(Name = "delete_portfolio_transaction"), Description(
        "Delete a transaction from a portfolio's ledger. A buy that a sale depends on is refused — delete the sale first.")]
    public async Task<string> DeleteTransaction([Description("Transaction id")] Guid id)
    {
        var (_, error, notFound) = await PortfolioWrites.DeleteTransactionAsync(db, id);
        if (notFound) return Err("transaction not found.");
        return error is not null ? Err(error) : J(new { status = "deleted", id });
    }

    [McpServerTool(Name = "import_portfolio_transactions"), Description(
        "Load many transactions into a portfolio at once, all or nothing — for moving a spreadsheet or a broker " +
        "export in. transactions_json is a JSON array of {type, date (yyyy-MM-dd), symbol, quantity, price, fees, " +
        "amount, note, ref, lotRef}: give a buy a `ref` and a sell the same value as `lotRef` to close that exact lot; " +
        "a sell without lotRef is FIFO. replace=true makes the array the portfolio's whole ledger (what was there is " +
        "deleted). Every symbol must already be an instrument or a US ticker the price provider knows; each unknown " +
        "one costs a rate-limited lookup, so create instruments with save_instrument first when there are many.")]
    public async Task<string> ImportTransactions(
        [Description("JSON array of transactions")] string transactions_json,
        [Description(PortfolioHelp)] string? portfolio = null,
        [Description("Replace the portfolio's whole ledger; default false (append)")] bool replace = false)
    {
        var p = await Find(portfolio);
        if (p is null) return Err("portfolio not found. Use list_portfolios or create_portfolio.");
        List<ImportTransaction>? rows;
        try { rows = JsonSerializer.Deserialize<List<ImportTransaction>>(transactions_json, In); }
        catch (JsonException e) { return Err("transactions_json is not valid JSON: " + e.Message); }
        var (result, error) = await PortfolioWrites.ImportAsync(db, market, p, rows ?? [], replace);
        if (error is not null) return Err(error);
        return J(new { status = "imported", result, summary = (await PortfolioLogic.OverviewAsync(db, p)).Summary });
    }

    // ─── Portfolios ───

    [McpServerTool(Name = "create_portfolio"), Description(
        "Create a portfolio. tracks_cash=true when deposits and withdrawals will be recorded, so the ledger can " +
        "state a cash balance and returns are measured on the money deposited; false for a ledger of trades only " +
        "(each buy is money in, each sale money out). benchmark is the ticker returns are compared with (default VOO).")]
    public async Task<string> CreatePortfolio(
        string name,
        [Description("Three-letter currency totals are reported in; default USD")] string base_currency = "USD",
        bool tracks_cash = false,
        [Description("Benchmark ticker; default VOO. Empty for none.")] string benchmark = "VOO",
        string? note = null)
    {
        var p = new Portfolio { Id = Guid.NewGuid(), SortOrder = await db.Portfolios.CountAsync() };
        var error = await PortfolioLogic.ApplyAsync(db, p, new SavePortfolioRequest(name, base_currency, tracks_cash, benchmark, note, null));
        if (error is not null) return Err(error);
        if (p.Benchmark is not null)
        {
            // The benchmark needs stored prices, so it becomes an instrument like any other.
            var (_, benchError) = await PortfolioLogic.ResolveInstrumentAsync(db, market, p.Benchmark);
            if (benchError is not null) return Err("benchmark: " + benchError);
        }
        db.Portfolios.Add(p);
        await db.SaveChangesAsync();
        return J(new { status = "created", portfolio = new { p.Id, p.Name, p.BaseCurrency, p.TracksCash, p.Benchmark, p.Note } });
    }

    [McpServerTool(Name = "update_portfolio"), Description(
        "Rename a portfolio or change its base currency, cash tracking, benchmark or note. Only the arguments given change; an empty benchmark or note clears it.")]
    public async Task<string> UpdatePortfolio(
        [Description("Portfolio name or id")] string portfolio,
        string? name = null, string? base_currency = null, bool? tracks_cash = null, string? benchmark = null, string? note = null)
    {
        var p = await Find(portfolio);
        if (p is null) return Err("portfolio not found. Use list_portfolios.");
        var error = await PortfolioLogic.ApplyAsync(db, p, new SavePortfolioRequest(name, base_currency, tracks_cash, benchmark, note, null));
        if (error is not null) return Err(error);
        if (benchmark is not null && p.Benchmark is not null)
        {
            var (_, benchError) = await PortfolioLogic.ResolveInstrumentAsync(db, market, p.Benchmark);
            if (benchError is not null) return Err("benchmark: " + benchError);
        }
        await db.SaveChangesAsync();
        return J(new { status = "updated", portfolio = new { p.Id, p.Name, p.BaseCurrency, p.TracksCash, p.Benchmark, p.Note } });
    }

    // ─── Instruments and prices ───

    [McpServerTool(Name = "search_instruments"), Description(
        "Find a stock or ETF by ticker or company name: instruments already in the app first, then the price " +
        "provider's US directory. Use it to get the exact symbol before add_portfolio_transaction or add_to_watchlist.")]
    public async Task<string> SearchInstruments([Description("Ticker or part of a name, e.g. \"servicetitan\"")] string query)
    {
        var q = (query ?? "").Trim();
        if (q.Length == 0) return Err("query is required.");
        var upper = q.ToUpperInvariant();
        var lower = q.ToLowerInvariant();
        var known = await db.Instruments.AsNoTracking().Where(i => i.Symbol.StartsWith(upper) || i.Name.ToLower().Contains(lower)).OrderBy(i => i.Symbol).Take(8).ToListAsync();
        var results = known.Select(i => new { symbol = i.Symbol, name = i.Name, type = i.Type, exchange = i.Exchange, currency = i.Currency, inApp = true }).ToList();
        string? note = null;
        try
        {
            foreach (var t in await market.SearchAsync(q, default))
                if (results.All(r => r.symbol != t.Symbol))
                    results.Add(new { symbol = t.Symbol, name = t.Name, type = t.Type, exchange = t.Exchange, currency = t.Currency, inApp = false });
        }
        catch (MarketDataException e) { note = e.Message; }
        return J(new { results, note });
    }

    [McpServerTool(Name = "get_instrument"), Description(
        "One instrument: its quote (last price, the day it is from, change from the previous close, the source), " +
        "52-week high and low, splits, every buy and sell of it across the portfolios, and its stored daily closes " +
        "for the last `days` days (0 = none; closes are split-adjusted to today's share count).")]
    public async Task<string> GetInstrument(
        [Description("Ticker")] string symbol,
        [Description("How many days of daily closes to include; default 30, 0 for none")] int days = 30)
    {
        var inst = await FindInstrument(symbol);
        if (inst is null) return Err($"'{symbol}' is not in the app yet. Use search_instruments, or record a transaction or a watchlist item with it.");
        var d = await PortfolioLogic.InstrumentDetailAsync(db, inst, Math.Max(days, 1));
        return J(new { d.Instrument, d.High52, d.Low52, d.Splits, d.Trades, closes = days <= 0 ? null : d.Closes });
    }

    [McpServerTool(Name = "save_instrument"), Description(
        "Create or edit an instrument by hand. Needed for anything the price provider does not list — a stock on a " +
        "non-US exchange, for instance: give name, currency and price_source \"manual\", and a price. Also corrects " +
        "a name, type (stock | etf), exchange or sector. Only the arguments given change. An instrument priced by " +
        "hand keeps the last price it was given until set_instrument_price changes it.")]
    public async Task<string> SaveInstrument(
        [Description("Ticker, e.g. SAP")] string symbol,
        string? name = null,
        [Description("stock | etf")] string? type = null,
        [Description("Three-letter currency it trades in")] string? currency = null,
        string? exchange = null,
        [Description("polygon (US, priced automatically) | manual")] string? price_source = null,
        string? sector = null,
        [Description("Set the price at the same time")] decimal? price = null,
        [Description("yyyy-MM-dd the price is from; default today")] string? price_date = null,
        [Description("yyyy-MM-dd it began trading under this ticker; closes before it are not stored (tickers get reused). Empty clears.")] string? listed_on = null)
    {
        var (inst, error) = await PortfolioLogic.SaveInstrumentAsync(db, market, symbol, new SaveInstrumentRequest(symbol, name, type, exchange, currency, price_source, sector, price, price_date, listed_on));
        if (inst is null) return Err(error ?? "could not save the instrument.");
        await db.SaveChangesAsync();
        return J(new { status = "saved", instrument = PortfolioLogic.ToDto(inst) });
    }

    [McpServerTool(Name = "set_instrument_price"), Description(
        "Set an instrument's price by hand for a day (default today). It is stored as that day's close and, when it " +
        "is the newest day, becomes the quote. Meant for instruments with price_source manual; on a provider-priced " +
        "instrument the next end-of-day fetch for that day overwrites it.")]
    public async Task<string> SetPrice(
        [Description("Ticker")] string symbol,
        [Description("Price per share in the instrument's currency")] decimal price,
        [Description("yyyy-MM-dd; default today")] string? date = null)
    {
        var inst = await FindInstrument(symbol);
        if (inst is null) return Err($"'{symbol}' is not in the app. Create it with save_instrument.");
        var error = await PortfolioLogic.SetPriceAsync(db, inst, price, date);
        if (error is not null) return Err(error);
        await db.SaveChangesAsync();
        return J(new { status = "priced", instrument = PortfolioLogic.ToDto(inst) });
    }

    [McpServerTool(Name = "import_price_history"), Description(
        "Load daily closes for an instrument: prices_json is a JSON array of {date (yyyy-MM-dd), close}. For history " +
        "older than the provider's free plan reaches (two years), or for an instrument priced by hand. Closes must be " +
        "split-adjusted to today's share count. Existing days are overwritten.")]
    public async Task<string> ImportPriceHistory(
        [Description("Ticker")] string symbol,
        [Description("JSON array of {date, close}")] string prices_json)
    {
        var inst = await FindInstrument(symbol);
        if (inst is null) return Err($"'{symbol}' is not in the app. Create it with save_instrument.");
        List<ImportPrice>? prices;
        try { prices = JsonSerializer.Deserialize<List<ImportPrice>>(prices_json, In); }
        catch (JsonException e) { return Err("prices_json is not valid JSON: " + e.Message); }
        var (result, error) = await PortfolioWrites.ImportPricesAsync(db, inst, prices ?? []);
        return error is not null ? Err(error) : J(new { status = "imported", result });
    }

    [McpServerTool(Name = "add_instrument_split"), Description(
        "Record a share split by hand: `from` old shares became `to` new ones on `date` (from 1, to 10 for a " +
        "10-for-1). Splits of US tickers arrive from the price provider on their own; this is for an instrument " +
        "priced by hand, or one the provider missed. Trades before the date are scaled when read — the ledger is " +
        "not rewritten — and closes stored before it are brought onto the new share count.")]
    public async Task<string> AddSplit(
        [Description("Ticker")] string symbol,
        [Description("yyyy-MM-dd the split took effect")] string date,
        [Description("Old shares")] decimal from,
        [Description("New shares")] decimal to,
        [Description("True when the stored closes are already on the new share count (anything the provider returned after the split); default false = rescale the closes stored before the date")] bool prices_already_adjusted = false)
    {
        var inst = await FindInstrument(symbol);
        if (inst is null) return Err($"'{symbol}' is not in the app.");
        var (result, error) = await PortfolioWrites.AddSplitAsync(db, market, inst, new SaveSplitRequest(date, from, to, prices_already_adjusted));
        return error is not null ? Err(error) : J(new { status = "recorded", result });
    }

    [McpServerTool(Name = "refresh_portfolio_prices"), Description(
        "Bring quotes up to date now: the newest end-of-day close for every provider-priced instrument when one is " +
        "missing, and live quotes when a live source is configured. Cheap to call — a provider is asked only for " +
        "what is not stored. The notes say what the prices are (last close or live) and what could not be priced.")]
    public async Task<string> RefreshPrices()
    {
        try { return J(await market.RefreshQuotesAsync(db, interactive: true, default)); }
        catch (Exception e) when (e is MarketDataException or HttpRequestException or TaskCanceledException) { return Err(e.Message); }
    }

    [McpServerTool(Name = "get_market_data_status"), Description(
        "Where the Portfolio tab's prices stand: which providers are configured, the latest close expected and the " +
        "latest stored, instruments still waiting for history or splits, instruments priced by hand, and the last error. " +
        "With a price sheet configured (a Google Sheet of GOOGLEFINANCE formulas the server reads), priceSheetUrl is the " +
        "sheet and missingFromPriceSheet the tickers that need a row added to it.")]
    public async Task<string> MarketDataStatus() => J(await PortfolioWrites.StatusAsync(db, market));

    // ─── Watchlist ───

    [McpServerTool(Name = "list_watchlist"), Description(
        "The Portfolio tab's watchlist — things worth buying one day — by priority: each with its reason, its quote " +
        "(for items that are a ticker), the distance to its target price in percent, and how many shares are already held.")]
    public async Task<string> ListWatchlist() => J(new { watchlist = await PortfolioLogic.WatchlistAsync(db) });

    [McpServerTool(Name = "add_to_watchlist"), Description(
        "Add to the watchlist. With symbol it is a priced instrument (a US ticker new to the app is looked up and " +
        "added); with only title it is an idea in words (\"a small-cap value fund\"). reason is why it " +
        "is worth watching; priority 1 is first in line; target_price is a price worth acting at.")]
    public async Task<string> AddToWatchlist(
        [Description("Ticker; omit for an idea without one")] string? symbol = null,
        [Description("What to call it; defaults to the ticker")] string? title = null,
        string? reason = null,
        [Description("1 = first in line")] int? priority = null,
        decimal? target_price = null)
    {
        var w = new WatchlistItem { Id = Guid.NewGuid() };
        var error = await PortfolioLogic.ApplyAsync(db, market, w, new SaveWatchlistRequest(symbol, title, reason, priority, target_price));
        if (error is not null) return Err(error);
        db.Watchlist.Add(w);
        await db.SaveChangesAsync();
        return J(new { status = "added", item = (await PortfolioLogic.WatchlistAsync(db)).First(x => x.Id == w.Id) });
    }

    [McpServerTool(Name = "update_watchlist_item"), Description(
        "Change a watchlist item. Only the arguments given change; an empty reason clears it, priority 0 unranks it, target_price 0 removes the target.")]
    public async Task<string> UpdateWatchlistItem(
        [Description("Watchlist item id (see list_watchlist)")] Guid id,
        string? symbol = null, string? title = null, string? reason = null, int? priority = null, decimal? target_price = null)
    {
        var w = await db.Watchlist.FirstOrDefaultAsync(x => x.Id == id);
        if (w is null) return Err("watchlist item not found.");
        var error = await PortfolioLogic.ApplyAsync(db, market, w, new SaveWatchlistRequest(symbol, title, reason, priority, target_price));
        if (error is not null) return Err(error);
        await db.SaveChangesAsync();
        return J(new { status = "updated", item = (await PortfolioLogic.WatchlistAsync(db)).First(x => x.Id == w.Id) });
    }

    [McpServerTool(Name = "remove_from_watchlist"), Description("Take an item off the watchlist.")]
    public async Task<string> RemoveFromWatchlist([Description("Watchlist item id")] Guid id)
    {
        var w = await db.Watchlist.FirstOrDefaultAsync(x => x.Id == id);
        if (w is null) return Err("watchlist item not found.");
        db.Watchlist.Remove(w);
        await db.SaveChangesAsync();
        return J(new { status = "removed", id });
    }
}
