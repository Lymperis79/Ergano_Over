using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SPharmacyLog.Data;

#nullable disable

namespace SPharmacyLog.Data.Migrations;

[DbContext(typeof(PharmacyDbContext))]
[Migration("20261129193000_ProtectCustomerFinancialRecords")]
public sealed class ProtectCustomerFinancialRecords : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Use provider-neutral migration operations. The SQLite provider rebuilds
        // affected tables while preserving every existing column, index and row.
        if (ActiveProvider.Contains("Sqlite", StringComparison.OrdinalIgnoreCase))
            migrationBuilder.Sql("""
                CREATE TRIGGER TR_Customers_PreventDelete
                BEFORE DELETE ON Customers
                BEGIN
                    SELECT RAISE(ABORT, 'Customers cannot be deleted. Set IsActive to false.');
                END;
                """);
        else if (ActiveProvider.Contains("SqlServer", StringComparison.OrdinalIgnoreCase))
            migrationBuilder.Sql("""
                CREATE OR ALTER TRIGGER TR_Customers_PreventDelete
                ON Customers
                INSTEAD OF DELETE
                AS
                BEGIN
                    THROW 51000, 'Customers cannot be deleted. Set IsActive to false.', 1;
                END;
                """);
        else if (ActiveProvider.Contains("MySql", StringComparison.OrdinalIgnoreCase))
            migrationBuilder.Sql("""
                CREATE TRIGGER TR_Customers_PreventDelete
                BEFORE DELETE ON Customers
                FOR EACH ROW
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'Customers cannot be deleted. Set IsActive to false.';
                """);

        migrationBuilder.DropForeignKey(
            name: "FK_Payments_Customers_CustomerId",
            table: "Payments");
        migrationBuilder.AddForeignKey(
            name: "FK_Payments_Customers_CustomerId",
            table: "Payments",
            column: "CustomerId",
            principalTable: "Customers",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.DropForeignKey(
            name: "FK_LedgerEntries_Customers_CustomerId",
            table: "LedgerEntries");
        migrationBuilder.AddForeignKey(
            name: "FK_LedgerEntries_Customers_CustomerId",
            table: "LedgerEntries",
            column: "CustomerId",
            principalTable: "Customers",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.DropForeignKey(
            name: "FK_Borrowings_Customers_CustomerId",
            table: "Borrowings");
        migrationBuilder.AddForeignKey(
            name: "FK_Borrowings_Customers_CustomerId",
            table: "Borrowings",
            column: "CustomerId",
            principalTable: "Customers",
            principalColumn: "Id",
            onDelete: ReferentialAction.SetNull);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP TRIGGER IF EXISTS TR_Customers_PreventDelete;");
        migrationBuilder.DropForeignKey(
            name: "FK_Payments_Customers_CustomerId",
            table: "Payments");
        migrationBuilder.AddForeignKey(
            name: "FK_Payments_Customers_CustomerId",
            table: "Payments",
            column: "CustomerId",
            principalTable: "Customers",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);

        migrationBuilder.DropForeignKey(
            name: "FK_LedgerEntries_Customers_CustomerId",
            table: "LedgerEntries");
        migrationBuilder.AddForeignKey(
            name: "FK_LedgerEntries_Customers_CustomerId",
            table: "LedgerEntries",
            column: "CustomerId",
            principalTable: "Customers",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);

        migrationBuilder.DropForeignKey(
            name: "FK_Borrowings_Customers_CustomerId",
            table: "Borrowings");
        migrationBuilder.AddForeignKey(
            name: "FK_Borrowings_Customers_CustomerId",
            table: "Borrowings",
            column: "CustomerId",
            principalTable: "Customers",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);
    }
}
