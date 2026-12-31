using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Roadmap.Api.Data;

namespace Roadmap.Api.Migrations;

[DbContext(typeof(RoadmapDbContext))]
[Migration("20261231190000_OpportunityResearch")]
public class OpportunityResearch : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
        ALTER TABLE opportunity_runs ADD COLUMN coverage jsonb;
        CREATE TABLE opportunity_feeds (
            name text PRIMARY KEY, checked timestamptz NOT NULL, success timestamptz,
            newest timestamptz, received integer NOT NULL DEFAULT 0, error text
        );
        CREATE TABLE opportunity_news (
            link text PRIMARY KEY, feed text NOT NULL, sector text NOT NULL, title text NOT NULL,
            published timestamptz NOT NULL, first_seen timestamptz NOT NULL DEFAULT now(), tag text NOT NULL
        );
        CREATE INDEX opportunity_news_date ON opportunity_news (published DESC);
        CREATE TABLE opportunity_universe (
            fund text NOT NULL, week date NOT NULL, asof date NOT NULL,
            captured timestamptz NOT NULL DEFAULT now(), items jsonb NOT NULL,
            PRIMARY KEY (fund, week)
        );
        CREATE TABLE opportunity_cases (
            book uuid NOT NULL, run uuid NOT NULL, key text NOT NULL, area text NOT NULL,
            disposition text NOT NULL, due date, body jsonb NOT NULL,
            PRIMARY KEY (book, run, key),
            FOREIGN KEY (book, run) REFERENCES opportunity_runs(book,id) ON DELETE CASCADE
        );
        INSERT INTO opportunity_cases(book,run,key,area,disposition,due,body)
        SELECT book,id,concat(c->>'listing',':',c->>'symbol'),'Prior research',
          CASE WHEN c->>'call'='Dropped' THEN 'closed' ELSE 'legacy' END,NULL,
          jsonb_build_object('reason',c->>'why','test',c->>'next','call',c->>'call')
        FROM opportunity_runs CROSS JOIN LATERAL jsonb_array_elements(payload->'cards') c;
        CREATE INDEX opportunity_cases_key ON opportunity_cases(book,key);
        """);
    protected override void Down(MigrationBuilder m) => m.Sql("""
        ALTER TABLE opportunity_runs DROP COLUMN coverage;
        DROP TABLE opportunity_cases, opportunity_universe, opportunity_news, opportunity_feeds;
        """);
}
