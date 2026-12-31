using Microsoft.EntityFrameworkCore;
using Roadmap.Api.Data;
using Roadmap.Api.Investing;
using System.Text.Json;

namespace Roadmap.Api.Research;

public static class CompanyScreen
{
    // Fixed public endpoints. Do not send user tickers, portfolio details or credentials.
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
    public static async Task<string> Quarterly(HttpClient http,CancellationToken token)
    {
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
            using var doc=JsonDocument.Parse(await PublicFeeds.Download(http,url,token));
            return Parse(doc.RootElement);
        }
        const string rev="RevenueFromContractWithCustomerExcludingAssessedTax", inc="NetIncomeLoss";
        var a=await Fetch(rev,year);
        var b=await Fetch(rev,year-1);
        var c=await Fetch(inc,year);
        var d=await Fetch(inc,year-1);
        if(new[]{a.Count,b.Count,c.Count,d.Count}.Min()<25)throw new InvalidDataException();
        var tickers=new Dictionary<int,string>();
        try{
            await Task.Delay(350,token);
            using var doc=JsonDocument.Parse(await PublicFeeds.Download(http,"https://www.sec.gov/files/company_tickers.json",token));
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
        if(all.Count<25)throw new InvalidDataException();
        var profitable=all.Where(x=>x.Margin>=5 && x.Growth>=10 && x.DeltaMargin>=0).ToArray();
        var recovery=all.Where(x=>x.DeltaMargin>4&&x.Growth>=0&&x.Margin>0&&x.Margin<=x.DeltaMargin+5).ToArray();
        return Desk.J(new{source="SEC quarterly US GAAP frames",year,q,urls,universe=a.Count,eligible=all.Count,
            excluded=a.Count-all.Count,profitable=profitable.Length,turnarounds=recovery.Length,
            growth=profitable.OrderByDescending(x=>x.Growth).Take(15),
            recovery=recovery.OrderByDescending(x=>x.DeltaMargin).Take(15),
            rotation=all.OrderBy(x=>x.Cik).Where((x,i)=>i%Math.Max(1,all.Count/12)==Desk.Day.DayNumber%Math.Max(1,all.Count/12)).Take(12),
            caveat="Revenue tag subset. Require four year-over-year facts, matched ends, both sales >= $50M, bounded outliers. Check acquisition gains, latest filing, cash and price."});
    }

    // Free secondary distribution of SEC annual fundamentals. Distinct period and universe.
    public const string AnnualUrl="https://raw.githubusercontent.com/datasets/s-and-p-500-companies-financials/main/data/constituents-financials.csv";
    public record AnnualRow(string Symbol, DateOnly End, DateOnly Filed, decimal Revenue, decimal Margin, decimal? OperatingCash=null, decimal? Shares=null);
    public static string Annual(byte[] bytes)
    {
        using var rows=FundData.Csv(bytes).GetEnumerator();
        if(!rows.MoveNext()) throw new InvalidDataException();
        var header=rows.Current;
        int Index(string name) => Array.IndexOf(header,name) is >=0 and var i ? i : throw new InvalidDataException();
        int symbol=Index("Symbol"), end=Index("Fiscal Year End"), filed=Index("10-K Filed"),
            sales=Index("Revenue"), profit=Index("Net Income");
        int cash=Array.IndexOf(header,"Operating Cash Flow"),shares=Array.IndexOf(header,"Diluted Shares");
        static decimal? Optional(string[] row,int i)=>i>=0&&decimal.TryParse(row[i],System.Globalization.NumberStyles.Number,
            System.Globalization.CultureInfo.InvariantCulture,out var v)?v:null;
        var eligible=new Dictionary<string,AnnualRow>();
        int universe=0;
        while(rows.MoveNext())
        {
            var r=rows.Current;
            universe++;
            if(r.Length!=header.Length || !DateOnly.TryParseExact(r[end],"yyyy-MM-dd",out var period) ||
                !DateOnly.TryParseExact(r[filed],"yyyy-MM-dd",out var day) || day<period || day>Desk.Day ||
                period<Desk.Day.AddDays(-550) || !decimal.TryParse(r[sales],out var revenue) || revenue<50_000_000 ||
                !decimal.TryParse(r[profit],out var income) || Math.Abs(income)>revenue) continue;
            var ticker=r[symbol].Replace('-','.');
            if(Desk.Ticker(ticker)) eligible[ticker]=new(ticker,period,day,revenue,Math.Round(income/revenue*100,2),Optional(r,cash),Optional(r,shares));
        }
        if(universe<450 || eligible.Count<300) throw new InvalidDataException();
        return Desk.J(new {universe, rows=eligible.Values});
    }

