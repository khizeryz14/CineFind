using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CineFind.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddFranchise : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "FranchiseId",
                table: "Films",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FranchiseName",
                table: "Films",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FranchiseId",
                table: "Films");

            migrationBuilder.DropColumn(
                name: "FranchiseName",
                table: "Films");
        }
    }
}
