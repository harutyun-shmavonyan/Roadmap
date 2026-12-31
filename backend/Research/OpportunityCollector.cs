using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using Roadmap.Api.Data;
using Roadmap.Api.Investing;

namespace Roadmap.Api.Research;

// No user data, API keys or discovered links are ever sent to the feeds.
public sealed class OpportunityCollector(IServiceScopeFactory scopes, MarketDataSettings settings,
    ILogger<OpportunityCollector> log) : BackgroundService
{
    public record Feed(string Id,string Area,string Url,bool Basket=false);
    public record Headline(string Link,string Feed,string Sector,string Title,DateTime Published,string Tag);
    public record Member(string Symbol,string Name,string Exchange,string Sector,string Country,decimal Usd);
    public static readonly Feed[] Sources = [
        new("fed", "Macro", "https://www.federalreserve.gov/feeds/press_all.xml"),
        new("ecb", "Macro", "https://www.ecb.europa.eu/rss/press.html"),
        new("boe", "Macro", "https://www.bankofengland.co.uk/rss/news"),
        new("japan", "Macro", "https://www.boj.or.jp/en/rss/whatsnew.xml"),
        new("bea", "Macro", "https://apps.bea.gov/rss/rss.xml"),
        new("eia", "Energy", "https://www.eia.gov/rss/todayinenergy.xml"),
        new("iea2", "Energy", "https://www.eia.gov/rss/press_rss.xml"),
        new("utility", "Utilities", "https://www.utilitydive.com/feeds/news/"),
        new("supply", "Logistics", "https://www.supplychaindive.com/feeds/news/"),
        new("manufacturing", "Industry", "https://www.manufacturingdive.com/feeds/news/"),
        new("retail", "Consumer", "https://www.retaildive.com/feeds/news/"),
        new("pharma", "Biotech", "https://www.biopharmadive.com/feeds/news/"),
        new("finance", "Banks", "https://www.bankingdive.com/feeds/news/"),
        new("food", "Food", "https://www.fooddive.com/feeds/news/"),
        new("chips", "Semiconductors", "https://semiengineering.com/feed/"),
        new("Nasa", "Space", "https://www.nasa.gov/news-release/feed/"),
        new("freight", "Transport", "https://www.freightwaves.com/feed"),
        new("insurance", "Insurance", "https://www.insurancejournal.com/rss/news/"),
        new("modernRetail", "Consumer", "https://www.modernretail.co/feed/"),
        new("engineering", "Technology", "https://spectrum.ieee.org/feeds/feed.rss"),
        new("prnews", "Earnings", "https://www.prnewswire.com/rss/financial-services-latest-news/earnings-releases-and-operating-results-list.rss"),
        new("SEC", "Regulation", "https://www.sec.gov/news/pressreleases.rss"),
        new("ft", "World", "https://www.ft.com/world?format=rss"),
        new("et", "India", "https://economictimes.indiatimes.com/markets/rssfeeds/1977021501.cms"),
        new("health", "Healthcare", "https://www.healthcaredive.com/feeds/news/"),
        new("data", "Data centres", "https://www.datacenterdynamics.com/en/rss/"),
        new("IVV", "US large", "https://www.ishares.com/us/products/239726/ishares-core-sp-500-etf/latest-holdings.csv",true),
        new("IWM", "US small", "https://www.ishares.com/us/products/239710/ishares-russell-2000-etf/latest-holdings.csv",true),
        new("IEUR", "Europe", "https://www.ishares.com/us/products/264617/ishares-core-msci-europe-etf/latest-holdings.csv",true),
        new("IEMG", "Emerging markets", "https://www.ishares.com/us/products/244050/ishares-core-msci-emerging-markets-etf/latest-holdings.csv",true),
        new("ACWI", "Global", "https://www.ishares.com/us/products/239600/ishares-msci-acwi-etf/latest-holdings.csv",true)
    ];

    public static string CleanUrl(string raw)
    {
        if(raw?.Length>1800 || !Uri.TryCreate(raw,UriKind.Absolute,out var u) ||
           u.Scheme!="https" || u.UserInfo!="" || u.Host.Length<3) return "";
        var query=u.Query.TrimStart('?').Split('&',StringSplitOptions.RemoveEmptyEntries)
            .Where(q=>!Regex.IsMatch(q,@"^(utm_|gclid=|fbclid=|mc_eid=|mc_cid=)",RegexOptions.IgnoreCase));
        return new UriBuilder(u){ Fragment="",Query=string.Join("&",query) }.Uri.AbsoluteUri;
    }

    public static Headline[] Headlines(Feed source,byte[] bytes,DateTime now)
    {
        using var reader=XmlReader.Create(new MemoryStream(bytes),new XmlReaderSettings{
            DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=2_500_000});
        var doc=XDocument.Load(reader);
        var rows=new List<Headline>();
        foreach(var item in doc.Descendants().Where(x=> x.Name.LocalName is "item" or "entry"))
        {
            string Get(string key) => item.Elements().FirstOrDefault(x=>x.Name.LocalName==key)?.Value.Trim()??"";
            var title=Regex.Replace(WebUtility.HtmlDecode(Get("title")),@"\s+"," ").Trim();
            var href=Get("link");
            if(href=="")href=item.Elements().FirstOrDefault(x=>x.Name.LocalName=="link")?.Attribute("href")?.Value??"";
            if(title.Length is <5 or >500 || href.Length==0 || !Uri.TryCreate(new Uri(source.Url),href,out var uri)) continue;
            if(uri.Scheme=="http" && uri.Host==new Uri(source.Url).Host)uri=new UriBuilder(uri){Scheme="https",Port=-1}.Uri;
            var link=CleanUrl(uri.AbsoluteUri);
            var date=new[]{"pubDate","published","date","updated"}.Select(Get).FirstOrDefault(s=>s!="")??"";
            date=date.Replace(" EST"," -0500").Replace(" EDT"," -0400");
            if(link=="" || !DateTimeOffset.TryParse(date,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var stamp)
                || stamp.UtcDateTime>now || stamp.UtcDateTime<now.AddDays(-90))continue;
            string tag=Regex.IsMatch(title,@"\b(shortage|halts?|recall|disruption|ban|closes?|outage|cuts?|suspends?|sanctions?)\b",RegexOptions.IgnoreCase)?"shock":
                Regex.IsMatch(title,@"\b(awards?|orders?|capacity|backlog|factory|approv\w+|acquires?|tender|demand|deploy\w*)\b",RegexOptions.IgnoreCase)?"capacity":
                Regex.IsMatch(title,@"\b(guidance|prices?|rates?|inflation|forecast|outlook|earnings|sales)\b",RegexOptions.IgnoreCase)?"expectations":"other";
            rows.Add(new(link,source.Id,source.Area,title,stamp.UtcDateTime,tag));
        }
        return rows.DistinctBy(x=>x.Link).ToArray();
    }

    public static (DateOnly AsOf, Member[] Rows) Constituents(byte[] bytes)
    {
        var date=default(DateOnly);
        int ix=-1,name=-1,asset=-1,sector=-1,country=-1,price=-1,exchange=-1,currency=-1,last=-1;
        var rows=new List<Member>();
        foreach(var row in FundData.Csv(bytes))
        {
            if(row.Length>1 && row[0].Contains("Holdings as of",StringComparison.OrdinalIgnoreCase))
                DateOnly.TryParse(row[1],CultureInfo.InvariantCulture,DateTimeStyles.None,out date);
            if(row[0]=="Ticker"){
                int Col(string s)=>Array.IndexOf(row,s) is >=0 and var i? i:throw new InvalidDataException();
                ix=Col("Ticker");name=Col("Name");asset=Col("Asset Class");sector=Col("Sector");
                country=Col("Location");price=Col("Price");exchange=Col("Exchange");currency=Col("Currency");
                last=new[]{ix,name,asset,sector,country,price,exchange,currency}.Max();continue;
            }
            if(ix<0||row.Length<=last||row[asset]!="Equity"||row[currency]!="USD"||
                row[exchange] is "-" or "" || !Desk.Ticker(row[ix])||row[ix]=="-"||
                !decimal.TryParse(row[price],NumberStyles.Number,CultureInfo.InvariantCulture,out var amount)||amount<=0)continue;
            rows.Add(new(row[ix],row[name],row[exchange],row[sector],row[country],amount));
        }
        if(date>Desk.Day||date<Desk.Day.AddDays(-10)||rows.Count<300)throw new InvalidDataException("Missing dated universe");
        return (date,rows.DistinctBy(x=>(x.Symbol,x.Exchange)).ToArray());
    }
    public static async Task Ingest(RoadmapDbContext db,Feed f,byte[] input,CancellationToken ct)
    {
        DateTime latest;
        int size;
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        if(f.Basket)
        {
            var (date,rows)=Constituents(input);
            var week=date.AddDays(-(((int)date.DayOfWeek+6)%7));
            size=rows.Length;
            latest=date.ToDateTime(TimeOnly.MinValue,DateTimeKind.Utc);
            var values=Desk.J(rows);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO opportunity_universe(fund,week,asof,items) VALUES({f.Id},{week},{date},{values}::jsonb)
                ON CONFLICT(fund,week) DO UPDATE SET captured=now(),asof=excluded.asof,items=excluded.items
                WHERE opportunity_universe.asof<excluded.asof
                """,ct);
        }
        else
        {
            var batch=Headlines(f,input,DateTime.UtcNow);
            if(batch.Length==0)throw new InvalidDataException("No usable dated items");
            size=batch.Length;
            latest=batch.Max(x=>x.Published);
            var json=Desk.J(batch);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO opportunity_news(link,feed,sector,title,published,tag)
                SELECT link,feed,sector,title,published,tag FROM jsonb_to_recordset({json}::jsonb)
                  AS v(link text, feed text, sector text, title text, published timestamptz, tag text)
                ON CONFLICT(link) DO NOTHING
                """,ct);
        }
        await db.Database.ExecuteSqlInterpolatedAsync($"""
             INSERT INTO opportunity_feeds(name,checked,success,newest,received)
             VALUES ({f.Id},now(),now(),{latest},{size})
             ON CONFLICT(name) DO UPDATE SET checked=now(),success=now(),newest=excluded.newest,
             received=excluded.received,error=null
             """,ct);
        await tx.CommitAsync(ct);
    }

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if(!settings.Background)return;
        using var http=new HttpClient(new HttpClientHandler {AllowAutoRedirect=false,
            AutomaticDecompression=DecompressionMethods.All,UseCookies=false}){MaxResponseContentBufferSize=2_500_000};
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",settings.UserAgent);
        await Task.Delay(TimeSpan.FromSeconds(4),ct);
        while(!ct.IsCancellationRequested)
        {
            try
            {
                using var scope=scopes.CreateScope();
                var db=scope.ServiceProvider.GetRequiredService<RoadmapDbContext>();
                var states=await OpportunityIntake.Feeds(db);
                foreach(var f in Sources.OrderByDescending(x=>x.Basket))
                {
                    var state=states.FirstOrDefault(x=>x.Name==f.Id);
                    if(state!=null && state.Checked.AddHours(state.Error!=null?2:f.Basket?12:3)>DateTime.UtcNow)continue;
                    try
                    {
                        var data=await PublicFeeds.Download(http,f.Url,ct);
                        await Ingest(db,f,data,ct);
                    }
                    catch(Exception ex) when(!ct.IsCancellationRequested && ex is not OutOfMemoryException)
                    {
                        var reason=ex is HttpRequestException{StatusCode:{} code}?$"HTTP {(int)code}":ex.GetType().Name;
                        await db.Database.ExecuteSqlInterpolatedAsync($"""
                            INSERT INTO opportunity_feeds(name,checked,error) VALUES({f.Id},now(),{reason})
                            ON CONFLICT(name) DO UPDATE SET checked=now(),error=excluded.error
                            """,ct);
                        log.LogWarning("Opportunity source {Name}: {Failure}",f.Id,reason);
                    }
                    await Task.Delay(550,ct);
                }
                await db.Database.ExecuteSqlRawAsync("DELETE FROM opportunity_news WHERE published<now()-interval '90 days'",ct);
                await db.Database.ExecuteSqlRawAsync("DELETE FROM opportunity_universe WHERE asof<current_date-56",ct);
            }
            catch(Exception ex) when(!ct.IsCancellationRequested && ex is not OutOfMemoryException)
            {
                log.LogWarning("Opportunity intake cycle interrupted: {Reason}",ex.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromMinutes(20),ct);
        }
    }
}
