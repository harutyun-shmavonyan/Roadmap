using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Roadmap.Api.Data;
using static Roadmap.Api.Research.OpportunityCollector;

namespace Roadmap.Api.Research;

public static class OpportunityIntake
{
    public record Health(string Name, DateTime Checked, DateTime? Success, DateTime? Newest, int Received, string? Error);
    public record Observation(string Link,string Sector,string Title,DateTime Published,string Tag,string Feed);
    public record Basket(string Fund,DateOnly AsOf,DateTime Captured,string Data);
    public record Listing(string Symbol,string Exchange,string Name,string Sector,string Country,string Fund,DateOnly Date,
        decimal Usd,DateOnly? From,decimal? Move,decimal? Relative,DateOnly? Filed,decimal? Margin,decimal? OperatingCashYield);
    public record CaseRow(string Key,string Area,string Disposition,DateOnly? Due,Guid Run,DateTime Published,string Body);
    public static Task<List<Health>> Feeds(RoadmapDbContext db)=>db.Database.SqlQuery<Health>($"""
        SELECT name "Name", checked "Checked",success "Success",newest "Newest",received "Received",error "Error"
        FROM opportunity_feeds ORDER BY name
        """).ToListAsync();

    public static async Task<List<CaseRow>> Memory(RoadmapDbContext db, Guid book,string key="")
    {
        return await db.Database.SqlQuery<CaseRow>($"""
            SELECT key "Key",area "Area",disposition "Disposition",due "Due",run "Run",published "Published",body::text "Body" FROM (
                SELECT c.*,r.published,row_number() over(partition by key order by r.published desc,r.id desc) slot
                FROM opportunity_cases c JOIN opportunity_runs r ON c.book=r.book AND c.run=r.id
                WHERE c.book={book} AND ({key}='' OR c.key={key})
            ) ledger WHERE slot=1 OR {key}<>''
            ORDER BY due NULLS LAST,published DESC,key
            """).ToListAsync();
    }

    // Compare listings within the same fund. Never join by bare ticker across markets.
    public static IEnumerable<Listing> Rank(IEnumerable<Basket> points,Dictionary<string,CompanyScreen.AnnualRow> annual)
    {
        var seen=new HashSet<(string,string)>();
        foreach(var fund in points.GroupBy(x=>x.Fund).OrderBy(x=>x.Key=="IVV"?0:x.Key=="ACWI"?2:1).ThenBy(x=>x.Key))
        {
            var current=fund.MaxBy(x=>x.AsOf)!;
            var past=fund.Where(x=>current.AsOf.DayNumber-x.AsOf.DayNumber is >=24 and <=34)
                .MinBy(x=>Math.Abs(current.AsOf.DayNumber-x.AsOf.DayNumber-28));
            var old=past==null?null:JsonSerializer.Deserialize<Member[]>(past.Data,ResearchBook.Json)!
                .ToDictionary(x=>(x.Symbol,x.Exchange));
            var list=JsonSerializer.Deserialize<Member[]>(current.Data,ResearchBook.Json)!;
            var changes=new Dictionary<(string,string),decimal>();
            foreach(var x in list)
                if(old?.GetValueOrDefault((x.Symbol,x.Exchange)) is { } p && p.Name==x.Name && p.Usd>0)
                    changes[(x.Symbol,x.Exchange)]=Math.Round(100*(x.Usd/p.Usd-1),2);
            var sectors=list.Where(x=>changes.ContainsKey((x.Symbol,x.Exchange))).GroupBy(x=>x.Sector)
                .Where(g=>g.Count()>=5).ToDictionary(g=>g.Key,g=>g.Select(x=>changes[(x.Symbol,x.Exchange)]).Order().ElementAt(g.Count()/2));
            foreach(var x in list)
            {
                if(!seen.Add((x.Symbol,x.Exchange)))continue;
                decimal? move=changes.TryGetValue((x.Symbol,x.Exchange),out var n)?n:null;
                var row=current.Fund=="IVV"?annual.GetValueOrDefault(x.Symbol.Replace('-','.')):null;
                decimal? yield=row?.OperatingCash!=null && row.Shares>0 && x.Usd>0
                    ?Math.Round(100*row.OperatingCash.Value/row.Shares.Value/x.Usd,2):null;
                yield return new(x.Symbol,x.Exchange,x.Name,x.Sector,x.Country,current.Fund,current.AsOf,
                    x.Usd,past?.AsOf,move,sectors.TryGetValue(x.Sector,out var med)?move-med:null,row?.Filed,row?.Margin,yield);
            }
        }
    }

