using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MyExpenses.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddPeriodSummaryReports : Migration
    {
        /// <summary>新增期間總結的三張獨立資料表，不修改既有資料表。</summary>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PeriodSummaryGenerationAttempts",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PeriodType = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    Year = table.Column<int>(type: "INTEGER", nullable: false),
                    Month = table.Column<int>(type: "INTEGER", nullable: true),
                    AttemptedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ResultCode = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PeriodSummaryGenerationAttempts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PeriodSummaryReports",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    PeriodType = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    Year = table.Column<int>(type: "INTEGER", nullable: false),
                    Month = table.Column<int>(type: "INTEGER", nullable: true),
                    GeneratedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    IsBackfilled = table.Column<bool>(type: "INTEGER", nullable: false),
                    ReadAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    MonthEndSnapshotId = table.Column<int>(type: "INTEGER", nullable: true),
                    SchemaVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    ContentJson = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PeriodSummaryReports", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PeriodSummaryReports_SnapshotBatches_MonthEndSnapshotId",
                        column: x => x.MonthEndSnapshotId,
                        principalTable: "SnapshotBatches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "PeriodSummarySettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    StartYear = table.Column<int>(type: "INTEGER", nullable: false),
                    StartMonth = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PeriodSummarySettings", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PeriodSummaryGenerationAttempts_AttemptedAtUtc",
                table: "PeriodSummaryGenerationAttempts",
                column: "AttemptedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_PeriodSummaryGenerationAttempts_PeriodType_Year_Month_AttemptedAtUtc",
                table: "PeriodSummaryGenerationAttempts",
                columns: new[] { "PeriodType", "Year", "Month", "AttemptedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_PeriodSummaryReports_MonthEndSnapshotId",
                table: "PeriodSummaryReports",
                column: "MonthEndSnapshotId");

            migrationBuilder.CreateIndex(
                name: "IX_PeriodSummaryReports_PeriodType_Year",
                table: "PeriodSummaryReports",
                columns: new[] { "PeriodType", "Year" },
                unique: true,
                filter: "Month IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PeriodSummaryReports_PeriodType_Year_Month",
                table: "PeriodSummaryReports",
                columns: new[] { "PeriodType", "Year", "Month" },
                unique: true);
        }

        /// <summary>只移除本次新增的資料表，已保存的報告會隨之捨棄。</summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PeriodSummaryGenerationAttempts");

            migrationBuilder.DropTable(
                name: "PeriodSummaryReports");

            migrationBuilder.DropTable(
                name: "PeriodSummarySettings");
        }
    }
}
