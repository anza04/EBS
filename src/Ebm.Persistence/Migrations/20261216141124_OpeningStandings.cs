using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ebm.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OpeningStandings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "OpeningLost",
                table: "CompetitionParticipants",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "OpeningPointsAgainst",
                table: "CompetitionParticipants",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "OpeningPointsFor",
                table: "CompetitionParticipants",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "OpeningWon",
                table: "CompetitionParticipants",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "OpeningLost",
                table: "CompetitionParticipants");

            migrationBuilder.DropColumn(
                name: "OpeningPointsAgainst",
                table: "CompetitionParticipants");

            migrationBuilder.DropColumn(
                name: "OpeningPointsFor",
                table: "CompetitionParticipants");

            migrationBuilder.DropColumn(
                name: "OpeningWon",
                table: "CompetitionParticipants");
        }
    }
}
