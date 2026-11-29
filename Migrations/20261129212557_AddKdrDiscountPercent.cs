using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Agroskalka.Migrations
{
    /// <inheritdoc />
    public partial class AddKdrDiscountPercent : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "kdr_discount_percent",
                table: "tariffs",
                type: "integer",
                nullable: false,
                defaultValue: 5);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "kdr_discount_percent",
                table: "tariffs");
        }
    }
}
