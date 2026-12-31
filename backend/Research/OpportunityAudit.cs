using System.Text.RegularExpressions;

namespace Roadmap.Api.Research;

public record ReadSource(string Title,string Url,DateOnly Date,string Type,string Origin,string Finding);
public record ResearchCase(string Key,string Area,string Disposition,string Reason,string[] Checks,
    DateOnly? Due=null,string? Test=null,string? Benchmark=null,string? Outcome=null,string? Result=null);
public record Wave(string Kind,string Purpose,string[] Checks,string Conclusion);
public record RunAudit(ReadSource[] Sources,ResearchCase[] Cases,Wave[] Waves,string Scope,string Stop,
    string[] Gaps,string? Fallback=null);
public record PriceModel(decimal Bear,decimal Cautious,decimal Base,decimal Bull,decimal CushionPct,decimal Tick);
public record Episode(DateOnly Entry,DateOnly End,decimal Total,decimal Broad,decimal Sector,decimal Drawdown);
public record Study(string Rule,string Broad,string Sector,string Limitations,Episode[] Episodes);

public static class OpportunityAudit
{
    static bool Empty(string? s)=>string.IsNullOrWhiteSpace(s);
    static string Url(string url)=>OpportunityCollector.CleanUrl(url);
    static bool Matches(RunCard c,PriceModel m)
    {
        if(m.Bear<0 || m.Cautious<=0 || m.Bear>m.Cautious || m.Cautious>=m.Base || m.Bull<m.Base ||
           m.Bull>1e15m || m.Tick is <0.00000001m or >1e9m || m.CushionPct is <=0 or >=100)return false;
        decimal Cap(decimal value)=>decimal.Floor(value*(1-m.CushionPct/100)/m.Tick)*m.Tick;
        return c.Low==Cap(m.Cautious) && c.High==Cap(m.Base);
    }
    public static string? Validate(RunInput r,List<OpportunityIntake.CaseRow> memory)
    {
        var full=r.Status=="complete";
        var day=DateOnly.FromDateTime(r.Cutoff.UtcDateTime.AddHours(4));
        var a=r.Audit;
        if(r.Status=="failed")
            return a!=null || r.Checks.Length!=0 || r.Leads.Length!=0?"Use a partial run to preserve evidence. Failed runs have empty arrays and no audit.":null;
        if(a?.Sources==null || a.Cases==null || a.Waves==null || a.Gaps==null ||
           Empty(a.Scope) || Empty(a.Stop) || a.Gaps.Any(Empty) || full && a.Gaps.Length!=0)
            return "Provide scope, evidence, cases, search waves, a stop reason and all material gaps. Gaps require partial status.";
        var ledger=new Dictionary<string,ReadSource>();
        foreach(var s in a.Sources)
        {
            if(s==null || s.Type is not ("document" or "article" or "data") || Empty(s.Title) ||
               Empty(s.Origin) || Empty(s.Finding) || s.Date.Year<1900 || s.Date>day ||
               Url(s.Url)=="" || !ledger.TryAdd(Url(s.Url),s))return "Register each original publication or dataset once with date, origin and finding.";
        }
        bool Registered(Citation c)=>ledger.TryGetValue(Url(c.Url),out var src) && src.Date==c.Date;
        var checks=r.Checks.ToDictionary(x=>x.Key);
        var assigned=new HashSet<string>();
        foreach(var wave in a.Waves)
        {
            if(wave==null || wave.Kind is not ("discovery" or "deepening" or "challenge" or "widening") ||
               Empty(wave.Purpose) || Empty(wave.Conclusion) || wave.Checks is not {Length:>0} ||
               wave.Checks.Any(k=>Empty(k)||!checks.ContainsKey(k)||!assigned.Add(k)))
                return "Each search wave needs a purpose, distinct checks and a conclusion.";
        }
        if(assigned.Count!=checks.Count || checks.Values.Any(c=>c.Source!=null && !Registered(c.Source)))
            return "Map each check to one wave and its source to the read ledger.";
        bool Has(string kind)=>a.Waves.Any(w=>w.Kind==kind);
        if(full && (a.Waves.FirstOrDefault()?.Kind!="discovery" || !Has("challenge") ||
            !r.Cards.Any(c=>c.Call=="Consider buying") && !Has("widening") ||
            !a.Sources.Any(x=>x.Type=="document") || !a.Sources.Any(x=>x.Type=="article") ||
            !a.Sources.Any(x=>x.Type=="data")))
            return "A full run requires discovery and challenge, original documents, industry reporting and data. Widen the search if nothing qualifies.";
        var cases=new Dictionary<string,ResearchCase>();
        var linked=new HashSet<string>();
        var prior=memory.ToDictionary(x=>x.Key);
        foreach(var x in a.Cases)
        {
            if(x==null || Empty(x.Key) || !Regex.IsMatch(x.Key,@"^[A-Z0-9][A-Z0-9.:_-]{0,79}$") ||
               !cases.TryAdd(x.Key,x) || Empty(x.Reason)||Empty(x.Area) ||
               x.Disposition is not ("card" or "defer" or "reject" or "closed") ||
               x.Checks is not {Length:>0} || x.Checks.Any(k=>Empty(k)||!checks.ContainsKey(k)))
                return "Give each case a unique uppercase key, area, disposition, reason and linked checks.";
            linked.UnionWith(x.Checks);
            var open=x.Disposition is "card" or "defer";
            if(open && (x.Due==null || x.Due<=day || Empty(x.Test) || Empty(x.Benchmark)) || !open && x.Due!=null)
                return $"Set a future test and benchmark only on active cases. Check {x.Key}.";
            var last=prior.GetValueOrDefault(x.Key);
            var scored=x.Outcome is "met" or "missed";
            if(scored && (last?.Due==null || last.Due>day || Empty(x.Result) ||
               !x.Checks.Any(k=>checks[k].Source?.Date>=last.Due)))
                return "Score a due forecast only with a dated outcome and supporting observation.";
            if(x.Outcome!=null && !scored && (x.Outcome!="retired" || last?.Due==null || last.Due<=day || Empty(x.Result)))
                return "Only a documented early retirement may replace an unmatured forecast.";
            if(last?.Due<=day && !scored)return $"Leave {x.Key} outstanding in a partial run until it can be scored.";
            if(last?.Due>day && x.Outcome!="retired")
            {
                var priorCase=System.Text.Json.JsonSerializer.Deserialize<ResearchCase>(last.Body,ResearchBook.Json)!;
                if(last.Due!=x.Due || priorCase.Test!=x.Test || priorCase.Benchmark!=x.Benchmark)
                    return "Keep the prior forecast unchanged or explain its early retirement.";
            }
        }
        if(full && a.Cases.Any(x=>x.Disposition=="defer" && memory.Any(m=>m.Key==x.Key && m.Disposition is "legacy" or "card")))
            return "Keep a previously covered security visible as Recheck until it is resolved.";
        if(full && (checks.Values.Any(c=>c.Status=="lead"&&!linked.Contains(c.Key)) ||
            memory.Any(x=>OpportunityIntake.Due(x,day)&&!cases.ContainsKey(x.Key))))
            return "Explain every material lead and address all due or inherited cases.";
        var instruments=new HashSet<string>();
        foreach(var c in r.Cards)
        {
            string key=c.Listing+":"+c.Symbol;
            instruments.Add(key);
            if(!cases.TryGetValue(key,out var item) || item.Disposition!=(c.Call=="Dropped"?"closed":"card") ||
               c.Sources.Any(x=>!Registered(x)) || c.Fit is not ("fits" or "blocked" or "unassessed") || Empty(c.FitReason))
                return $"Link {key} to its case and dated sources. Explain portfolio fit separately.";
            if(c.High!=null && (c.Model==null || !Matches(c,c.Model)) || c.High==null && c.Model!=null ||
                c.Low!=null && c.Price<c.Low && c.Call is not ("Recheck" or "Dropped"))
                return $"Use consistent scenario values and tick-rounded ranges for {key}. Recheck below the range.";
            var study=c.Study;
            if(c.HistoryStatus=="supported" && study==null)return $"Show the historical episodes behind {key}.";
            if(study!=null)
            {
                if(Empty(study.Rule)||Empty(study.Broad)||Empty(study.Sector)||Empty(study.Limitations) ||
                   study.Episodes==null || study.Episodes.Length!=c.Episodes ||
                   study.Episodes.Any(e=>e==null||e.Entry.Year<1900||e.Entry>=e.End||e.End>=day||
                     e.Total< -100||e.Broad< -100||e.Sector< -100||e.Drawdown is >0 or < -100))
                    return $"Check the matched study, dates and returns for {key}.";
                var ordered=study.Episodes.OrderBy(e=>e.Entry).ToArray();
                if(ordered.Zip(ordered.Skip(1)).Any(pair=>pair.First.End>=pair.Second.Entry))
                    return $"Overlapping episodes cannot count separately for {key}.";
            }
            if(c.Call=="Consider buying")
            {
                var refs=c.Sources.Select(s=>ledger[Url(s.Url)]).ToArray();
                if(refs.Select(s=>s.Origin.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count()<2 ||
                   refs.Select(s=>new Uri(s.Url).Host).Distinct().Count()<2 ||
                   !refs.Any(s=>s.Type=="document") || !refs.Any(s=>s.Type=="data" && s.Date>=day.AddDays(-5)) ||
                   !a.Waves.Any(w=>w.Kind=="challenge" && w.Checks.Intersect(item.Checks).Any()))
                    return $"Require independent origins, primary evidence, current data and a linked challenge for {key}.";
            }
        }
        return a.Cases.Any(x=>x.Disposition=="card"&&!instruments.Contains(x.Key))?"A card case is missing its security.":null;
    }
}
