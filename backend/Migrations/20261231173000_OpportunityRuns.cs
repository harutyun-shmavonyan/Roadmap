using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Roadmap.Api.Data;

namespace Roadmap.Api.Migrations;

[DbContext(typeof(RoadmapDbContext))]
[Migration("20261231173000_OpportunityRuns")]
public class OpportunityRuns : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        CREATE TABLE opportunity_runs (
            book uuid NOT NULL REFERENCES portfolios("Id") ON DELETE CASCADE,
            id uuid NOT NULL,
            published timestamptz NOT NULL DEFAULT clock_timestamp(),
            cutoff timestamptz NOT NULL,
            status text NOT NULL CHECK (status IN ('complete', 'partial', 'failed')),
            summary text NOT NULL,
            payload jsonb NOT NULL,
            comparison jsonb NOT NULL,
            PRIMARY KEY (book, id)
        );
        CREATE INDEX opportunity_recent ON opportunity_runs (book, published DESC, id DESC);
        """);

    protected override void Down(MigrationBuilder m) => m.Sql("DROP TABLE opportunity_runs");
}
