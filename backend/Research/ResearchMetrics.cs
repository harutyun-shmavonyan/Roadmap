using Microsoft.EntityFrameworkCore;
using Roadmap.Api.Data;
using Roadmap.Api.Investing;
using System.Text.Json;

namespace Roadmap.Api.Research;

public static class Valuation
{
    public static bool Valid(EquityModel m) => m is { CashPerShare: > 0 and <= 1000000, Growth: >= -90 and <= 100,
        Discount: >= 1 and <= 50, Terminal: >= -10 and <= 10 } && m.Discount - m.Terminal >= 0.5m;
    public static decimal Value(EquityModel m)
    {
        decimal cash = m.CashPerShare, pv = 0, divisor = 1;
        for (int i = 0; i < 5; i++)
        {
            cash *= 1 + m.Growth / 100;
            divisor *= 1 + m.Discount / 100;
            pv += cash / divisor;
        }
        return pv + cash * (100 + m.Terminal) / (m.Discount - m.Terminal) / divisor;
    }
    public static object Estimate(EquityModel m, decimal price)
    {
        if (!Valid(m) || price <= 0) return new { error = "Invalid rates, price or FCFE." };
        decimal lo = -90, hi = 100;
        bool bounded = Value(m with { Growth = lo }) <= price && price <= Value(m with { Growth = hi });
        for (int n = 0; n < 45; n++)
        {
            var mid = (lo + hi) / 2;
            if (Value(m with { Growth = mid }) < price) lo = mid; else hi = mid;
        }
        return new { fairValue = Math.Round(Value(m), 4), impliedGrowthPct = bounded ? Math.Round(lo, 3) : (decimal?)null };
    }
}

public static class ResearchMetrics
{
    record Quote(string Symbol, string Currency, DateOnly Day, decimal Close);
    record Recommendation(Guid Id, DateOnly Day, string Symbol, string Action, string? Benchmark);
    record Pair(string A, string B, int Count, double R);
    static decimal Change(decimal start, decimal end) => Math.Round(100 * (end / start - 1), 2);

    static Pair? Correlation(string a, string b, Dictionary<DateOnly,decimal> x, Dictionary<DateOnly,decimal> y)
    {
        var common = x.Keys.Intersect(y.Keys).Where(d => d >= ResearchBook.Today.AddDays(-120)).Order().TakeLast(61).ToArray();
        if (common.Length < 31) return null;
        var xs = common.Zip(common.Skip(1), (i,j) => Math.Log((double)(x[j]/x[i]))).ToArray();
        var ys = common.Zip(common.Skip(1), (i,j) => Math.Log((double)(y[j]/y[i]))).ToArray();
        var mx = xs.Average(); var my = ys.Average();
        var den = Math.Sqrt(xs.Sum(r => (r-mx)*(r-mx)) * ys.Sum(r => (r-my)*(r-my)));
        if (den < 1e-12) return null;
        return new(a,b,xs.Length,Math.Round(xs.Zip(ys,(u,v)=>(u-mx)*(v-my)).Sum()/den,3));
    }

    public static async Task<object> Calculate(RoadmapDbContext db, Guid id)
    {
        var p = await db.Portfolios.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id);
        if (p == null) return new { error = "Unknown portfolio." };
        var book = await PortfolioLogic.OverviewAsync(db, p);
        var today = ResearchBook.Today;
        var since = today.AddDays(-400);
        var picks = new List<Recommendation>();
        await foreach (var row in db.InvestmentBriefs.AsNoTracking().Where(b => b.PortfolioId == id && b.Day >= since)
            .OrderByDescending(x => x.Published).AsAsyncEnumerable())
        {
            var bench = JsonSerializer.Deserialize<Snapshot>(row.Snapshot, ResearchBook.Json)?.Benchmark;
            foreach (var c in ResearchBook.Parse(row.Report).Calls.Where(c => c.Action is "buy" or "add" or "trim" or "exit"))
                picks.Add(new(row.Id, row.Day, c.Symbol, c.Action, bench));
            if (picks.Count >= 300) break;
        }
        var held = book.Positions.Take(20).Select(x => x.Instrument.Symbol).ToArray();
        var symbols = picks.Select(x => x.Symbol).Concat(picks.Select(x => x.Benchmark ?? "")).Concat(held).Distinct().ToArray();
        var quotes = await (from q in db.InstrumentPrices.AsNoTracking() join i in db.Instruments on q.InstrumentId equals i.Id
            where symbols.Contains(i.Symbol) && q.Date >= since && q.Date <= today && q.Close > 0
            select new Quote(i.Symbol, i.Currency, q.Date, q.Close)).ToListAsync();
        var prices = quotes.GroupBy(x => x.Symbol).ToDictionary(g => g.Key, g => g.ToDictionary(x => x.Day, x => x.Close));
        var currencies = quotes.GroupBy(x => x.Symbol).ToDictionary(g => g.Key, g => g.First().Currency);
        var pairs = new List<Pair>();
        foreach (var a in held)
        foreach (var b in held.Where(t => string.CompareOrdinal(a,t) < 0))
            if (prices.TryGetValue(a, out var x) && prices.TryGetValue(b, out var y) && Correlation(a,b,x,y) is {} pair)
                pairs.Add(pair);

        var measured = new List<object>();
        foreach (var pick in picks.Take(300))
        {
            var bench = pick.Benchmark ?? "";
            if (!prices.TryGetValue(pick.Symbol, out var x) || !prices.TryGetValue(bench, out var y) ||
                currencies[pick.Symbol] != currencies[bench]) continue;
            var dates = x.Keys.Intersect(y.Keys).Where(d => d > pick.Day).Order().ToArray();
            if (dates.Length == 0 || dates[0] > pick.Day.AddDays(7)) continue;
            var first = dates[0];
            foreach (var days in new[] {30,90,180,365})
            {
                var last = dates.FirstOrDefault(d => d >= first.AddDays(days));
                if (last == default || last > first.AddDays(days+7)) continue;
                var stock = Change(x[first],x[last]); var index = Change(y[first],y[last]);
                var edge = (pick.Action is "trim" or "exit" ? -1 : 1) * (stock - index);
                measured.Add(new { pick.Id, pick.Day, pick.Symbol, pick.Action, bench, first, last, days, stock, index, edge });
            }
        }
        return new { measured, candidates = Math.Min(300,picks.Count), pairs = pairs.OrderByDescending(x => Math.Abs(x.R)) };
    }
}
