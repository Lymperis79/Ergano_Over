using ErganiManager.LocalCache;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ErganiManager.LocalCache.Migrations;

[DbContext(typeof(LocalCacheDbContext))]
[Migration("20261203100000_MobileScanTimestampAudit")]
public partial class MobileScanTimestampAudit : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "ClientScannedAt",
            table: "PendingSubmissions",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "ClientClockDifferenceSeconds",
            table: "PendingSubmissions",
            type: "INTEGER",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "IsOfflineReplay",
            table: "PendingSubmissions",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<DateTime>(
            name: "ServerReceivedAtUtc",
            table: "PendingSubmissions",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "TimestampReviewReason",
            table: "PendingSubmissions",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "TimestampReviewRequired",
            table: "PendingSubmissions",
            type: "INTEGER",
            nullable: false,
            defaultValue: false);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "ClientScannedAt", table: "PendingSubmissions");
        migrationBuilder.DropColumn(name: "ClientClockDifferenceSeconds", table: "PendingSubmissions");
        migrationBuilder.DropColumn(name: "IsOfflineReplay", table: "PendingSubmissions");
        migrationBuilder.DropColumn(name: "ServerReceivedAtUtc", table: "PendingSubmissions");
        migrationBuilder.DropColumn(name: "TimestampReviewReason", table: "PendingSubmissions");
        migrationBuilder.DropColumn(name: "TimestampReviewRequired", table: "PendingSubmissions");
    }
}
