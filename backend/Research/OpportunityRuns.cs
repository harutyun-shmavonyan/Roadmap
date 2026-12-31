using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Roadmap.Api.Data;

namespace Roadmap.Api.Research;

public record RunCheck(string Pass, string Key, string Finding, string Status, Citation? Source, bool Outside = false);
public record RunCard(string Symbol, string Listing, string Name, string Kind, string Call,
    string Currency, decimal? Price, DateTimeOffset? Quoted, decimal? Low, decimal? High,
    string Why, string Risk, string Next, string Thesis, string Pricing, string History,
    string HistoryStatus, string Challenge, string Alternative, string Invalidation,
    Citation[] Sources, string? Valuation = null, string? Review = null,
    Dictionary<string,string>? Evidence = null, string? Exception = null, int? Episodes = null,
    string? Fit=null,string? FitReason=null,PriceModel? Model=null,Study? Study=null);
public record RunInput(Guid Id, Guid? Previous, string SnapshotKey, DateTimeOffset Started,
    DateTimeOffset Cutoff, string Status, string Summary, string? Gap, RunCheck[] Checks,
    RunCard[] Cards, string[] Leads, JsonElement? Record = null, int Version = 3,RunAudit? Audit=null);
public record RunChange(string Symbol, string Listing, string Kind, Guid Source,
    string? PriorCall, decimal? PriorPrice, decimal? PriorLow, decimal? PriorHigh, string? PriorCurrency);
public sealed class RunRow
{
    public Guid Id { get; set; }
    public DateTime Published { get; set; }
    public string Payload { get; set; } = "";
    public string? Coverage {get;set;}
    public string Comparison { get; set; } = "";
}

