using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CineFind.Core.Migrations
{
    /// <inheritdoc />
    public partial class AddFilmArticles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "FilmArticles",
                columns: table => new
                {
                    FilmId = table.Column<int>(type: "integer", nullable: false),
                    SourceTitle = table.Column<string>(type: "text", nullable: false),
                    Text = table.Column<string>(type: "text", nullable: false),
                    FetchedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FilmArticles", x => x.FilmId);
                    table.ForeignKey(
                        name: "FK_FilmArticles_Films_FilmId",
                        column: x => x.FilmId,
                        principalTable: "Films",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FilmArticles");
        }
    }
}
