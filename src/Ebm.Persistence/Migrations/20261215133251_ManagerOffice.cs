using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ebm.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ManagerOffice : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AcademyLevel",
                table: "Careers",
                type: "TEXT",
                maxLength: 16,
                nullable: false,
                defaultValue: "Standard");

            migrationBuilder.AddColumn<int>(
                name: "BoardConfidence",
                table: "Careers",
                type: "INTEGER",
                nullable: false,
                defaultValue: 60);

            migrationBuilder.AddColumn<bool>(
                name: "IsSacked",
                table: "Careers",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateOnly>(
                name: "JoinedClubOn",
                table: "Careers",
                type: "TEXT",
                nullable: false,
                defaultValue: new DateOnly(1, 1, 1));

            migrationBuilder.AddColumn<int>(
                name: "ManagerReputation",
                table: "Careers",
                type: "INTEGER",
                nullable: false,
                defaultValue: 40);

            // Careers stored before the office: the manager joined his club when the career started.
            migrationBuilder.Sql("UPDATE Careers SET JoinedClubOn = StartDate;");

            migrationBuilder.CreateTable(
                name: "JobOffers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ClubId = table.Column<Guid>(type: "TEXT", nullable: false),
                    OfferedOn = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    ExpiresOn = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JobOffers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Mentorships",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ClubId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProtegeId = table.Column<Guid>(type: "TEXT", nullable: false),
                    MentorId = table.Column<Guid>(type: "TEXT", nullable: false),
                    StartDate = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    EndDate = table.Column<DateOnly>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Mentorships", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PlayerTalks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    PlayerId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ClubId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    MoraleChange = table.Column<int>(type: "INTEGER", nullable: false),
                    PromisedMinutes = table.Column<int>(type: "INTEGER", nullable: true),
                    DueOn = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    Promise = table.Column<string>(type: "TEXT", maxLength: 16, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlayerTalks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "PressAnswers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    FixtureId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Moment = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Date = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    Topic = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    Tone = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PressAnswers", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_JobOffers_OfferedOn",
                table: "JobOffers",
                column: "OfferedOn");

            migrationBuilder.CreateIndex(
                name: "IX_Mentorships_ClubId",
                table: "Mentorships",
                column: "ClubId");

            migrationBuilder.CreateIndex(
                name: "IX_Mentorships_ProtegeId",
                table: "Mentorships",
                column: "ProtegeId");

            migrationBuilder.CreateIndex(
                name: "IX_PlayerTalks_DueOn",
                table: "PlayerTalks",
                column: "DueOn");

            migrationBuilder.CreateIndex(
                name: "IX_PlayerTalks_PlayerId_Date",
                table: "PlayerTalks",
                columns: new[] { "PlayerId", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_PressAnswers_FixtureId",
                table: "PressAnswers",
                column: "FixtureId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "JobOffers");

            migrationBuilder.DropTable(
                name: "Mentorships");

            migrationBuilder.DropTable(
                name: "PlayerTalks");

            migrationBuilder.DropTable(
                name: "PressAnswers");

            migrationBuilder.DropColumn(
                name: "AcademyLevel",
                table: "Careers");

            migrationBuilder.DropColumn(
                name: "BoardConfidence",
                table: "Careers");

            migrationBuilder.DropColumn(
                name: "IsSacked",
                table: "Careers");

            migrationBuilder.DropColumn(
                name: "JoinedClubOn",
                table: "Careers");

            migrationBuilder.DropColumn(
                name: "ManagerReputation",
                table: "Careers");
        }
    }
}
