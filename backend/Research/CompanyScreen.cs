using Microsoft.EntityFrameworkCore;
using Roadmap.Api.Data;
using Roadmap.Api.Investing;
using System.Text.Json;

namespace Roadmap.Api.Research;

public static class CompanyScreen
{
    // Fixed public endpoints. Do not send user tickers, portfolio details or credentials.
    static readonly SemaphoreSlim Gate=new(1);
    static string? cached;
    static DateTime expires;
    record Fact(string Name,decimal Number,string End,string Accession);
    record Candidate(int Cik,string Name,string? Ticker,string End,decimal Sales,decimal Growth,
        decimal Margin,decimal DeltaMargin,string SalesFiling,string ProfitFiling);
    static Dictionary<int,Fact> Parse(JsonElement doc)
    {
        var facts=new Dictionary<int,Fact>();
        foreach(var r in doc.GetProperty("data").EnumerateArray())
            if(r.TryGetProperty("val",out var v)&&v.TryGetDecimal(out var n))
                facts[r.GetProperty("cik").GetInt32()]=new(r.GetProperty("entityName").GetString()??"",
                    n,r.GetProperty("end").GetString()??"",r.GetProperty("accn").GetString()??"");
        return facts;
    }
    public static async Task<string> Run(RoadmapDbContext db,MarketDataSettings settings,string requested,int limit,CancellationToken token)
    {
        if(!await Gate.WaitAsync(2000,token))return Desk.J(new{error="Another screen is running. Retry after it finishes."});
        try
        {
            if(cached!=null && expires>DateTime.UtcNow)return cached;
            using var http=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,
                AutomaticDecompression=System.Net.DecompressionMethods.All}){MaxResponseContentBufferSize=16000000,Timeout=TimeSpan.FromSeconds(12)};
            http.DefaultRequestHeaders.UserAgent.ParseAdd(settings.UserAgent);
            var urls=new List<string>();
            var period=Desk.Day.AddDays(-55);
            var q=(period.Month-1)/3;
            int year=q==0?period.Year-1:period.Year;
            if(q==0)q=4;
            async Task<Dictionary<int,Fact>> Fetch(string concept,int y)
            {
                var url=$"https://data.sec.gov/api/xbrl/frames/us-gaap/{concept}/USD/CY{y}Q{q}.json";
                urls.Add(url);
                await Task.Delay(350,token);
                using var doc=JsonDocument.Parse(await http.GetByteArrayAsync(url,token));
                return Parse(doc.RootElement);
            }
            try
            {
                const string rev="RevenueFromContractWithCustomerExcludingAssessedTax", inc="NetIncomeLoss";
                var a=await Fetch(rev,year);
                var b=await Fetch(rev,year-1);
                var c=await Fetch(inc,year);
                var d=await Fetch(inc,year-1);
                if(a.Count<25)throw new InvalidDataException();
                var tickers=new Dictionary<int,string>();
                try{
                    await Task.Delay(350,token);
                    using var doc=JsonDocument.Parse(await http.GetByteArrayAsync("https://www.sec.gov/files/company_tickers.json",token));
                    foreach(var e in doc.RootElement.EnumerateObject())
                        tickers.TryAdd(e.Value.GetProperty("cik_str").GetInt32(),e.Value.GetProperty("ticker").GetString()??"");
                }catch(Exception e) when(e is HttpRequestException or JsonException or TaskCanceledException){ /* CIKs remain usable */ }
                var all=new List<Candidate>();
                foreach(var (id,x) in a)
                {
                    if(!b.TryGetValue(id,out var y)|| !c.TryGetValue(id,out var u)|| !d.TryGetValue(id,out var v) ||
                        x.End!=u.End||y.End!=v.End||Math.Min(y.Number,x.Number)<50000000m)continue;
                    var growth=100*(x.Number/y.Number-1);
                    var margin=100*u.Number/x.Number;
                    var delta=margin-100*v.Number/y.Number;
                    if(Math.Abs(growth)>300||Math.Abs(margin)>100||Math.Abs(delta)>100)continue;
                    all.Add(new(id,x.Name,tickers.GetValueOrDefault(id),x.End,x.Number,Math.Round(growth,2),
                        Math.Round(margin,2),Math.Round(delta,2),x.Accession,u.Accession));
                }
                if(all.Count==0)throw new InvalidDataException();
                var profitable=all.Where(x=>x.Margin>=5 && x.Growth>=10 && x.DeltaMargin>=0).ToArray();
                var recovery=all.Where(x=>x.DeltaMargin>4&&x.Growth>=0&&x.Margin>0&&x.Margin<=x.DeltaMargin+5).ToArray();
                cached=Desk.J(new{source="SEC quarterly US GAAP frames",year,q,urls,universe=a.Count,eligible=all.Count,
                    excluded=a.Count-all.Count,profitable=profitable.Length,turnarounds=recovery.Length,
                    growth=profitable.OrderByDescending(x=>x.Growth).Take(15),
                    recovery=recovery.OrderByDescending(x=>x.DeltaMargin).Take(15),
                    rotation=all.OrderBy(x=>x.Cik).Where((x,i)=>i%Math.Max(1,all.Count/12)==Desk.Day.DayNumber%Math.Max(1,all.Count/12)).Take(12),
                    caveat="Revenue tag subset. Require four year-over-year facts, matched ends, both sales >= $50M, bounded outliers. Check acquisition gains, latest filing, cash and price."});
                expires=DateTime.UtcNow.AddHours(6);
                return cached;
            }
            catch(Exception ex) when(ex is HttpRequestException or TaskCanceledException or InvalidDataException or JsonException or KeyNotFoundException)
            {
                var since=Desk.Day.AddDays(-50);
                var history=await (from row in db.InstrumentPrices.AsNoTracking()
                    join instrument in db.Instruments.AsNoTracking() on row.InstrumentId equals instrument.Id
                    where row.Date>=since&&row.Date<=Desk.Day&&row.Close>0&&instrument.Currency=="USD"
                    select new{instrument.Symbol,row.Date,row.Close}).ToListAsync();
                var matches=history.GroupBy(x=>x.Symbol).Select(g=>{
                    var end=g.MaxBy(x=>x.Date)!;
                    var start=g.Where(x=>x.Date<=end.Date.AddDays(-28)).MaxBy(x=>x.Date);
                    return new{symbol=g.Key,day=end.Date,close=end.Close,start=start?.Date,
                        change=start==null?(decimal?)null:Math.Round((end.Close/start.Close-1)*100,2)};
                }).Where(x=>x.change!=null&&x.day>=Desk.Day.AddDays(-7)&&x.start>=x.day.AddDays(-35)).OrderBy(x=>x.change).ToList();
                var names=requested.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
                return Desk.J(new{source="Limited local USD price history",reason=ex is HttpRequestException e?e.StatusCode?.ToString():ex.GetType().Name,
                    eligible=matches.Count,universe=history.Select(x=>x.Symbol).Distinct().Count(),
                    requested=matches.Where(x=>names.Contains(x.symbol)),losers=matches.Take(limit),leaders=matches.TakeLast(limit).Reverse(),
                    caveat="SEC frames unavailable. Supplement with public market lists, verify primary financial statements. Report the limited coverage."});
            }
        }
        finally{Gate.Release();}
    }
}
