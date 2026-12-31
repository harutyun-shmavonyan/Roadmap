using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using Roadmap.Api.Data;
using Roadmap.Api.Investing;
using Roadmap.Api.Research;

namespace Roadmap.Api.Mcp;

[McpServerToolType]
public sealed class ResearchDeskTools(RoadmapDbContext db, PolygonClient prices, MarketDataSettings settings)
{
    [McpServerTool(Name="get_desk_contract"),Description("Read the private research workflow and typed JSON examples. Replace every placeholder with independently checked evidence.")]
    public string Contract() => Desk.J(new {
        jobs=Desk.Jobs, instructions=new[]{
            "For current book day and snapshotKey call get_research_desk with section summary. Record one or more items per job. Use a unique revision (letters, digits, - or _) and retry identical data only. The most recent entry per job and symbol drives coverage.",
            "For news, monitor, risk, industry, audit, allocation and quarterly use BOOK. Attach affected tickers to news, quarterly or monitor only for material changes requiring all three desks to refresh. Risk, monitor, quarterly, allocation and audit may cite internal numbers without a URL. No portfolio details in public searches.",
            "For discovery use BOOK for counts and actual universe plus one item per researched security with status shortlist or excluded. returns uses separate ticker entries with currency, price, priceDate, unit=YYYY-MM-DD start of verified coverage and distributions={ex-date:split-adjusted dividend per share}. Use {} only for verified zero. Omit unverified dividends.",
            "For fundamentals, valuation and challenge use ticker. Each needs a finding (40+ characters), distinct risk and test (16+ each), and dated URLs. For fundamentals give quantified evidence plus quality, capital (30+ each), catalyst and two distinct sources. For challenge set reviewer=separate only for a genuinely separate analyst pass, otherwise self.",
            "For valuation include currency, confidence low/medium/high, unit, method earnings/sales/assets/cashflow/scenario/dcf, three drivers times three multipliers (bear/base/bull), rationale in finding, price-implied expectations in test. For dcf provide dcf object from get_investment_contract with matching base. For fund use method fund, expense % and constituents as percentage weights. External ideas need price and priceDate. Block missing evidence with status blocked, specific finding, risk and test, sources [] allowed.",
            "Buy/add require entry = {low, high, rationale} in quote currency. For watch it is optional with a verified valuation. Omit legacy validThrough. 0 < low < high < base, high > bear, max 4 decimal places. Buy/add require the dated quote inside the band. Explain both bounds in 40–2000 characters using evidence, expected return, downside and what a lower price would require rechecking. No arbitrary discounts or invented bands. If unverified or outside, use review for holdings or watch for candidates. A watch band is conditional only. The app sizes whole shares from available cash and user limits. Do not assume funding or execute.",
            "Review openIdeas from the desk summary for this portfolio, including ideas omitted by recent reports. For each buy/watch supply closeWhen (16–1000 characters), a specific observable condition that invalidates this thesis. Use optional closeOn (future YYYY-MM-DD, first day hidden in Yerevan) only for a genuine time-limited thesis. Never assign a daily deadline. An omitted idea stays open. Reaching a watch range triggers reassessment only.",
            "When a review verifies the closing condition, include closedIdeas at report top level, each with symbol, reason (16–2000 characters) and nonempty dated HTTPS sources in citation format. Omit that symbol from decisions/calls. A fresh call replaces the same symbol, including when acquired. Missing evidence or omission from a screen alone is never a reason to close.",
            "Committee covers every position exactly once. Missing or stale cases only review/watch. Use high, normal or low priority. Valid actions per get_investment_contract. Each trade requires independent challenge, detailed rationale, fresh evidence, comparison and funding. No trade execution. Verify published ID via get_investment_history."
        },
        entryExample=new EntryBand(51,56,"Replace with the evidence and reasoning supporting both boundaries."),
        submission=new Submission("snapshotKey",Desk.Day,"fundamentals","v1",[new Note("SYMBOL","Evidence","Downside","Falsifier",[new Citation("Release","https://example.org",Desk.Day)])]),
        committee=new Resolution("snapshotKey",Desk.Day,"v1","Headline","Summary","Macro","Risk",[],[new Citation("Release","https://example.org",Desk.Day)],[new Verdict("SYMBOL","review","normal","Explain the recommendation","Capital alternative","Time frame")])
    });
    [McpServerTool(Name="get_research_desk"),Description("Portfolio coverage, due work, source trail and most recent committee. section summary, a ticker or job, opportunities for live discovery, omit for all.")]
    public async Task<string> State(Guid portfolio_id,string? section=null) =>
        Desk.J(section?.Split(':')[0]=="opportunities" ? await OpportunityIntake.Section(db,portfolio_id,section)
            : await Desk.State(db,portfolio_id,section));
    [McpServerTool(Name="get_book_analysis"),Description("All eligible pairs, fund sources and coverage, direct plus ETF exposure by ticker (top 25, direct stocks and overlaps, full=true for all), same-base combined holdings and paper outcomes. Data quality varies.")]
    public async Task<string> Metrics(Guid portfolio_id,bool full=false) => Desk.J(await BookAnalysis.Calculate(db,portfolio_id,full));
    [McpServerTool(Name="submit_research_work"),Description("Append one job batch to the private research queue. Use get_desk_contract. No positions or prices are changed.")]
    public async Task<string> Write(Guid portfolio_id,string work_json)
    {
        if(work_json.Length>300000)return Desk.J(new {error="Split large batches"});
        try{return Desk.J(await Desk.Save(db,portfolio_id,JsonSerializer.Deserialize<Submission>(work_json,ResearchBook.Json)!));}
        catch(JsonException ex){return Desk.J(new{error=ex.Message});}
    }
    [McpServerTool(Name="publish_committee_review"),Description("Publish a checked immutable report from current research and committee decisions. Never trades.")]
    public async Task<string> Publish(Guid portfolio_id,string review_json)
    {
        try{return Desk.J(await Desk.Decide(db,portfolio_id,JsonSerializer.Deserialize<Resolution>(review_json,ResearchBook.Json)!));}
        catch(JsonException ex){return Desk.J(new{error=ex.Message});}
    }
    [McpServerTool(Name="get_market_candidates"),Description("Screen the latest US grouped closes relative to roughly 28 days ago. Without Polygon, screen public SEC year-over-year filings for growth and margin inflections or show separate S&P annual fundamentals and local price coverage. Include specific symbols as comma-separated tickers. No storage or orders.")]
    public async Task<string> Screen(string symbols="",int limit=12)
    {
        using var timer=new CancellationTokenSource(TimeSpan.FromSeconds(70));
        if(!settings.HasPolygon) return await CompanyScreen.Run(db,settings,symbols,Math.Clamp(limit,1,50),timer.Token);
        async Task<(DateOnly,Dictionary<string,decimal>)> Last(DateOnly date)
        {
            for(var i=0;i<7;i++,date=date.AddDays(-1))
            {
                if(date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)continue;
                var data=await prices.GroupedDailyAsync(date,true,timer.Token);
                if(data.Count>0)return(date,data);
            }
            throw new InvalidOperationException();
        }
        try{
            var (day,now)=await Last(Desk.Day.AddDays(-1));
            var (start,old)=await Last(day.AddDays(-28));
            var matches=now.Where(p=>p.Value>0 && old.GetValueOrDefault(p.Key)>0)
                .Select(p=>new{symbol=p.Key,close=p.Value,prior=old[p.Key],change=Math.Round((p.Value/old[p.Key]-1)*100,2)}).ToArray();
            var selected=matches.Where(x=>x.close>=5 && x.prior>=5 && x.symbol.Length<=5 &&
                x.symbol.All(char.IsAsciiLetterUpper) && Math.Abs(x.change)<=80).OrderBy(x=>x.change).ToList();
            var names=symbols.ToUpperInvariant().Split(',',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries).Take(80).ToArray();
            int n=Math.Clamp(limit,1,50);
            return Desk.J(new {day,start,universe=now.Count,matched=matches.Length,eligible=selected.Count,
                losers=selected.Take(n),leaders=selected.TakeLast(n).Reverse(),
                rotation=selected.OrderBy(x=>x.symbol,StringComparer.Ordinal).Where((x,i)=>i%Math.Max(1,selected.Count/n)==day.DayNumber%Math.Max(1,selected.Count/n)).Take(n),
                requested=matches.Where(x=>names.Contains(x.symbol)),missing=names.Except(matches.Select(x=>x.symbol)),
                caveat="US grouped closes, including funds. Check type, liquidity, financials, splits and news independently."});
        }catch(Exception ex) when(ex is not OutOfMemoryException){return Desk.J(new{error="US grouped closes unavailable. Record discovery gap and retry.",reason=ex.GetType().Name});}
    }
}
