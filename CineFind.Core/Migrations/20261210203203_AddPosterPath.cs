using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CineFind.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddPosterPath : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PosterPath",
                table: "Films",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PosterPath",
                table: "Films");
        }
    }
}
