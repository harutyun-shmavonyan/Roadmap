using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Roadmap.Api.Data;
using Roadmap.Api.Investing;

namespace Roadmap.Api.Research;

public record Note(string Symbol,string Finding,string Risk,string Test,Citation[] Sources,
    string? Capital=null,string? Quality=null,string? Catalyst=null,string? Method=null,
    string? Unit=null,decimal[]? Drivers=null,decimal[]? Multipliers=null,
    string? Currency=null,decimal? Price=null,DateOnly? PriceDate=null,
    string? Status=null,string? Confidence=null,string[]? Affected=null,
    Dictionary<string,decimal>? Constituents=null,string? Reviewer=null,EquityModel? Dcf=null,
    Dictionary<DateOnly,decimal>? Distributions=null);
public record Submission(string SnapshotKey,DateOnly Day,string Job,string Revision,Note[] Items);
public record Verdict(string Symbol,string Action,string Priority,string Reason,string Funding,string Horizon,EntryBand? Entry=null,
    string? CloseWhen=null,DateOnly? CloseOn=null);
public record Resolution(string SnapshotKey,DateOnly Day,string Revision,string Headline,string Summary,
    string Macro,string Risk,string[] Warnings,Citation[] Sources,Verdict[] Decisions,ClosedIdea[]? ClosedIdeas=null);
