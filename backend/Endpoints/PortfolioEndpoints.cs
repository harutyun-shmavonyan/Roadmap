using Microsoft.EntityFrameworkCore;
using Roadmap.Api.Data;
using Roadmap.Api.Entities;
using Roadmap.Api.Investing;

namespace Roadmap.Api.Endpoints;

/// <summary>
/// The Portfolio tab's REST side: portfolios, their ledger, instruments and their prices, and the
/// watchlist. Every rule is in <see cref="PortfolioLogic"/> and <see cref="PortfolioWrites"/>,
/// which the MCP tools share. PUT replaces a transaction (the form sends every field).
/// </summary>
public static class PortfolioEndpoints
{
    public static void MapPortfolioEndpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/portfolio").WithTags("Portfolio").RequireAuthorization();

        // ─── Portfolios ───

        g.MapGet("/portfolios", async (RoadmapDbContext db) => Results.Ok(await PortfolioLogic.ListAsync(db)));

        g.MapPost("/portfolios", async (SavePortfolioRequest req, RoadmapDbContext db) =>
        {
            var p = new Portfolio { Id = Guid.NewGuid(), SortOrder = await db.Portfolios.CountAsync() };
            var error = await PortfolioLogic.ApplyAsync(db, p, req);
            if (error is not null) return Results.BadRequest(new { error });
            db.Portfolios.Add(p);
            await db.SaveChangesAsync();
            return Results.Ok(await PortfolioLogic.OverviewAsync(db, p));
        });

        g.MapGet("/portfolios/{id:guid}", async (Guid id, RoadmapDbContext db) =>
        {
            var p = await db.Portfolios.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
            return p is null ? Results.NotFound() : Results.Ok(await PortfolioLogic.OverviewAsync(db, p));
        });

        g.MapPut("/portfolios/{id:guid}", async (Guid id, SavePortfolioRequest req, RoadmapDbContext db) =>
        {
            var p = await db.Portfolios.FirstOrDefaultAsync(x => x.Id == id);
            if (p is null) return Results.NotFound();
            var error = await PortfolioLogic.ApplyAsync(db, p, req);
            if (error is not null) return Results.BadRequest(new { error });
            await db.SaveChangesAsync();
            return Results.Ok(await PortfolioLogic.OverviewAsync(db, p));
        });

