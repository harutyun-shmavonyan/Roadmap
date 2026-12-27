using Microsoft.EntityFrameworkCore;
using Roadmap.Api.Data;
using Roadmap.Api.Entities;
using Roadmap.Api.Research;

namespace Roadmap.Api.Endpoints;

public static class ResearchEndpoints
{
    public static void MapResearchEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/research/{portfolio:guid}").RequireAuthorization().WithTags("Investment research");
        group.MapGet("/", async (Guid portfolio, RoadmapDbContext db, int skip = 0) =>
        {
            if (!await db.Portfolios.AnyAsync(p => p.Id == portfolio)) return Results.NotFound();
            var active = await db.InvestmentBriefs.AnyAsync(b=>b.PortfolioId==portfolio&&b.RunKey.StartsWith("desk-"));
            var history = await db.InvestmentBriefs.AsNoTracking().Where(x => x.PortfolioId == portfolio && (!active || x.RunKey.StartsWith("desk-")))
                .OrderByDescending(x => x.Published).ThenBy(x => x.Id).Skip(Math.Max(0,skip)).Take(50)
                .Select(x => new { x.Id, x.Published, x.Day, x.Headline }).ToListAsync();
            var events = await (from d in db.ResearchDecisions.AsNoTracking() join b in db.InvestmentBriefs on d.BriefId equals b.Id
                where b.PortfolioId == portfolio orderby d.Created descending select d).Take(500).ToListAsync();
            return Results.Ok(new { history, events });
        });
        group.MapGet("/desk", async (Guid portfolio,RoadmapDbContext db) =>
            Results.Ok(await Desk.State(db,portfolio)));
        group.MapGet("/analysis", async (Guid portfolio,RoadmapDbContext db) =>
            Results.Ok(await BookAnalysis.Calculate(db,portfolio)));
        group.MapGet("/metrics", async (Guid portfolio, RoadmapDbContext db) =>
            Results.Ok(await ResearchMetrics.Calculate(db, portfolio)));
        group.MapGet("/{id:guid}", async (Guid portfolio, Guid id, RoadmapDbContext db) =>
        {
            var b = await db.InvestmentBriefs.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id && r.PortfolioId == portfolio);
            if (b == null) return Results.NotFound();
            var decisions = await db.ResearchDecisions.AsNoTracking().Where(d => d.BriefId == id).OrderByDescending(d => d.Created).ToListAsync();
            return Results.Ok(new { brief = ResearchBook.Detail(b), decisions });
        });
        group.MapPost("/{id:guid}/decision/{symbol}", async (Guid portfolio, Guid id, string symbol, Feedback data, RoadmapDbContext db) =>
        {
            var b = await db.InvestmentBriefs.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id && r.PortfolioId == portfolio);
            if (b == null || !ResearchBook.Parse(b.Report).Calls.Any(x => x.Symbol == symbol)) return Results.NotFound();
            if (data.Choice is not ("accept" or "reject" or "watch" or "reassess") || data.Note?.Length > 2000)
                return Results.BadRequest(new { error = "Invalid choice or note." });
            var item = new ResearchDecision { BriefId = id, Symbol = symbol, Choice = data.Choice, Note = data.Note?.Trim() ?? "" };
            db.ResearchDecisions.Add(item);
            await db.SaveChangesAsync();
            return Results.Ok(item);
        });
    }
}

