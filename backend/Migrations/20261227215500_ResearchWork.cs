using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Roadmap.Api.Data;
namespace Roadmap.Api.Migrations;

[DbContext(typeof(RoadmapDbContext))]
[Migration("20261227215500_ResearchWork")]
public class ResearchWork : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        CREATE TABLE research_work (
          book uuid NOT NULL REFERENCES portfolios("Id") ON DELETE CASCADE,
          job text NOT NULL, symbol text NOT NULL, stamp timestamptz NOT NULL DEFAULT clock_timestamp(),
          day date NOT NULL, revision text NOT NULL, payload jsonb NOT NULL,
          PRIMARY KEY(book, job, symbol, day, revision)
        );
        CREATE INDEX research_recent ON research_work(book, job, symbol, stamp DESC);
        """);
    protected override void Down(MigrationBuilder m) => m.Sql("DROP TABLE research_work");
}
