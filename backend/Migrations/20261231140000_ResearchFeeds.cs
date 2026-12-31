using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Roadmap.Api.Data;

namespace Roadmap.Api.Migrations;

[DbContext(typeof(RoadmapDbContext))]
[Migration("20261231140000_ResearchFeeds")]
public class ResearchFeeds : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        CREATE TABLE research_feeds (
            feed text PRIMARY KEY, checked_at timestamptz NOT NULL,
            fetched timestamptz, payload text, failure text
        );
        """);
    protected override void Down(MigrationBuilder m) => m.Sql("DROP TABLE research_feeds");
}
