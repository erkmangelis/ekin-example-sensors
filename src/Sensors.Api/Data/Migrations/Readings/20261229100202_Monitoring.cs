using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sensors.Api.Data.Migrations.Readings
{
    /// <inheritdoc />
    public partial class Monitoring : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Hand-written: the generated sample table held one value per free-text sensor id. Readings now
            // belong to a device and a metric. Nothing was deployed with the old shape, so it is replaced
            // rather than migrated; a deployed app would copy the rows across instead.
            migrationBuilder.DropTable(name: "Readings");

            migrationBuilder.CreateTable(
                name: "Readings",
                columns: table => new
                {
                    DeviceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Metric = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Time = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Value = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Readings", x => new { x.DeviceId, x.Metric, x.Time });
                });

            migrationBuilder.CreateTable(
                name: "ReadingsPerHour",
                columns: table => new
                {
                    DeviceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Metric = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Bucket = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Average = table.Column<double>(type: "double precision", nullable: false),
                    Minimum = table.Column<double>(type: "double precision", nullable: false),
                    Maximum = table.Column<double>(type: "double precision", nullable: false),
                    Count = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReadingsPerHour", x => new { x.DeviceId, x.Metric, x.Bucket });
                });

            migrationBuilder.CreateTable(
                name: "ReadingsPerMinute",
                columns: table => new
                {
                    DeviceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Metric = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Bucket = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Average = table.Column<double>(type: "double precision", nullable: false),
                    Minimum = table.Column<double>(type: "double precision", nullable: false),
                    Maximum = table.Column<double>(type: "double precision", nullable: false),
                    Count = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReadingsPerMinute", x => new { x.DeviceId, x.Metric, x.Bucket });
                });

            migrationBuilder.CreateTable(
                name: "RollupProgress",
                columns: table => new
                {
                    Name = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    UpTo = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RollupProgress", x => x.Name);
                });

            // Hand-written: TimescaleDB hypertables, which EF Core knows nothing of. Raw readings in one-day
            // chunks, minute summaries in one-week chunks and hourly ones in 30-day chunks, so each table's
            // retention drops whole chunks. Keep these lines if the migration is ever regenerated.
            migrationBuilder.Sql("""SELECT create_hypertable('"Readings"', by_range('Time', INTERVAL '1 day'));""");
            migrationBuilder.Sql("""SELECT create_hypertable('"ReadingsPerMinute"', by_range('Bucket', INTERVAL '7 days'));""");
            migrationBuilder.Sql("""SELECT create_hypertable('"ReadingsPerHour"', by_range('Bucket', INTERVAL '30 days'));""");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "ReadingsPerHour");
            migrationBuilder.DropTable(name: "ReadingsPerMinute");
            migrationBuilder.DropTable(name: "RollupProgress");
            migrationBuilder.DropTable(name: "Readings");

            migrationBuilder.CreateTable(
                name: "Readings",
                columns: table => new
                {
                    SensorId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Time = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Value = table.Column<double>(type: "double precision", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Readings", x => new { x.SensorId, x.Time });
                });
            migrationBuilder.Sql("""SELECT create_hypertable('"Readings"', by_range('Time', INTERVAL '1 day'));""");
        }
    }
}
