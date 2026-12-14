using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MyExpenses.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddCardPaymentTransfers : Migration
    {
        /// <summary>新增匯款卡片、截止月、勾選合計與差額，並建立期款唯一且限制刪除的匯款關聯表。</summary>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CardId",
                table: "Withdrawals",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Difference",
                table: "Withdrawals",
                type: "decimal(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DueMonth",
                table: "Withdrawals",
                type: "TEXT",
                maxLength: 7,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "SelectedTotal",
                table: "Withdrawals",
                type: "decimal(18,2)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "WithdrawalPayments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    WithdrawalId = table.Column<int>(type: "INTEGER", nullable: false),
                    InstallmentPaymentId = table.Column<int>(type: "INTEGER", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WithdrawalPayments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WithdrawalPayments_InstallmentPayments_InstallmentPaymentId",
                        column: x => x.InstallmentPaymentId,
                        principalTable: "InstallmentPayments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WithdrawalPayments_Withdrawals_WithdrawalId",
                        column: x => x.WithdrawalId,
                        principalTable: "Withdrawals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Withdrawals_CardId",
                table: "Withdrawals",
                column: "CardId");

            migrationBuilder.CreateIndex(
                name: "IX_WithdrawalPayments_InstallmentPaymentId",
                table: "WithdrawalPayments",
                column: "InstallmentPaymentId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WithdrawalPayments_WithdrawalId",
                table: "WithdrawalPayments",
                column: "WithdrawalId");

            migrationBuilder.AddForeignKey(
                name: "FK_Withdrawals_CreditCards_CardId",
                table: "Withdrawals",
                column: "CardId",
                principalTable: "CreditCards",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <summary>移除匯款關聯與匯款欄位；僅供已驗證無匯款資料時回復使用。</summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Withdrawals_CreditCards_CardId",
                table: "Withdrawals");

            migrationBuilder.DropTable(
                name: "WithdrawalPayments");

            migrationBuilder.DropIndex(
                name: "IX_Withdrawals_CardId",
                table: "Withdrawals");

            migrationBuilder.DropColumn(
                name: "CardId",
                table: "Withdrawals");

            migrationBuilder.DropColumn(
                name: "Difference",
                table: "Withdrawals");

            migrationBuilder.DropColumn(
                name: "DueMonth",
                table: "Withdrawals");

            migrationBuilder.DropColumn(
                name: "SelectedTotal",
                table: "Withdrawals");
        }
    }
}