public record Written(string Job,string Symbol,DateOnly Day,DateTime Stamp,string Revision,Note Note);
public sealed class WorkRecord
{
    public string Job {get;set;} = "";
    public string Symbol {get;set;} = "";
    public DateOnly Day {get;set;}
    public DateTime Stamp {get;set;}
    public string Revision {get;set;} = "";
    public string Body {get;set;} = "";
}
public static class Desk
{
    public static readonly string[] Jobs=["news","monitor","fundamentals","valuation","discovery","industry","challenge","risk","allocation","audit","quarterly","returns"];
    public static readonly string[] Research=["fundamentals","valuation","challenge"];
    public static DateOnly Day=>ResearchBook.Today;
    public static string J(object x)=>JsonSerializer.Serialize(x,ResearchBook.Json);
    public static async Task<Written[]> Read(RoadmapDbContext db,Guid id)
    {
        var rows=await db.Database.SqlQuery<WorkRecord>($"""
            SELECT DISTINCT ON(job,symbol) job AS "Job", symbol AS "Symbol", day AS "Day",stamp AS "Stamp",
              revision AS "Revision", payload::text AS "Body" FROM research_work
            WHERE book={id} ORDER BY job,symbol,stamp DESC
            """).ToListAsync();
        // A later quiet news report must not clear an outstanding material event.
        var events=await db.Database.SqlQuery<WorkRecord>($"""
            SELECT job AS "Job", symbol AS "Symbol", day AS "Day",stamp AS "Stamp",
              revision AS "Revision", payload::text AS "Body" FROM research_work
            WHERE book={id} AND job IN ('news','monitor','quarterly') AND day>={Day.AddDays(-91)}
              AND jsonb_typeof(payload->'affected')='array' ORDER BY stamp DESC
            """).ToListAsync();
        return rows.Concat(events).DistinctBy(r=>(r.Job,r.Symbol,r.Stamp)).Select(r=>new Written(r.Job,r.Symbol,r.Day,r.Stamp,r.Revision,
            JsonSerializer.Deserialize<Note>(r.Body,ResearchBook.Json)!)).ToArray();
    }
    public static async Task<PortfolioDto> Book(RoadmapDbContext db,Guid id)=>
        await PortfolioLogic.OverviewAsync(db,await db.Portfolios.AsNoTracking().SingleAsync(p=>p.Id==id));
    static bool Text(string? s,int n=16)=>s!=null && s.Trim().Length>=n && s.Length<=4000;
    static bool Identifier(string s)=>s!=null && Regex.IsMatch(s,@"\A[A-Za-z0-9_-]{1,48}\z");
    static bool Valid(Citation c)=>c!=null && Text(c.Title,3) && c.Date>new DateOnly(1990,1,1) && c.Date<=Day
        && Uri.TryCreate(c.Url,UriKind.Absolute,out var u) && u.Scheme=="https" && u.UserInfo=="" &&
           u.Host.Contains('.') && !u.IsLoopback && u.Host!="example.org";
    internal static bool Ticker(string s)=>s!=null && Regex.IsMatch(s,@"\A[A-Z0-9.^_-]{1,20}\z");
    static string? Validate(string job,Note n)
    {
        if (!Ticker(n.Symbol) || (!Research.Contains(job) && job is not ("discovery" or "returns") && n.Symbol!="BOOK") ||
            (Research.Contains(job) && n.Symbol=="BOOK")) return "Invalid symbol or scope";
        if(!Text(n.Finding,40)||!Text(n.Risk)||!Text(n.Test)||new[]{n.Finding,n.Risk,n.Test}.Distinct().Count()!=3)
            return "Provide distinct evidence, downside and falsification test";
        if(n.Sources==null || n.Sources.Length>12 || n.Sources.Any(x=>!Valid(x))) return "Bad source or date";
        if(n.Status is not (null or "blocked" or "pending" or "shortlist" or "excluded" or "complete")) return "Unknown status";
        if(n.Affected?.Any(s=>!Ticker(s))==true || n.Affected?.Length>500) return "Invalid event symbols";
        if(n.Constituents is {} parts && (parts.Any(x=>!Ticker(x.Key)||x.Value<=0)||parts.Values.Sum()>100.1m)) return "Invalid weights";
        if(n.Status is "blocked" or "pending")return n.Drivers!=null||n.Dcf!=null||n.Price!=null?"Omit unavailable estimates":null;
        if(job is not ("monitor" or "allocation" or "risk" or "audit" or "quarterly") && n.Sources.Length==0)return "Dated evidence required";
        if(job=="returns" && (n.PriceDate is null || n.PriceDate>Day || n.Price is null or <=0 || n.Currency==null || n.Distributions==null ||
            !DateOnly.TryParse(n.Unit,out var start) || start>n.PriceDate || n.Distributions.Any(x=>x.Key<start||x.Key>n.PriceDate||x.Value<0)))
            return "Check distribution history";
        if(job=="fundamentals" && (!Text(n.Capital,30)||!Text(n.Quality,30)||!Text(n.Catalyst)
            ||n.Sources.Select(x=>x.Url.Split('#')[0]).Distinct().Count()<2 || !Regex.IsMatch(n.Finding+n.Capital,@"\d")))
            return "Incomplete financial evidence, quality, capital, catalyst or two distinct sources";
        if(job=="challenge" && n.Reviewer is not ("separate" or "self"))return "Indicate separate review or self critique";
        if(job=="discovery" && n.Symbol!="BOOK" && n.Status is not ("shortlist" or "excluded"))return "Record screening outcome";
        if(job!="valuation")return null;
        if(n.Confidence is not ("low" or "medium" or "high") || !Text(n.Unit,2) ||
            n.Currency==null || !Regex.IsMatch(n.Currency,"^[A-Z]{3}$")) return "Specify unit, currency and confidence";
        if(n.Price!=null && (n.Price<=0||n.PriceDate==null||n.PriceDate>Day||n.PriceDate<Day.AddDays(-5))) return "Stale idea quote";
        if(n.Method=="fund")return n.Constituents?.Count>0 && n.Finding.Contains('%')?null:"Need expense ratio and verified fund holdings";
        if(n.Method is not ("earnings" or "sales" or "assets" or "cashflow" or "scenario" or "dcf") ||
            n.Drivers is not {Length:3} d || n.Multipliers is not {Length:3} m ||
            d.Concat(m).Any(x=>x<0||x>100000000) || !Text(n.Finding,75))return "Supply three nonnegative drivers and factors with reasoning";
        var v=Values(n);
        if(v[0]>=v[1] || v[1]>=v[2] || v[1]<=0)return "Cases must be ordered and distinct";
        if(n.Method=="dcf" && (n.Dcf==null || !Valuation.Valid(n.Dcf) || Math.Abs(Valuation.Value(n.Dcf)-v[1])>0.05m))
            return "DCF does not reconcile";
        return null;
    }
    public static decimal[] Values(Note n)=>(n.Drivers??[]).Zip(n.Multipliers??[],(a,b)=>Math.Round(a*b,2)).ToArray();
    public static async Task<object> Save(RoadmapDbContext db, Guid id, Submission b)
    {
        if(b==null||b.Day!=Day || !Identifier(b.Revision)||!Jobs.Contains(b.Job) || b.Items is not {Length:>0 and <=250} ||
            b.Items.Any(x=>x==null)||b.Items.Select(x=>x.Symbol).Distinct().Count()!=b.Items.Length)
            return new {error="Check day, job, revision and unique items"};
        var book=await Book(db,id);
        if(ResearchBook.Capture(book).Key!=b.SnapshotKey)return new {error="Stale holdings"};
        foreach(var item in b.Items)
        {
            if(Validate(b.Job,item) is {} issue)return new {error=item.Symbol+" · "+issue};
            var inst=book.Positions.FirstOrDefault(p=>p.Instrument.Symbol==item.Symbol)?.Instrument;
            if(inst!=null && b.Job=="valuation" && item.Status is not ("pending" or "blocked")
                && (inst.Currency!=item.Currency || (inst.Type.Equals("etf",StringComparison.OrdinalIgnoreCase)!=(item.Method=="fund"))))
                return new {error=item.Symbol+" · check fund classification or quote currency"};
        }
        await using var tx=await db.Database.BeginTransactionAsync();
        int created=0;
        foreach(var item in b.Items.OrderBy(n=>n.Symbol))
        {
            var data=J(item);
            int count=await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO research_work(book,job,symbol,day,revision,payload)
                VALUES ({id},{b.Job},{item.Symbol},{b.Day},{b.Revision},CAST({data} AS jsonb))
                ON CONFLICT DO NOTHING
                """);
            if(count==0 && !await db.Database.SqlQuery<int>($"""
                SELECT 1 AS "Value" FROM research_work WHERE book={id} AND job={b.Job} AND day={b.Day}
                AND symbol={item.Symbol} AND revision={b.Revision} AND payload=CAST({data} AS jsonb)
                """).AnyAsync())return new {error="Conflicting revision for "+item.Symbol};
            created+=count;
        }
        await tx.CommitAsync();
        return new {b.Job,b.Revision,accepted=b.Items.Length,created};
    }

    public static DateOnly Due(string job,DateOnly day)
    {
        int gap=job switch {"risk" or "audit"=>7,"allocation"=>31,"quarterly"=>92,"industry"=>4,
            "fundamentals"=>90,"valuation" or "challenge"=>30,_=>1};
        if(job=="industry") gap=day.DayOfWeek==DayOfWeek.Wednesday?3:4;
        if(job=="allocation")return new DateOnly(day.Year,day.Month,1).AddMonths(1);
        if(job=="quarterly")return new DateOnly(day.Year,((day.Month-1)/3)*3+1,1).AddMonths(3);
        if(job is "risk" or "audit" or "industry"){
            gap=1;
            while(!(job switch{
                "risk"=>day.AddDays(gap).DayOfWeek==DayOfWeek.Saturday,
                "audit"=>day.AddDays(gap).DayOfWeek==DayOfWeek.Sunday,
                _=>day.AddDays(gap).DayOfWeek is DayOfWeek.Wednesday or DayOfWeek.Saturday}))gap++;
        }
        return day.AddDays(gap);
    }
    public static string[] Missing(string sym,Written[] rows)
    {
        var gaps=new List<string>();
        var alert=rows.Where(r=>r.Job is "news" or "monitor" or "quarterly" && r.Note.Affected?.Contains(sym)==true)
            .Select(x=>x.Stamp).DefaultIfEmpty().Max();
        foreach(var job in Research)
        {
            var r=rows.FirstOrDefault(x=>x.Symbol==sym&&x.Job==job);
            if(r==null || r.Note.Status is "blocked" or "pending" || Due(job,r.Day)<=Day || r.Stamp<alert || (job=="fundamentals" && r.Note.Sources.All(c=>c.Date<Day.AddDays(-180))))gaps.Add(job);
        }
        return gaps.ToArray();
    }
    public static async Task<object> State(RoadmapDbContext db,Guid id,string? filter=null)
    {
        var b=await Book(db,id);
        var rows=await Read(db,id);
        var queue=b.Positions.Select(p=>{
            var symbol=p.Instrument.Symbol;
            var missing=Missing(symbol,rows);
            var list=rows.Where(x=>x.Symbol==symbol&&Research.Contains(x.Job)).ToList();
            var model=list.FirstOrDefault(x=>x.Job=="valuation")?.Note;
            var due=missing.Length>0?Day:list.Min(r=>Due(r.Job,r.Day));
            return new {symbol,p.Weight,p.Instrument.Type,p.Instrument.Currency,p.Instrument.LastPrice,p.Instrument.LastPriceDate,
                missing, due, updated=list.Select(x=>(DateOnly?)x.Day).Max(),method=model?.Method,
                values=model==null||model.Status is "blocked" or "pending"?Array.Empty<decimal>():Values(model)};
        }).OrderByDescending(x=>x.missing.Length>0).ThenBy(x=>x.due).ThenByDescending(x=>x.Weight).ToArray();
        var jobs=Jobs.Where(j=>j!="returns").Select(job=>{
            var day=rows.Where(r=>r.Job==job).Select(r=>(DateOnly?)r.Day).Max();
            var items=rows.Where(r=>r.Job==job&&r.Day==day).ToList();
            var gaps=Research.Contains(job)?queue.Count(x=>x.missing.Contains(job)):items.Count(x=>x.Note.Status is "blocked" or "pending");
            
            return new {job,day,due=day==null||gaps>0?Day:Research.Contains(job)&&queue.Length>0?rows.Where(r=>r.Job==job&&queue.Any(q=>q.symbol==r.Symbol)).Select(r=>Due(job,r.Day)).DefaultIfEmpty(Day).Min():Due(job,day.Value),gaps,items=items.Count};
        }).ToArray();
        var last=await db.InvestmentBriefs.AsNoTracking().Where(x=>x.PortfolioId==id&&x.RunKey.StartsWith("desk-"))
            .OrderByDescending(x=>x.Published).ThenBy(x=>x.Id)
            .FirstOrDefaultAsync();
        var latest=last==null?null:new { last.Id,last.Day,last.Published,last.RunKey };
        var openIdeas=last==null ? Array.Empty<IdeaRef>() : ResearchBook.OpenIdeas(last,Day)
            .Where(i=>!b.Positions.Any(p=>p.Instrument.Symbol==i.Symbol)).ToArray();
        // Only current external purchases need the extra check. Excluded candidates can number in the thousands.
        var buys=last?.Day==Day ? ResearchBook.Parse(last.Report).Calls
            .Where(c=>c.Action=="buy").Select(c=>c.Symbol).ToHashSet() : new HashSet<string>();
        var ideaGaps=rows.Where(r=>r.Job=="discovery" && buys.Contains(r.Symbol))
            .Select(r=>new { r.Symbol, missing=Missing(r.Symbol,rows), r.Note.Status }).ToArray();
        return new {day=Day,snapshotKey=ResearchBook.Capture(b).Key,queue,jobs,latest,ideaGaps,openIdeas,
            rows=rows.DistinctBy(r=>(r.Job,r.Symbol)).Where(r=>filter==null || filter==r.Job || filter==r.Symbol).ToArray()};
    }
    public static async Task<object> Decide(RoadmapDbContext db,Guid id,Resolution b)
    {
        if(b==null||b.Day!=Day||!Identifier(b.Revision)||b.Decisions==null||b.Decisions.Any(d=>d==null||!Ticker(d.Symbol))||b.Warnings==null||b.Sources is not {Length:>0}||
            b.Sources.Any(s=>!Valid(s))) return new {error="Check revision, date and sources"};
        if(b.ClosedIdeas?.Any(i=>i==null || i.Sources is not {Length:>0} || i.Sources.Any(c=>!Valid(c)))==true)
            return new {error="Supply dated, verified sources for every closure"};
        var book=await Book(db,id);
        var rows=await Read(db,id);
        var calls=new List<Viewpoint>();
        var warnings=b.Warnings.ToList();
        var due=Jobs.Where(j=>j!="returns"&&!Research.Contains(j)).Where(j=>!rows.Where(r=>r.Job==j&&r.Symbol=="BOOK").Take(1).Any(r=>
            r.Note.Status is not ("blocked" or "pending") && Due(j,r.Day)>Day)).ToArray();
        if(due.Length>0)warnings.Add("Missing or overdue work • "+string.Join(", ",due));
        foreach(var d in b.Decisions)
        {
            var symbol=d.Symbol;
            var h=book.Positions.FirstOrDefault(x=>x.Instrument.Symbol==symbol);
            var gaps=Missing(symbol,rows);
            Note? Get(string job)=>rows.FirstOrDefault(x=>x.Symbol==symbol&&x.Job==job)?.Note;
            var f=Get("fundamentals");
            var v=Get("valuation");
            var k=Get("challenge");
            var screen=Get("discovery");
            bool trade=d.Action is "buy" or "add" or "trim" or "exit";
            if(!Text(d.Reason)||!Text(d.Horizon,3)||!Text(d.Funding,8))return new {error=symbol+" · explain decision, horizon and funding"};
            if(gaps.Length>0 && d.Action is not ("review" or "watch"))return new {error=symbol+" · missing "+string.Join(", ",gaps)};
            if(d.Action=="hold" && (h?.Instrument.LastPrice==null||!DateOnly.TryParse(h.Instrument.LastPriceDate,out var quoted)||quoted<Day.AddDays(-5)))return new {error=symbol+" · review stale prices"};
            if(trade && (due.Intersect(new[]{"news","monitor","risk","allocation"}).Any()||k?.Reviewer!="separate"||
                v?.Confidence=="low"||v?.Method=="fund"||!Text(d.Funding,40)||!Text(d.Reason,70)))
                return new {error=symbol+" · pending risk work, confidence, independent review or funding"};
            if(h==null&&d.Action=="buy"&&screen?.Status!="shortlist")return new {error="Screen new names first"};
            var anchor=f??screen??v;
            var values=v==null||gaps.Contains("valuation")?Array.Empty<decimal>():Values(v);
            var value=values.Length==3?new Scenarios(v!.Currency!,values[0],values[1],values[2],
                v.Confidence+" · "+v.Method+" · "+v.Unit+" · "+v.Finding):null;
            var sources=new[]{f,v,k,screen}.OfType<Note>().SelectMany(x=>x.Sources).DistinctBy(x=>x.Url).Take(20).ToArray();
            calls.Add(new Viewpoint(symbol,d.Action,d.Priority,d.Reason,anchor?.Quality??anchor?.Finding??"Research is pending.",
                k?.Finding??anchor?.Risk??"Insufficient verified evidence.",k?.Test??anchor?.Test??"Reassess after verified results.",
                anchor?.Catalyst??v?.Test??"Next financial disclosure",d.Horizon,sources,
                f==null?null:f.Finding+"\n"+f.Capital,v?.Test,d.Funding,null,value,value==null?null:v?.Dcf,
                h==null?v?.Price:null,h==null?v?.PriceDate:null,h==null?v?.Currency:null,d.Entry,d.CloseWhen,d.CloseOn));
        }
        var open=book.Positions.Count(x=>Missing(x.Instrument.Symbol,rows).Length>0);
        if(open>0)warnings.Add($"Holdings needing further work · {open}. See Coverage for the missing steps.");
        return await ResearchBook.Publish(db,id,J(new BriefInput($"desk-{Day:yyyy-MM-dd}-{b.Revision}",b.SnapshotKey,Day,b.Headline,
            b.Summary,b.Macro,b.Risk,warnings.ToArray(),calls.ToArray(),b.Sources,b.ClosedIdeas)));
    }
}

