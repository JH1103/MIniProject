using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MIniProject.Data.Migrations
{
    /// <summary>
    /// Drops feature tables Announcements, VisitorPasses, and BookingGuests (and FKs).
    /// Also drops CheckInRecords, which only existed as guest check-ins keyed to VisitorPasses.
    /// ASP.NET Identity tables (AspNet*) are intentionally unchanged.
    /// Safe to run on EnsureCreated databases that may already lack these tables.
    /// </summary>
    public partial class DropAnnouncementsVisitorPassesBookingGuests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                IF OBJECT_ID(N'[CheckInRecords]', N'U') IS NOT NULL
                    DROP TABLE [CheckInRecords];

                IF OBJECT_ID(N'[VisitorPasses]', N'U') IS NOT NULL
                    DROP TABLE [VisitorPasses];

                IF OBJECT_ID(N'[BookingGuests]', N'U') IS NOT NULL
                    DROP TABLE [BookingGuests];

                IF OBJECT_ID(N'[Announcements]', N'U') IS NOT NULL
                    DROP TABLE [Announcements];
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Announcements",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Title = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    Body = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                    PublishedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    IsPublished = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Announcements", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "BookingGuests",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    BookingId = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    GuestId = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BookingGuests", x => x.Id);
                    table.ForeignKey(
                        name: "FK_BookingGuests_Bookings_BookingId",
                        column: x => x.BookingId,
                        principalTable: "Bookings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_BookingGuests_Guests_GuestId",
                        column: x => x.GuestId,
                        principalTable: "Guests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "VisitorPasses",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    GuestId = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    BookingId = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: true),
                    PassCode = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ValidFrom = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ValidTo = table.Column<DateTime>(type: "datetime2", nullable: false),
                    IsRevoked = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VisitorPasses", x => x.Id);
                    table.ForeignKey(
                        name: "FK_VisitorPasses_Bookings_BookingId",
                        column: x => x.BookingId,
                        principalTable: "Bookings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_VisitorPasses_Guests_GuestId",
                        column: x => x.GuestId,
                        principalTable: "Guests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CheckInRecords",
                columns: table => new
                {
                    Id = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    VisitorPassId = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    CheckedInAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CheckedOutAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    CheckedInByUserId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    CheckedInByName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    CheckedOutByUserId = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    CheckedOutByName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CheckInRecords", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CheckInRecords_VisitorPasses_VisitorPassId",
                        column: x => x.VisitorPassId,
                        principalTable: "VisitorPasses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_BookingGuests_BookingId",
                table: "BookingGuests",
                column: "BookingId");

            migrationBuilder.CreateIndex(
                name: "IX_BookingGuests_GuestId",
                table: "BookingGuests",
                column: "GuestId");

            migrationBuilder.CreateIndex(
                name: "IX_CheckInRecords_VisitorPassId",
                table: "CheckInRecords",
                column: "VisitorPassId");

            migrationBuilder.CreateIndex(
                name: "IX_VisitorPasses_BookingId",
                table: "VisitorPasses",
                column: "BookingId");

            migrationBuilder.CreateIndex(
                name: "IX_VisitorPasses_GuestId",
                table: "VisitorPasses",
                column: "GuestId");

            migrationBuilder.CreateIndex(
                name: "IX_VisitorPasses_PassCode",
                table: "VisitorPasses",
                column: "PassCode",
                unique: true);
        }
    }
}
