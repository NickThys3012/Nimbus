using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Nimbus.Infrastructure.Persistence.EntityFramework.Migrations
{
    /// <summary>
    ///     Issue #60: snapshots the OFP per-passenger equipment weight onto each flight (snapshot, not join; see
    ///     docs/architecture.md).
    /// </summary>
    public partial class FlightOfpEquipmentWeightSnapshot : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "OfpEquipmentWeightPerPassengerKg",
                table: "FlightPreparations",
                type: "decimal(5,2)",
                precision: 5,
                scale: 2,
                nullable: false,
                defaultValue: 7m);

            // Existing flights get the value their owner has in effect now (issue #60): the owner's own OFP setting,
            // else the built-in 7 kg default (OfpSettingsDefaults). Matched per owner, never across users. From here
            // on the value is snapshotted when a flight is created.
            migrationBuilder.Sql("""
                UPDATE f
                SET f.OfpEquipmentWeightPerPassengerKg = s.EquipmentWeightPerPassengerKg
                FROM FlightPreparations f
                INNER JOIN OfpSettings s ON s.OwnerId = f.OwnerId;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "OfpEquipmentWeightPerPassengerKg",
                table: "FlightPreparations");
        }
    }
}
