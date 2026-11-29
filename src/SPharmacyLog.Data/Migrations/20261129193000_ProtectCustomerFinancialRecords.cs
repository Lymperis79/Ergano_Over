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
