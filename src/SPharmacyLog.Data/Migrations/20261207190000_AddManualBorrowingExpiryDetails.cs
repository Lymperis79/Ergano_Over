using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SPharmacyLog.Data;

#nullable disable

namespace SPharmacyLog.Data.Migrations;

[DbContext(typeof(PharmacyDbContext))]
[Migration("20261207190000_AddManualBorrowingExpiryDetails")]
public sealed class AddManualBorrowingExpiryDetails : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        var isSqlite = ActiveProvider.Contains("Sqlite", StringComparison.OrdinalIgnoreCase);
        var isMariaDb = ActiveProvider.Contains("MySql", StringComparison.OrdinalIgnoreCase);
        var dateType = isSqlite ? "TEXT" : isMariaDb ? "datetime(6)" : "datetime2";
        var textType = isSqlite ? "TEXT" : isMariaDb ? "longtext" : "nvarchar(max)";

        migrationBuilder.AddColumn<DateTime>(
            name: "ExpiryDate",
            table: "Borrowings",
            type: dateType,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "BatchLot",
            table: "Borrowings",
            type: textType,
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Borrowings_ExpiryDate",
            table: "Borrowings",
            column: "ExpiryDate");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Borrowings_ExpiryDate",
            table: "Borrowings");

        migrationBuilder.DropColumn(
            name: "ExpiryDate",
            table: "Borrowings");

        migrationBuilder.DropColumn(
            name: "BatchLot",
            table: "Borrowings");
    }
}
