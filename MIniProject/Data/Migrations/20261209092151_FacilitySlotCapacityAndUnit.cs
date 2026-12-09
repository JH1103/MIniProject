using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MIniProject.Data.Migrations
{
    /// <inheritdoc />
    public partial class FacilitySlotCapacityAndUnit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "RequiresUnitSelection",
                table: "Facilities",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "UnitLabel",
                table: "Facilities",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "UnitNumber",
                table: "Bookings",
                type: "int",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Bookings_Facility_Start_Unit_Active",
                table: "Bookings",
                columns: new[] { "FacilityId", "StartUtc", "UnitNumber" },
                unique: true,
                filter: "[Status] <> 3 AND [UnitNumber] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Bookings_Facility_Start_Unit_Active",
                table: "Bookings");

            migrationBuilder.DropColumn(
                name: "RequiresUnitSelection",
                table: "Facilities");

            migrationBuilder.DropColumn(
                name: "UnitLabel",
                table: "Facilities");

            migrationBuilder.DropColumn(
                name: "UnitNumber",
                table: "Bookings");
        }
    }
}