        // A portfolio with a ledger goes only with force=true: the transactions go with it.
        g.MapDelete("/portfolios/{id:guid}", async (Guid id, bool? force, RoadmapDbContext db) =>
        {
            var p = await db.Portfolios.FirstOrDefaultAsync(x => x.Id == id);
            if (p is null) return Results.NotFound();
            var count = await db.PortfolioTransactions.CountAsync(t => t.PortfolioId == id);
            if (count > 0 && force != true) return Results.BadRequest(new { error = $"this portfolio has {count} transactions; pass force=true to delete them with it." });
            db.Portfolios.Remove(p);
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        g.MapGet("/portfolios/{id:guid}/performance", async (Guid id, RoadmapDbContext db) =>
        {
            var p = await db.Portfolios.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
            return p is null ? Results.NotFound() : Results.Ok(await PortfolioLogic.PerformanceAsync(db, p));
        });

        // ─── Ledger ───

        g.MapGet("/portfolios/{id:guid}/transactions", async (Guid id, RoadmapDbContext db) =>
        {
            var p = await db.Portfolios.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
            return p is null ? Results.NotFound() : Results.Ok(await PortfolioLogic.TransactionsAsync(db, p));
        });

        g.MapPost("/portfolios/{id:guid}/transactions", async (Guid id, SaveTransactionRequest req, RoadmapDbContext db, MarketData market) =>
        {
            var p = await db.Portfolios.FirstOrDefaultAsync(x => x.Id == id);
            if (p is null) return Results.NotFound();
            var (dto, error) = await PortfolioWrites.AddTransactionAsync(db, market, p, req);
            return error is not null ? Results.BadRequest(new { error }) : Results.Ok(dto);
        });

        g.MapPost("/portfolios/{id:guid}/transactions/import", async (Guid id, ImportRequest req, RoadmapDbContext db, MarketData market) =>
        {
            var p = await db.Portfolios.FirstOrDefaultAsync(x => x.Id == id);
            if (p is null) return Results.NotFound();
            var (result, error) = await PortfolioWrites.ImportAsync(db, market, p, req.Transactions ?? [], req.Replace == true);
            return error is not null ? Results.BadRequest(new { error }) : Results.Ok(result);
        });

        g.MapPut("/transactions/{id:guid}", async (Guid id, SaveTransactionRequest req, RoadmapDbContext db, MarketData market) =>
        {
            var (dto, error, notFound) = await PortfolioWrites.UpdateTransactionAsync(db, market, id, req, patch: false);
            if (notFound) return Results.NotFound();
            return error is not null ? Results.BadRequest(new { error }) : Results.Ok(dto);
        });

        g.MapDelete("/transactions/{id:guid}", async (Guid id, RoadmapDbContext db) =>
        {
            var (_, error, notFound) = await PortfolioWrites.DeleteTransactionAsync(db, id);
            if (notFound) return Results.NotFound();
            return error is not null ? Results.BadRequest(new { error }) : Results.NoContent();
        });

        // ─── Instruments ───

        // What is already here first, then the provider's directory.
        g.MapGet("/instruments/search", async (string? q, RoadmapDbContext db, MarketData market) =>
        {
            var query = (q ?? "").Trim();
            if (query.Length == 0) return Results.Ok(Array.Empty<object>());
            var upper = query.ToUpperInvariant();
            var lower = query.ToLowerInvariant();
            var known = await db.Instruments.AsNoTracking()
                .Where(i => i.Symbol.StartsWith(upper) || i.Name.ToLower().Contains(lower))
                .OrderBy(i => i.Symbol).Take(8).ToListAsync();
            var results = known.Select(i => new { symbol = i.Symbol, name = i.Name, type = i.Type, exchange = i.Exchange, currency = i.Currency, known = true }).ToList();
            string? note = null;
            try
            {
                foreach (var t in await market.SearchAsync(query, default))
                    if (results.All(r => r.symbol != t.Symbol))
                        results.Add(new { symbol = t.Symbol, name = t.Name, type = t.Type, exchange = t.Exchange, currency = t.Currency, known = false });
            }
            catch (MarketDataException e) { note = e.Message; }
            return Results.Ok(new { results = results.OrderByDescending(r => r.symbol == upper).ThenByDescending(r => r.known).Take(12), note });
        });

        g.MapGet("/instruments/{symbol}", async (string symbol, int? days, RoadmapDbContext db) =>
        {
            var s = PortfolioLogic.NormalizeSymbol(symbol);
            var inst = await db.Instruments.AsNoTracking().FirstOrDefaultAsync(i => i.Symbol == s);
            return inst is null ? Results.NotFound() : Results.Ok(await PortfolioLogic.InstrumentDetailAsync(db, inst, days ?? 0));
        });

        // Create or edit by hand. The way in for anything the price provider does not list.
        g.MapPut("/instruments/{symbol}", async (string symbol, SaveInstrumentRequest req, RoadmapDbContext db, MarketData market) =>
        {
            var (inst, error) = await PortfolioLogic.SaveInstrumentAsync(db, market, symbol, req);
            if (inst is null) return Results.BadRequest(new { error });
            await db.SaveChangesAsync();
            return Results.Ok(PortfolioLogic.ToDto(inst));
        });

        g.MapPost("/instruments/{symbol}/price", async (string symbol, SetPriceRequest req, RoadmapDbContext db) =>
        {
            var s = PortfolioLogic.NormalizeSymbol(symbol);
            var inst = await db.Instruments.FirstOrDefaultAsync(i => i.Symbol == s);
            if (inst is null) return Results.NotFound();
            var error = await PortfolioLogic.SetPriceAsync(db, inst, req.Price, req.Date);
            if (error is not null) return Results.BadRequest(new { error });
            await db.SaveChangesAsync();
            return Results.Ok(PortfolioLogic.ToDto(inst));
        });

        g.MapPost("/instruments/{symbol}/prices", async (string symbol, List<ImportPrice> prices, RoadmapDbContext db) =>
        {
            var s = PortfolioLogic.NormalizeSymbol(symbol);
            var inst = await db.Instruments.FirstOrDefaultAsync(i => i.Symbol == s);
            if (inst is null) return Results.NotFound();
            var (result, error) = await PortfolioWrites.ImportPricesAsync(db, inst, prices);
            return error is not null ? Results.BadRequest(new { error }) : Results.Ok(result);
        });

        g.MapPost("/instruments/{symbol}/splits", async (string symbol, SaveSplitRequest req, RoadmapDbContext db, MarketData market) =>
        {
            var s = PortfolioLogic.NormalizeSymbol(symbol);
            var inst = await db.Instruments.FirstOrDefaultAsync(i => i.Symbol == s);
            if (inst is null) return Results.NotFound();
            var (result, error) = await PortfolioWrites.AddSplitAsync(db, market, inst, req);
            return error is not null ? Results.BadRequest(new { error }) : Results.Ok(result);
        });

        // ─── Watchlist ───

        g.MapGet("/watchlist", async (RoadmapDbContext db) => Results.Ok(await PortfolioLogic.WatchlistAsync(db)));

        g.MapPost("/watchlist", async (SaveWatchlistRequest req, RoadmapDbContext db, MarketData market) =>
        {
            var w = new WatchlistItem { Id = Guid.NewGuid() };
            var error = await PortfolioLogic.ApplyAsync(db, market, w, req);
            if (error is not null) return Results.BadRequest(new { error });
            db.Watchlist.Add(w);
            await db.SaveChangesAsync();
            return Results.Ok((await PortfolioLogic.WatchlistAsync(db)).First(x => x.Id == w.Id));
        });

        g.MapPut("/watchlist/{id:guid}", async (Guid id, SaveWatchlistRequest req, RoadmapDbContext db, MarketData market) =>
        {
            var w = await db.Watchlist.FirstOrDefaultAsync(x => x.Id == id);
            if (w is null) return Results.NotFound();
            // The form sends every field: a blank one clears.
            var full = req with { Reason = req.Reason ?? "", Priority = req.Priority ?? 0, TargetPrice = req.TargetPrice ?? 0 };
            var error = await PortfolioLogic.ApplyAsync(db, market, w, full);
            if (error is not null) return Results.BadRequest(new { error });
            await db.SaveChangesAsync();
            return Results.Ok((await PortfolioLogic.WatchlistAsync(db)).First(x => x.Id == w.Id));
        });

        g.MapDelete("/watchlist/{id:guid}", async (Guid id, RoadmapDbContext db) =>
        {
            var w = await db.Watchlist.FirstOrDefaultAsync(x => x.Id == id);
            if (w is null) return Results.NotFound();
            db.Watchlist.Remove(w);
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        // ─── Prices ───

        // Bring quotes up to date now. Asks a provider only for what is not already stored.
        g.MapPost("/refresh", async (RoadmapDbContext db, MarketData market) =>
        {
            try { return Results.Ok(await market.RefreshQuotesAsync(db, interactive: true, default)); }
            catch (Exception e) when (e is MarketDataException or HttpRequestException or TaskCanceledException)
            {
                market.Status.Fail("refresh", e);
                return Results.Ok(new RefreshResult(market.Settings.HasPolygon, market.Settings.HasFinnhub, null, 0, 0, [e.Message]));
            }
        });

        g.MapGet("/status", async (RoadmapDbContext db, MarketData market) => Results.Ok(await PortfolioWrites.StatusAsync(db, market)));
    }
}
