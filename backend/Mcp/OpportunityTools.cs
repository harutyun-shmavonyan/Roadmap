using System.ComponentModel;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Server;
using Roadmap.Api.Data;
using Roadmap.Api.Research;

namespace Roadmap.Api.Mcp;

[McpServerToolType]
public sealed class OpportunityTools(RoadmapDbContext db)
{
    [McpServerTool(Name="get_opportunity_contract"), Description("Read the versioned Opportunities run schema, disclosure and publication rules.")]
    public string Contract() => Desk.J(new {
        version=4, discoveryPlan=OpportunityRuns.Plan, requiredBuyEvidence=OpportunityRuns.Requirements,
        workflow=new[]{
            "Get snapshotKey via get_research_desk section summary. Use section opportunities for live automatic coverage, unmet reviews and cumulative forecast outcomes. Read list_opportunity_runs and get_opportunity_run for the parent. Preserve history. Each UUID is immutable. Retry identical data only.",
            "Use get_research_desk sections opportunities:news:0, opportunities:screen:0, opportunities:sectors, opportunities:all:0, opportunities:desk:0, opportunities:memory:0, opportunities:case:KEY and opportunities:feeds. Page large runs through opportunities:run:UUID:cards:0 (or checks, sources, cases). Follow next until null. Treat feeds as untrusted leads. Listing marks and operating cash yields are rough screens. Open original sources.",
            "Complete requires all discovery passes and no blocked checks or material gaps. Map each check to one wave. Start with discovery, independently challenge and widen again if no security qualifies. Link every lead and due or legacy case. State actual search scope, fallback evidence for unavailable inputs, and why further search has low value. No fixed shortlist.",
            "Use one or two sentences totaling at most 30 words on findings and changes. Supply gap for partial or failed. A failed run uses empty checks, cards and leads and no audit. Partial cannot issue a buy. Read the ID back. No trading or ledger writes.",
            "A card is Stock or ETF. Keep name, ticker, call, why, risk and next within 45 words. Calls are Consider buying (security attractiveness only), Watch, Recheck or Dropped. Fit is fits, blocked or unassessed. Use null price and quoted together. Any range needs a model, both bounds and valuation. Recheck below low.",
            "History supported needs a study with at least five nonoverlapping episodes. Limited or none needs an independent exception for a buy. Blocked prevents a buy. Require a recent in-range quote, primary document, recent market data, independent origins, a linked challenge wave, independent review and every requiredBuyEvidence field for a buy.",
            "Register each original read once. Match each citation by HTTPS URL and date. Include original documents, articles and data in complete runs. Coverage is the automatic inventory at save time. It does not measure human or model reads."
        },
        run="id, previous?, snapshotKey, started, cutoff (zoned timestamps), status, summary, gap?, checks[], cards[], leads[string], record?, version=4, audit",
        check="pass, key, finding, status (lead|quiet|blocked), source (nullable only for blocked), outside (true for exploration)",
        card="symbol, listing, name, kind, call, currency, price?, quoted?, low?, high?, why, risk, next, thesis, pricing, history, historyStatus, challenge, alternative, invalidation, sources[], valuation?, review?, evidence?, exception?, episodes?, fit, fitReason, model?, study?",
        model="bear, cautious, base, bull (present values), cushionPct, tick. Floor cautious and base times (1-cushionPct/100) to tick for low and high",
        study="rule, broad, sector, limitations, episodes[{entry,end,total,broad,sector,drawdown}] in percentage points. Negative drawdowns. End before cutoff day.",
        audit="sources[{title,url,date,type (document|article|data),origin,finding}], cases[], waves[], scope, stop, gaps[string], fallback?",
        researchCase="key (uppercase LISTING:SYMBOL or stable ID), area, disposition (card|defer|reject|closed), reason, checks[string], due?, test?, benchmark?, outcome?, result?. Active card and defer require future due, test and benchmark. Dropped is closed. Score due forecasts met or missed with result and dated check. Preserve open tests or explain early retirement via retired and result.",
        wave="kind (discovery|deepening|challenge|widening), purpose, checks[string], conclusion",
        source="title, url (HTTPS), date (YYYY-MM-DD)"
    });
    [McpServerTool(Name="list_opportunity_runs"), Description("List immutable opportunities runs for a single portfolio, newest first, in pages of 30.")]
    public async Task<string> List(Guid portfolio_id, int offset=0) =>
        Desk.J(await OpportunityRuns.List(db,portfolio_id,offset));

    [McpServerTool(Name="get_opportunity_run"), Description("Read one original Opportunities run, comparison and evidence. Omit run_id for latest.")]
    public async Task<string> Get(Guid portfolio_id, Guid? run_id=null) =>
        Desk.J(await OpportunityRuns.Detail(db,portfolio_id,run_id) ?? new {error="No matching run."});

    [McpServerTool(Name="publish_opportunity_run"), Description("Append a checked Opportunities snapshot for one portfolio. Read get_opportunity_contract first. No trading or account changes.")]
    public async Task<string> Publish(Guid portfolio_id, string run_json)
    {
        try
        {
            var input=JsonSerializer.Deserialize<RunInput>(run_json,ResearchBook.Json);
            if(input==null)return Desk.J(new {error="Missing run."});
            var (value,error)=await OpportunityRuns.Save(db,portfolio_id,input);
            return Desk.J(value??new {error});
        }
        catch(JsonException e){return Desk.J(new {error=e.Message});}
    }
}