    public record Meter(int Listings,int Countries,int CashScreened,int Paired,int Headlines,int Sectors,
        int Feeds,int PublishedFeeds,DateTime? Latest,DateTime Observed);
    public static async Task<(Meter Counts,List<Listing> Stocks,List<Observation> News,List<Health> Health)> Read(RoadmapDbContext db)
    {
        var now=DateTime.UtcNow;
        var baskets=await db.Database.SqlQuery<Basket>($"""
            WITH dated AS (SELECT *,max(asof) over(partition by fund) latest FROM opportunity_universe)
            SELECT fund "Fund",asof "AsOf",captured "Captured",items::text "Data"
            FROM dated WHERE latest>={Desk.Day.AddDays(-10)} AND (asof=latest OR latest-asof BETWEEN 24 AND 34)
            """).ToListAsync();
        var snapshot=await db.Database.SqlQuery<string>($"""
            SELECT payload AS "Value" FROM research_feeds WHERE feed='annual' AND fetched>{now.AddDays(-14)} AND payload IS NOT NULL
            """).FirstOrDefaultAsync();
        var annual=new Dictionary<string,CompanyScreen.AnnualRow>();
        if(snapshot!=null){
            using var parsed=JsonDocument.Parse(snapshot);
            annual=parsed.RootElement.GetProperty("rows").Deserialize<CompanyScreen.AnnualRow[]>(ResearchBook.Json)!
                .ToDictionary(a=>a.Symbol);
        }
        var stocks=Rank(baskets,annual).ToList();
        var news=await db.Database.SqlQuery<Observation>($"""
            SELECT link "Link",sector "Sector",title "Title",published "Published",tag "Tag",feed "Feed" FROM (
                SELECT *,row_number() OVER (PARTITION BY lower(title) ORDER BY published,link) rn
                FROM opportunity_news WHERE published BETWEEN {now.AddDays(-14)} AND {now}
            ) d WHERE rn=1 ORDER BY published DESC,link
            """).ToListAsync();
        var health=(await Feeds(db)).Where(x=>Sources.Any(f=>f.Id==x.Name)).ToList();
        var counts=new Meter(stocks.Count,stocks.DistinctBy(x=>x.Country).Count(),stocks.Count(x=>x.OperatingCashYield.HasValue),
            stocks.Count(x=>x.Move.HasValue),news.Count,news.DistinctBy(x=>x.Sector).Count(),
            health.Count(x=>x.Error==null && x.Success>now.AddHours(26*-1)),Sources.Length,
            news.Select(x=>(DateTime?)x.Published).FirstOrDefault(),now);
        return (counts,stocks,news,health);
    }

    // Visit every group before taking a second member. No fixed shortlist.
    static IEnumerable<T> Spread<T>(IEnumerable<T> rows,Func<T,string> group)=>
        rows.GroupBy(group).SelectMany(g=>g.Select((item,i)=>(item,i))).OrderBy(x=>x.i).Select(x=>x.item);