    public static async Task<string> Run(RoadmapDbContext db,MarketDataSettings settings,string requested,int limit,CancellationToken token)
    {
        var cache=await PublicFeeds.Read(db);
        var status=cache.Values.Where(x=>x.Feed is "sec" or "annual")
            .Select(x=>new{x.Feed,x.Checked,x.Fetched,x.Failure}).ToArray();
        var sec=cache.GetValueOrDefault("sec");
        if(sec?.Payload!=null && sec.Fetched>DateTime.UtcNow.AddDays(-7))
        {
            var result=System.Text.Json.Nodes.JsonNode.Parse(sec.Payload)!;
            result["feeds"]=JsonSerializer.SerializeToNode(status);
            result["cachedAfterFailure"]=sec.Failure!=null;
            return result.ToJsonString();
        }
        object? annual=null;
        var backup=cache.GetValueOrDefault("annual");
        if(backup?.Payload!=null && backup.Fetched>DateTime.UtcNow.AddDays(-14))
        {
            using var data=JsonDocument.Parse(backup.Payload);
            var items=data.RootElement.GetProperty("rows").Deserialize<AnnualRow[]>(ResearchBook.Json)!;
            annual=new {source=AnnualUrl,universe=data.RootElement.GetProperty("universe").GetInt32(),eligible=items.Length,
                highestNetMargins=items.OrderByDescending(x=>x.Margin).Take(limit),
                rotation=items.OrderBy(x=>x.Symbol,StringComparer.Ordinal).Where((x,i)=>i%(items.Length/limit)==Desk.Day.DayNumber%(items.Length/limit)).Take(limit),
                caveat="S&P 500 annual 10-K subset. Verify the filing and interim results before use."};
        }
        var since=Desk.Day.AddDays(-50);
        var history=await (from row in db.InstrumentPrices.AsNoTracking()
            join instrument in db.Instruments.AsNoTracking() on row.InstrumentId equals instrument.Id
            where row.Date>=since&&row.Date<=Desk.Day&&row.Close>0&&instrument.Currency=="USD"
            select new{instrument.Symbol,row.Date,row.Close}).ToListAsync(token);
        var matches=history.GroupBy(x=>x.Symbol).Select(g=>{
            var end=g.MaxBy(x=>x.Date)!;
            var start=g.Where(x=>x.Date<=end.Date.AddDays(-28)).MaxBy(x=>x.Date);
            return new{symbol=g.Key,day=end.Date,close=end.Close,start=start?.Date,
                change=start==null?(decimal?)null:Math.Round((end.Close/start.Close-1)*100,2)};
        }).Where(x=>x.change!=null&&x.day>=Desk.Day.AddDays(-7)&&x.start>=x.day.AddDays(-35)).OrderBy(x=>x.change).ToList();
        var names=requested.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        return Desk.J(new{source="Limited local USD price history",feeds=status,annual,
            eligible=matches.Count,universe=history.Select(x=>x.Symbol).Distinct().Count(),
            requested=matches.Where(x=>names.Contains(x.symbol)),losers=matches.Take(limit),leaders=matches.TakeLast(limit).Reverse(),
            caveat="Local price changes only. Annual filings, when supplied, are separate and cannot establish quarterly growth."});
    }
}
