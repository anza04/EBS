using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ebm.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ClubCommercial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ClubCommercials",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ClubId = table.Column<Guid>(type: "TEXT", nullable: false),
                    TicketPricing = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    MerchandiseLevel = table.Column<int>(type: "INTEGER", nullable: false),
                    HospitalityLevel = table.Column<int>(type: "INTEGER", nullable: false),
                    ArenaExpansions = table.Column<int>(type: "INTEGER", nullable: false),
                    NamingRightsUntil = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    NamingRightsMonthly = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClubCommercials", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ClubCommercials_Clubs_ClubId",
                        column: x => x.ClubId,
                        principalTable: "Clubs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ClubCommercials_ClubId",
                table: "ClubCommercials",
                column: "ClubId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ClubCommercials");
        }
    }
}