public static class OpportunityRuns
{
    public static readonly string[] Plan =
        ["global_changes","supply","market","companies","follow_up","exploration","bargains"];
    public static readonly string[] Requirements = ["quote","valuation","thesis","independent","risk",
        "alternatives","entry","history","quality","net_costs","monitoring"];
    static bool Text(string? s, int max=3500) => !string.IsNullOrWhiteSpace(s) && s.Length<=max;
    static bool Code(string? s) => Text(s,24) && Regex.IsMatch(s!, "^[A-Z0-9][A-Z0-9._-]*$");
    static int Words(string s) => s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
    static string? Validate(RunInput r)
    {
        if (r.Version!=4 || r.Id==Guid.Empty || !Text(r.SnapshotKey,128) || r.Started>r.Cutoff ||
            r.Cutoff>DateTimeOffset.UtcNow.AddMinutes(2) || r.Started.Year<2000)
            return "Check the version, ID, snapshot and timestamps.";
        if (r.Status is not ("complete" or "partial" or "failed") || !Text(r.Summary,400) ||
            Words(r.Summary)>30 || Regex.Split(r.Summary.Trim(),@"(?<=[.!?])\s+").Length>2 ||
            r.Gap?.Length>1600 || (r.Status!="complete" && !Text(r.Gap)))
            return "Use a 1–2 sentence summary of at most 30 words. Explain any coverage gaps.";
        if (r.Cards is null || r.Checks is null || r.Leads is null || r.Leads.Any(s=>!Text(s,900)) ||
            (r.Status=="failed" && r.Cards.Length!=0))
            return "Invalid cards, checks or leads. A failed run cannot issue recommendations.";

        var day=DateOnly.FromDateTime(r.Cutoff.UtcDateTime.AddHours(4));
        bool ValidSource(Citation? s) => s!=null && Text(s.Title,250) && Text(s.Url,2000) &&
            Uri.TryCreate(s.Url,UriKind.Absolute,out var uri) && uri.Scheme=="https" &&
            uri.UserInfo=="" && s.Date.Year>=1900 && s.Date<=day;
        var keys=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var c in r.Checks)
            if (c==null || c.Pass==null || !Plan.Contains(c.Pass) || !Text(c.Key,140) ||
                !keys.Add(c.Key.Trim()) || !Text(c.Finding,1300) || c.Status is not ("lead" or "quiet" or "blocked")
                || (c.Status!="blocked" && c.Pass=="exploration" && !c.Outside)
                || (c.Source!=null || c.Status!="blocked") && !ValidSource(c.Source))
                return "Each distinct check needs a pass, key, result and dated source, or a blocked reason.";
        if (r.Status=="complete" && (r.Checks.Any(c=>c.Status=="blocked") ||
            Plan.Except(r.Checks.Select(c=>c.Pass)).Any()))
            return "A complete run requires all discovery passes and no blocked checks.";
        var instruments=new HashSet<(string,string)>();
        foreach (var c in r.Cards)
        {
            if (c==null || !Code(c.Symbol) || !Code(c.Listing) || !instruments.Add((c.Symbol,c.Listing)) ||
                !Text(c.Name,120) || c.Kind is not ("Stock" or "ETF") ||
                c.Call is not ("Consider buying" or "Watch" or "Recheck" or "Dropped") ||
                !Code(c.Currency) || !Regex.IsMatch(c.Currency, "^[A-Z]{3}$") || c.Price is <=0 ||
                c.Quoted.HasValue!=c.Price.HasValue || c.Quoted>r.Cutoff || c.Quoted?.Year<1900 ||
                c.Low is <=0 || c.High is <=0 || c.Low!=null && (c.High==null || c.Low>=c.High))
                return "Check listing, decision, currency, price date, bounds and duplicate cards.";
            string[] fields=[c.Why,c.Risk,c.Next,c.Thesis,c.Pricing,c.History,c.Challenge,c.Alternative,c.Invalidation];
            if (fields.Any(x=>!Text(x)) || Words($"{c.Name} {c.Symbol} {c.Call} {c.Why} {c.Risk} {c.Next}")>45 ||
                c.HistoryStatus is not ("supported" or "limited" or "none" or "blocked") ||
                (c.HistoryStatus=="supported" && !(c.Episodes>=5)) || (c.High!=null && !Text(c.Valuation)) ||
                c.Sources is not {Length:>0} || c.Sources.Any(s=>!ValidSource(s)))
                return $"Check {c.Symbol} card length, history, valuation and sources.";
            if (c.Call!="Consider buying") continue;
            if (r.Status!="complete" || c.Price==null || c.Low==null || c.High==null || c.Price>c.High || c.Price<c.Low ||
                c.Quoted<r.Cutoff.AddDays(-5) || r.Cutoff<DateTimeOffset.UtcNow.AddDays(-2) ||
                c.HistoryStatus=="blocked" || (c.HistoryStatus!="supported" && !Text(c.Exception)) ||
                !Text(c.Review) || c.Evidence==null || Requirements.Any(k=>!Text(c.Evidence.GetValueOrDefault(k))) ||
                c.Sources.Select(s=>s.Url).Distinct().Count()<2)
                return $"Incomplete buying evidence, stale price or out-of-range quote for {c.Symbol}.";
        }
        return null;
    }

    public static async Task<object> List(RoadmapDbContext db, Guid book, int offset)
    {
        var rows=await db.Database.SqlQuery<RunIndex>($"""
            SELECT id AS "Id",published AS "Published",cutoff AS "Cutoff",summary AS "Summary",status AS "Status",
                jsonb_array_length(payload->'cards') AS "Count"
            FROM opportunity_runs WHERE book={book}
            ORDER BY published DESC,id DESC LIMIT 31 OFFSET {Math.Max(0,offset)}
            """).ToListAsync();
        return new {runs=rows.Take(30),more=rows.Count>30};
    }

    public record RunIndex(Guid Id,DateTime Published,DateTime Cutoff,string Summary,string Status,int Count);
    static async Task<RunRow?> Find(RoadmapDbContext db,Guid book,Guid? id)
    {
        var rows=await db.Database.SqlQuery<RunRow>($"""
            SELECT id AS "Id",published AS "Published",payload::text AS "Payload",comparison::text AS "Comparison",coverage::text AS "Coverage"
            FROM opportunity_runs WHERE book={book} AND ({id}::uuid IS NULL OR id={id}::uuid)
            ORDER BY published DESC,id DESC LIMIT 1
            """).ToListAsync();
        return rows.SingleOrDefault();
    }
    static RunInput Parse(RunRow row) => JsonSerializer.Deserialize<RunInput>(row.Payload,ResearchBook.Json)!;
    static RunChange[] Diff(RunRow row) => JsonSerializer.Deserialize<RunChange[]>(row.Comparison,ResearchBook.Json)!;
    public static async Task<object?> Detail(RoadmapDbContext db, Guid book, Guid? id)
    {
        var row=await Find(db,book,id);
        return row==null ? null : new {row.Published,run=Parse(row),changes=Diff(row),coverage=row.Coverage==null?null:JsonSerializer.Deserialize<OpportunityIntake.Meter>(row.Coverage,ResearchBook.Json)};
    }

    // Omitted instruments keep a reference to the last real observation. Never re-issue an older buy.
    static RunChange[] Compare(RunInput r, RunRow? prior)
    {
        var old=prior==null ? null : Parse(prior);
        var pending=new Dictionary<(string,string),RunChange>();
        if (prior!=null)
            foreach(var d in Diff(prior).Where(x=>x.Kind=="Unreviewed"))
                pending[(d.Symbol,d.Listing)]=d;
        if (old!=null)
            foreach(var c in old.Cards)
                pending[(c.Symbol,c.Listing)]=new(c.Symbol,c.Listing,c.Call=="Dropped"?"Dropped":"Unreviewed",
                    old.Id,c.Call,c.Price,c.Low,c.High,c.Currency);
        var changes=new List<RunChange>();
        foreach(var c in r.Cards)
        {
            pending.Remove((c.Symbol,c.Listing),out var d);
            var last=old?.Cards.FirstOrDefault(x=>x.Symbol==c.Symbol && x.Listing==c.Listing);
            var kind=c.Call=="Dropped"?"Dropped":d==null?"New":d.PriorCall=="Dropped"?"Reopened":
                last==null?"Reviewed again":last.Call!=c.Call?"Decision changed":
                last.Currency!=c.Currency || last.Low!=c.Low || last.High!=c.High?"Range changed":
                Zone(last)!=Zone(c)?"Price crossed range":
                last.Fit!=c.Fit?"Portfolio fit changed":last.Thesis!=c.Thesis || last.Risk!=c.Risk || last.Next!=c.Next || last.Why!=c.Why?"Updated":"Unchanged";
            changes.Add(d==null ? new(c.Symbol,c.Listing,kind,r.Id,null,null,null,null,null) : d with {Kind=kind});
        }
        return [..changes,..pending.Values.Where(x=>x.Kind!="Dropped")];
    }
    static int Zone(RunCard c) => c.Price==null || c.High==null ? 0 : c.Price>c.High ? 1 : c.Price<c.Low ? -1 : 2;

    public static async Task<(object? Value,string? Error)> Save(RoadmapDbContext db,Guid book,RunInput run)
    {
        var raw=Desk.J(run);
        if(raw.Contains(@"\u0000") || raw.Length>3500000) return (null,"Invalid text or run exceeds the 3,500,000 character limit.");
        await using var tx=await db.Database.BeginTransactionAsync();
        // Serialize publishers for one portfolio and compare the parent after acquiring the lock.
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({book.ToString()},0))");
        if(await Find(db,book,run.Id) is {} duplicate)
        {
            if(run.Version==3) return Desk.J(Parse(duplicate))==raw
                ? (new {duplicate.Id,duplicate.Published,reused=true},null) : (null,"Run ID already has a different result.");
            var same=await db.Database.SqlQuery<bool>($"""
                SELECT payload={raw}::jsonb AS "Value" FROM opportunity_runs WHERE book={book} AND id={run.Id}
                """).SingleAsync();
            return same ? (new {duplicate.Id,duplicate.Published,reused=true},null) : (null,"Run ID already has a different result.");
        }
        var error=Validate(run);
        if(error!=null)return (null,error);
        if(!await db.Portfolios.AnyAsync(p=>p.Id==book))return (null,"Unknown portfolio.");
        var prior=await Find(db,book,null);
        if(prior?.Id!=run.Previous || prior!=null && Parse(prior).Cutoff>run.Cutoff)
            return (null,"History moved. Read the latest run before comparing.");
        var snapshot=ResearchBook.Capture(await Desk.Book(db,book));
        if(snapshot.Key!=run.SnapshotKey)return (null,"Portfolio changed. Review the current snapshot.");
        var memory=await OpportunityIntake.Memory(db,book);
        var intake=(await OpportunityIntake.Read(db)).Counts;
        if(run.Status=="complete" && (intake.Feeds<intake.PublishedFeeds || intake.CashScreened==0 || intake.Paired==0 || intake.Headlines==0)
            && string.IsNullOrWhiteSpace(run.Audit?.Fallback))
            return (null,"Explain independent replacements for unavailable feeds, cash screens or price history. Use partial if material gaps remain.");
        var coverage=Desk.J(intake);
        if(OpportunityAudit.Validate(run,memory) is {} failure)return (null,failure);
        var changes=Desk.J(Compare(run,prior));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO opportunity_runs(book,id,cutoff,status,summary,payload,comparison,coverage)
            VALUES({book},{run.Id},{run.Cutoff.UtcDateTime},{run.Status},{run.Summary},{raw}::jsonb,{changes}::jsonb,{coverage}::jsonb)
            """);
        if (run.Audit?.Cases is {Length:>0} cases)
        {
            var json=Desk.J(cases);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO opportunity_cases(book,run,key,area,disposition,due,body)
                SELECT {book},{run.Id},c->>'key',c->>'area',c->>'disposition',(c->>'due')::date,c
                FROM jsonb_array_elements({json}::jsonb) c
                """);
        }
        await tx.CommitAsync();
        return (new {run.Id,reused=false},null);
    }
}
