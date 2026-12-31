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
        version=3, discoveryPlan=OpportunityRuns.Plan, requiredBuyEvidence=OpportunityRuns.Requirements,
        workflow=new[]{
            "Use the Roadmap Opportunities skill. Get the portfolio snapshotKey from get_research_desk, the previous ID from list_opportunity_runs, and original evidence from get_opportunity_run. Compare with the last verified observation if a run failed.",
            "One intentional run per UUID per portfolio. Retry identical data and ID only. Send previous=null for the first run. Started and cutoff are ISO timestamps including zone. The summary is at most two sentences and 30 words. State the main discovery and what changed. Preserve earlier calls without silently dropping them.",
            "Include all checks with status lead, quiet or blocked. Complete requires every discovery pass and no blocked checks. Supply a gap for partial or failed. Mark exploration outside=true. Failed runs issue no cards. Keep uninvestable leads separately. Retain the ledger, review and forecasts in record. Never include credentials.",
            "One card per listed stock or ETF. Use Consider buying, Watch, Recheck or Dropped. Keep visible name, ticker, call, why, risk and next under 45 words. Nullable price and quoted go together. Never invent prices. Use null bounds without a valuation. A single ceiling omits low.",
            "Show price-implied expectations, historical evidence, stock versus ETF versus waiting, independent objections and reversal condition. HistoryStatus is supported (at least five independent usable episodes), limited, none or blocked. A buy needs a current in-range quote, valuation, two dated sources, separate review, evidence keyed by every requiredBuyEvidence value and independent exception rationale if history is limited or none. Blocked history precludes a buy.",
            "Read the published ID back. These tools never execute trades or modify the ledger."
        },
        run="id, previous?, snapshotKey, started, cutoff, status, summary, gap?, checks[], cards[], leads[string], record?, version=3",
        check="pass, key, finding, status, source (nullable only for blocked), outside",
        card="symbol, listing, name, kind (Stock|ETF), call, currency, price?, quoted?, low?, high?, why, risk, next, thesis, pricing, history, historyStatus, challenge, alternative, invalidation, sources[], valuation?, review?, evidence?, exception?, episodes?",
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
