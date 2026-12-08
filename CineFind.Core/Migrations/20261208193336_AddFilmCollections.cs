using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CineFind.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddFilmCollections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string[]>(
                name: "Collections",
                table: "Films",
                type: "text[]",
                nullable: false,
                defaultValue: new string[0]);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Collections",
                table: "Films");
        }
    }
}