    public static bool Due(CaseRow x,DateOnly day)=>x.Disposition=="legacy"||x.Due<=day;
    public static async Task<object> Section(RoadmapDbContext db,Guid book,string section)
    {
        var parts=section.Split(':');
        var mode=parts.ElementAtOrDefault(1)??"overview";
        var offset=int.TryParse(parts.ElementAtOrDefault(2),out var n) ? Math.Max(n,0) : 0;
        object Page<T>(IEnumerable<T> rows,int size=30)
        {
            var page=rows.Skip(offset).Take(size+1).ToArray();
            return new {items=page.Take(size),next=page.Length>size?$"opportunities:{mode}:{offset+size}":null};
        }
        if(mode=="run" && Guid.TryParse(parts.ElementAtOrDefault(2),out var runId))
        {
            var field=parts.ElementAtOrDefault(3);
            var pageIndex=int.TryParse(parts.ElementAtOrDefault(4),out var index)?Math.Max(index,0):0;
            string? path=field switch{
                "cards"=>"{cards}", "checks"=>"{checks}", "sources"=>"{audit,sources}", "cases"=>"{audit,cases}",_=>null};
            if(path==null)return new {error="Use cards, checks, sources or cases."};
            var limit=field=="cards"?1:10;
            var rows=await db.Database.SqlQuery<string>($"""
                SELECT item::text AS "Value" FROM opportunity_runs r
                CROSS JOIN LATERAL jsonb_array_elements(r.payload #> {path}::text[]) WITH ORDINALITY AS j(item,n)
                WHERE r.book={book} AND r.id={runId}
                ORDER BY n LIMIT {limit+1} OFFSET {pageIndex}
                """).ToListAsync();
            return new {items=rows.Take(limit).Select(x=>JsonSerializer.Deserialize<JsonElement>(x)),
                next=rows.Count>limit?$"opportunities:run:{runId}:{field}:{pageIndex+limit}":null};
        }
        if(mode=="feeds")
        {
            var health=(await Feeds(db)).Where(x=>Sources.Any(f=>f.Id==x.Name)).ToList();
            return Sources.Select(f=>new{f.Id,f.Area,f.Url,f.Basket,state=health.Find(x=>x.Name==f.Id)});
        }
        if(mode=="desk")return Page((await Desk.Read(db,book)).OrderByDescending(x=>x.Stamp)
            .Select(x=>new{x.Job,x.Symbol,x.Day,x.Note.Finding,x.Note.Test,x.Note.Sources}),12);
        if(mode=="case" && parts.Length<3) return new {error="Supply the case key."};
        var memory=await Memory(db,book,mode=="case"?string.Join(':',parts.Skip(2)):"");
        var day=Desk.Day;
        if(mode is "memory" or "case")
        {
            var items=memory.Select(x=>new{x.Key,x.Area,x.Disposition,x.Due,x.Run,x.Published,body=JsonSerializer.Deserialize<JsonElement>(x.Body)});
            return mode=="case"?items.OrderByDescending(x=>x.Published):Page(items.OrderByDescending(x=>x.Disposition=="legacy"),15);
        }
        var (counts,stocks,news,status)=await Read(db);
        if(mode=="all")return Page(stocks.OrderBy(x=>x.Exchange).ThenBy(x=>x.Symbol),50);
        if(mode=="sectors")return stocks.GroupBy(x=>x.Sector).OrderBy(g=>g.Key)
            .Select(g=>new{sector=g.Key,count=g.Count(),countries=g.DistinctBy(x=>x.Country).Count(),
                cashScreened=g.Count(x=>x.OperatingCashYield.HasValue),paired=g.Count(x=>x.Relative.HasValue),
                cashLeader=g.Where(x=>x.OperatingCashYield.HasValue).MaxBy(x=>x.OperatingCashYield),
                laggard=g.Where(x=>x.Relative.HasValue).MinBy(x=>x.Relative),
                strongest=g.Where(x=>x.Relative.HasValue).MaxBy(x=>x.Relative)});
        if(mode=="news")return Page(Spread(news.OrderBy(x=>x.Tag=="shock"?0:x.Tag=="other"?2:1),x=>x.Sector));
        if(mode=="screen")
        {
            var cash=Spread(stocks.Where(x=>x.OperatingCashYield.HasValue).OrderByDescending(x=>x.OperatingCashYield),x=>x.Sector);
            var move=Spread(stocks.Where(x=>x.Relative.HasValue).OrderByDescending(x=>Math.Abs(x.Relative!.Value)),x=>x.Sector);
            var rotation=Spread(stocks.OrderBy(x=>Rotate(x.Exchange+x.Symbol,day.DayNumber)),x=>x.Country);
            var streams=new[]{("cash",cash),("move",move),("rotation",rotation)};
            return Page(streams.SelectMany(s=>s.Item2.Select((item,i)=>new{reason=s.Item1,item,i}))
                .OrderBy(x=>x.i).DistinctBy(x=>(x.item.Exchange,x.item.Symbol)));
        }
        if(mode!="overview")return new {error="Unknown Opportunities section."};
        var due=memory.Where(x=>Due(x,day)).ToList();
        var outcomes=await db.Database.SqlQuery<string>($"""
            SELECT body->>'outcome' AS "Value" FROM opportunity_cases
            WHERE book={book} AND body->>'outcome' IN ('met','missed')
            """).ToListAsync();
        return new {counts,tracked=memory.Count,due=due.Count,met=outcomes.Count(x=>x=="met"),missed=outcomes.Count(x=>x=="missed"),
            upcoming=due.Take(12).Select(x=>new{x.Key,x.Run,x.Due}),
            sectors=news.GroupBy(x=>x.Sector).Select(g=>new{area=g.Key,count=g.Count(),shocks=g.Count(x=>x.Tag=="shock")}),
            unavailable=Sources.Where(f=>!status.Any(x=>x.Name==f.Id && x.Error==null && x.Success>counts.Observed.AddHours(-26))).Select(f=>f.Id)};
    }
    static uint Rotate(string identity,int day)
    {
        uint hash=(uint)day;
        foreach(char c in identity)hash=unchecked((hash^c)*16777619);
        return hash;
    }
}
