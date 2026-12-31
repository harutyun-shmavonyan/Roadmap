using Microsoft.EntityFrameworkCore;
using Roadmap.Api.Data;
using Roadmap.Api.Investing;
using System.Text.Json;

namespace Roadmap.Api.Research;

public static class BookAnalysis
{
    record Quote(string Symbol, string Currency, DateOnly Day, decimal Close);
    record Recommendation(Guid Id, DateOnly Day, string Symbol, string Action, string? Benchmark, string Confidence);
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

    public static async Task<object> Calculate(RoadmapDbContext db, Guid id, bool full = false)
    {
        var p = await db.Portfolios.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id);
        if (p == null) return new { error = "Unknown portfolio." };
        var book = await PortfolioLogic.OverviewAsync(db, p);
        var today = ResearchBook.Today;
        var since = today.AddDays(-400);
        var research=await Desk.Read(db,id);
        var picks = new List<Recommendation>();
        await foreach (var row in db.InvestmentBriefs.AsNoTracking().Where(b => b.PortfolioId == id && b.Day >= since)
            .OrderByDescending(x => x.Published).AsAsyncEnumerable())
        {
            var bench = JsonSerializer.Deserialize<Snapshot>(row.Snapshot, ResearchBook.Json)?.Benchmark;
            foreach (var c in ResearchBook.Parse(row.Report).Calls.Where(c => c.Action is "buy" or "add" or "trim" or "exit" or "watch"))
                picks.Add(new(row.Id, row.Day, c.Symbol, c.Action, bench, c.Value?.Method.Split('·')[0].Trim()??"unrated"));
            
        }
        var held = book.Positions.Select(x => x.Instrument.Symbol).ToArray();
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

        var history=await db.Database.SqlQuery<WorkRecord>($"""
            SELECT DISTINCT ON(symbol,day) job AS "Job", symbol AS "Symbol", day AS "Day",stamp AS "Stamp",
              revision AS "Revision", payload::text AS "Body" FROM research_work
            WHERE book={id} AND job='returns' AND day>={since} ORDER BY symbol,day,stamp DESC
            """).ToListAsync();
        var adjustments=history.Select(r=>JsonSerializer.Deserialize<Note>(r.Body,ResearchBook.Json)!)
            .Where(n=>n.Status=="complete" && n.PriceDate!=null).GroupBy(n=>n.Symbol)
            .ToDictionary(g=>g.Key,g=>g.OrderByDescending(n=>n.PriceDate).First());
        foreach(var n in history.Select(r=>JsonSerializer.Deserialize<Note>(r.Body,ResearchBook.Json)!))
            if(n.Price is >0 && n.PriceDate is {} pd && n.Currency!=null && (!currencies.ContainsKey(n.Symbol)||currencies[n.Symbol]==n.Currency))
            {
                currencies[n.Symbol]=n.Currency;
                if(!prices.ContainsKey(n.Symbol))prices[n.Symbol]=new();
                prices[n.Symbol].TryAdd(pd,n.Price.Value);
            }
        decimal? Income(string s,DateOnly start,DateOnly end)
        {
            if(!adjustments.TryGetValue(s,out var n)||n.Currency!=currencies[s]||n.PriceDate<end||n.Unit==null||
                !DateOnly.TryParse(n.Unit,out var from)||from>start||n.Distributions==null)return null;
            return n.Distributions.Where(x=>x.Key>start&&x.Key<=end).Sum(x=>x.Value);
        }
        var measured = new List<object>();
        foreach (var pick in picks)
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
                var si=Income(pick.Symbol,first,last);
                var bi=Income(bench,first,last);
                bool total=si.HasValue && bi.HasValue;
                if(total){ stock=Change(x[first],x[last]+si!.Value); index=Change(y[first],y[last]+bi!.Value); }
                decimal peak=x[first], drawdown=0;
                foreach(var date in x.Keys.Where(d=>d>=first&&d<=last).Order()){
                    peak=Math.Max(peak,x[date]); drawdown=Math.Min(drawdown,Change(peak,x[date]));
                }
                var edge = (pick.Action is "trim" or "exit" ? -1 : 1) * (stock - index);
                measured.Add(new { pick.Id, pick.Day, pick.Symbol, pick.Action, bench, first, last, days, stock, index, edge, total, drawdown,pick.Confidence });
            }
        }
        var combined=new Dictionary<string,decimal>();
        var funds=new List<object>();
        var cache=await PublicFeeds.Read(db);
        var parts=new Dictionary<string,Dictionary<string,decimal>>();
        var direct=new Dictionary<string,decimal>();
        var unpriced=new List<string>();
        foreach(var pos in book.Positions)
        {
            var holding=pos.Instrument.Symbol;
            if(pos.Weight is {} weight) direct[holding]=weight;
            else unpriced.Add(holding);
            var note=research.FirstOrDefault(x=>x.Symbol==holding && x.Job=="valuation" && x.Note.Method=="fund");
            if(pos.Instrument.Type!="etf" && note==null) continue;
            var saved=cache.GetValueOrDefault(holding);
            var data=saved?.Payload==null?null:JsonSerializer.Deserialize<FundData>(saved.Payload);
            var ageLimit=holding=="VOO"?65:7;
            if(data?.AsOf<today.AddDays(-ageLimit)) data=null;
            var manual=note?.Day>=today.AddDays(-ageLimit)?note.Note.Constituents:null;
            var weights=data?.Weights ?? manual ?? new Dictionary<string,decimal>();
            parts[holding]=weights;
            funds.Add(new {
                symbol=holding,covered=weights.Values.Sum(), constituents=weights.Count,
                source=data!=null?FundData.Urls[holding]:manual!=null?"valuation note":"unavailable",
                asOf=data?.AsOf, noteDay=data==null?note?.Day:null,
                fetched=saved?.Fetched, failure=saved?.Failure
            });
        }
        var exposure=Exposure.Calculate(direct,parts);
        var overlap=exposure.Where(x=>x.Indirect>0 && direct.ContainsKey(x.Symbol))
            .ToDictionary(x=>x.Symbol,x=>x.Indirect);
        var shown=full?exposure:exposure.Where((x,i)=>i<25 || x.Direct>0 || x.Funds>1).ToArray();
        var books=await db.Portfolios.AsNoTracking().Where(x=>x.BaseCurrency==book.BaseCurrency).ToListAsync();
        foreach(var item in books)
        {
            var source=item.Id==id?book:await PortfolioLogic.OverviewAsync(db,item);
            foreach(var p0 in source.Positions.Where(x=>x.MarketValue>0)){
                var ticker=p0.Instrument.Symbol;
                combined[ticker]=combined.GetValueOrDefault(ticker)+p0.MarketValue!.Value;
            }
        }
        decimal capital=combined.Values.Sum();
        return new { measured, candidates = picks.Count, pairs = pairs.OrderByDescending(x => Math.Abs(x.R)),
            exposure=shown, exposureCount=exposure.Length, unpriced,
            possible=held.Length*(held.Length-1)/2, funds,overlap,books=books.Count,
            combined=combined.OrderByDescending(x=>x.Value).Select(x=>new {symbol=x.Key,weight=Math.Round(x.Value*100/capital,2)}),
            actual=new {book.Summary.Realized,book.Summary.Unrealized,book.Summary.Dividends,book.Summary.Fees,book.Summary.Xirr,book.Summary.TotalGain},
            unscored=picks.Where(pick=>!prices.ContainsKey(pick.Symbol)||!prices.ContainsKey(pick.Benchmark??"")).Select(z=>z.Symbol).Distinct()
        };
    }
}

