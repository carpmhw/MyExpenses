using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MyExpenses.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddInstallmentCategory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CategoryId",
                table: "Installments",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Installments_CategoryId",
                table: "Installments",
                column: "CategoryId");

            migrationBuilder.AddForeignKey(
                name: "FK_Installments_Categories_CategoryId",
                table: "Installments",
                column: "CategoryId",
                principalTable: "Categories",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Installments_Categories_CategoryId",
                table: "Installments");

            migrationBuilder.DropIndex(
                name: "IX_Installments_CategoryId",
                table: "Installments");

            migrationBuilder.DropColumn(
                name: "CategoryId",
                table: "Installments");
        }
    }
}
