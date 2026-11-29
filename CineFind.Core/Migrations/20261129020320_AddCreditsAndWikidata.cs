using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CineFind.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddCreditsAndWikidata : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string[]>(
                name: "Directors",
                table: "Films",
                type: "text[]",
                nullable: false,
                defaultValue: new string[0]);

            migrationBuilder.AddColumn<string[]>(
                name: "LeadCast",
                table: "Films",
                type: "text[]",
                nullable: false,
                defaultValue: new string[0]);

            migrationBuilder.AddColumn<string>(
                name: "OriginalTitle",
                table: "Films",
                type: "text",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "WikidataId",
                table: "Films",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Directors",
                table: "Films");

            migrationBuilder.DropColumn(
                name: "LeadCast",
                table: "Films");

            migrationBuilder.DropColumn(
                name: "OriginalTitle",
                table: "Films");

            migrationBuilder.DropColumn(
                name: "WikidataId",
                table: "Films");
        }
    }
}
