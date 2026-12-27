using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Roadmap.Api.Migrations
{
    /// <inheritdoc />
    public partial class InvestmentResearch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "investment_briefs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PortfolioId = table.Column<Guid>(type: "uuid", nullable: false),
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    Published = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RunKey = table.Column<string>(type: "text", nullable: false),
                    Headline = table.Column<string>(type: "text", nullable: false),
                    Report = table.Column<string>(type: "jsonb", nullable: false),
                    Snapshot = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_investment_briefs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_investment_briefs_portfolios_PortfolioId",
                        column: x => x.PortfolioId,
                        principalTable: "portfolios",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "research_decisions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BriefId = table.Column<Guid>(type: "uuid", nullable: false),
                    Created = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Symbol = table.Column<string>(type: "text", nullable: false),
                    Choice = table.Column<string>(type: "text", nullable: false),
                    Note = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_research_decisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_research_decisions_investment_briefs_BriefId",
                        column: x => x.BriefId,
                        principalTable: "investment_briefs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_investment_briefs_PortfolioId_Published",
                table: "investment_briefs",
                columns: new[] { "PortfolioId", "Published" });

            migrationBuilder.CreateIndex(
                name: "IX_investment_briefs_PortfolioId_RunKey",
                table: "investment_briefs",
                columns: new[] { "PortfolioId", "RunKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_research_decisions_BriefId_Symbol_Created",
                table: "research_decisions",
                columns: new[] { "BriefId", "Symbol", "Created" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "research_decisions");

            migrationBuilder.DropTable(
                name: "investment_briefs");
        }
    }
}
