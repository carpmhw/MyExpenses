using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MyExpenses.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddWithdrawalBalanceSync : Migration
    {
        /// <summary>新增提款類型、同步旗標與扣帳幣別；既有列預設為未同步 ATM，不追溯調整任何帳戶餘額。</summary>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AppliedCurrencyCode",
                table: "Withdrawals",
                type: "TEXT",
                maxLength: 3,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "BalanceApplied",
                table: "Withdrawals",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "Withdrawals",
                type: "TEXT",
                maxLength: 20,
                nullable: false,
                defaultValue: "Atm");

            migrationBuilder.AddColumn<int>(
                name: "WithdrawalId",
                table: "IdempotencyRecords",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Withdrawals_Kind_Date",
                table: "Withdrawals",
                columns: new[] { "Kind", "Date" });
        }

        /// <summary>移除本次新增的提款同步欄位與提款回執識別。</summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Withdrawals_Kind_Date",
                table: "Withdrawals");

            migrationBuilder.DropColumn(
                name: "AppliedCurrencyCode",
                table: "Withdrawals");

            migrationBuilder.DropColumn(
                name: "BalanceApplied",
                table: "Withdrawals");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "Withdrawals");

            migrationBuilder.DropColumn(
                name: "WithdrawalId",
                table: "IdempotencyRecords");
        }
    }
}
