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

        // Earlier releases stored transaction timestamps in Greece local time.
        // Normalize those historical values once so all new and existing event times
        // use UTC consistently. Date-only business fields are intentionally untouched.
        if (ActiveProvider.Contains("Sqlite", StringComparison.OrdinalIgnoreCase))
            migrationBuilder.Sql("""
                -- Explicit Greece civil-time rules: EET (UTC+2) and EEST (UTC+3).
                -- No dependence on the host computer's local timezone.
                UPDATE PaidAt SET Payments = CASE WHEN datetime(Payments) >= datetime(date(strftime('%Y', Payments) || '-03-31', '-' || strftime('%w', strftime('%Y', Payments) || '-03-31') || ' days') || ' 03:00:00') AND datetime(Payments) < datetime(date(strftime('%Y', Payments) || '-10-31', '-' || strftime('%w', strftime('%Y', Payments) || '-10-31') || ' days') || ' 04:00:00') THEN strftime('%Y-%m-%d %H:%M:%f', Payments, '-3 hours') ELSE strftime('%Y-%m-%d %H:%M:%f', Payments, '-2 hours') END;
UPDATE EntryDate SET LedgerEntries = CASE WHEN datetime(LedgerEntries) >= datetime(date(strftime('%Y', LedgerEntries) || '-03-31', '-' || strftime('%w', strftime('%Y', LedgerEntries) || '-03-31') || ' days') || ' 03:00:00') AND datetime(LedgerEntries) < datetime(date(strftime('%Y', LedgerEntries) || '-10-31', '-' || strftime('%w', strftime('%Y', LedgerEntries) || '-10-31') || ' days') || ' 04:00:00') THEN strftime('%Y-%m-%d %H:%M:%f', LedgerEntries, '-3 hours') ELSE strftime('%Y-%m-%d %H:%M:%f', LedgerEntries, '-2 hours') END;
UPDATE BorrowedAt SET Borrowings = CASE WHEN datetime(Borrowings) >= datetime(date(strftime('%Y', Borrowings) || '-03-31', '-' || strftime('%w', strftime('%Y', Borrowings) || '-03-31') || ' days') || ' 03:00:00') AND datetime(Borrowings) < datetime(date(strftime('%Y', Borrowings) || '-10-31', '-' || strftime('%w', strftime('%Y', Borrowings) || '-10-31') || ' days') || ' 04:00:00') THEN strftime('%Y-%m-%d %H:%M:%f', Borrowings, '-3 hours') ELSE strftime('%Y-%m-%d %H:%M:%f', Borrowings, '-2 hours') END;
UPDATE ReturnedAt SET Borrowings = CASE WHEN datetime(Borrowings) >= datetime(date(strftime('%Y', Borrowings) || '-03-31', '-' || strftime('%w', strftime('%Y', Borrowings) || '-03-31') || ' days') || ' 03:00:00') AND datetime(Borrowings) < datetime(date(strftime('%Y', Borrowings) || '-10-31', '-' || strftime('%w', strftime('%Y', Borrowings) || '-10-31') || ' days') || ' 04:00:00') THEN strftime('%Y-%m-%d %H:%M:%f', Borrowings, '-3 hours') ELSE strftime('%Y-%m-%d %H:%M:%f', Borrowings, '-2 hours') END;
UPDATE MovementDate SET MedicineStockMovements = CASE WHEN datetime(MedicineStockMovements) >= datetime(date(strftime('%Y', MedicineStockMovements) || '-03-31', '-' || strftime('%w', strftime('%Y', MedicineStockMovements) || '-03-31') || ' days') || ' 03:00:00') AND datetime(MedicineStockMovements) < datetime(date(strftime('%Y', MedicineStockMovements) || '-10-31', '-' || strftime('%w', strftime('%Y', MedicineStockMovements) || '-10-31') || ' days') || ' 04:00:00') THEN strftime('%Y-%m-%d %H:%M:%f', MedicineStockMovements, '-3 hours') ELSE strftime('%Y-%m-%d %H:%M:%f', MedicineStockMovements, '-2 hours') END;
                """);
        else if (ActiveProvider.Contains("SqlServer", StringComparison.OrdinalIgnoreCase))
            migrationBuilder.Sql("""
                UPDATE Payments SET PaidAt = CONVERT(datetime2, (PaidAt AT TIME ZONE 'GTB Standard Time') AT TIME ZONE 'UTC');
                UPDATE LedgerEntries SET EntryDate = CONVERT(datetime2, (EntryDate AT TIME ZONE 'GTB Standard Time') AT TIME ZONE 'UTC');
                UPDATE Borrowings SET BorrowedAt = CONVERT(datetime2, (BorrowedAt AT TIME ZONE 'GTB Standard Time') AT TIME ZONE 'UTC');
                UPDATE Borrowings SET ReturnedAt = CONVERT(datetime2, (ReturnedAt AT TIME ZONE 'GTB Standard Time') AT TIME ZONE 'UTC') WHERE ReturnedAt IS NOT NULL;
                UPDATE MedicineStockMovements SET MovementDate = CONVERT(datetime2, (MovementDate AT TIME ZONE 'GTB Standard Time') AT TIME ZONE 'UTC');
                """);
        else if (ActiveProvider.Contains("MySql", StringComparison.OrdinalIgnoreCase))
            migrationBuilder.Sql("""
                UPDATE Payments SET PaidAt = CONVERT_TZ(PaidAt, 'Europe/Athens', '+00:00');
                UPDATE LedgerEntries SET EntryDate = CONVERT_TZ(EntryDate, 'Europe/Athens', '+00:00');
                UPDATE Borrowings SET BorrowedAt = CONVERT_TZ(BorrowedAt, 'Europe/Athens', '+00:00');
                UPDATE Borrowings SET ReturnedAt = CONVERT_TZ(ReturnedAt, 'Europe/Athens', '+00:00') WHERE ReturnedAt IS NOT NULL;
                UPDATE MedicineStockMovements SET MovementDate = CONVERT_TZ(MovementDate, 'Europe/Athens', '+00:00');
                """);

        migrationBuilder.CreateIndex(
            name: "IX_MedicineStockMovements_MedicineId_Id",
            table: "MedicineStockMovements",
            columns: new[] { "MedicineId", "Id" });

    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_MedicineStockMovements_MedicineId_Id",
            table: "MedicineStockMovements");

        migrationBuilder.Sql("DROP TRIGGER IF EXISTS TR_Customers_PreventDelete;");
        // Restore the pre-migration local-time representation on rollback.
        if (ActiveProvider.Contains("Sqlite", StringComparison.OrdinalIgnoreCase))
            migrationBuilder.Sql("""
                -- Restore Greece civil time deterministically (EET/EEST), independent of host timezone.
                UPDATE PaidAt SET Payments = CASE WHEN datetime(Payments) >= datetime(date(strftime('%Y', Payments) || '-03-31', '-' || strftime('%w', strftime('%Y', Payments) || '-03-31') || ' days') || ' 01:00:00') AND datetime(Payments) < datetime(date(strftime('%Y', Payments) || '-10-31', '-' || strftime('%w', strftime('%Y', Payments) || '-10-31') || ' days') || ' 01:00:00') THEN strftime('%Y-%m-%d %H:%M:%f', Payments, '+3 hours') ELSE strftime('%Y-%m-%d %H:%M:%f', Payments, '+2 hours') END;
UPDATE EntryDate SET LedgerEntries = CASE WHEN datetime(LedgerEntries) >= datetime(date(strftime('%Y', LedgerEntries) || '-03-31', '-' || strftime('%w', strftime('%Y', LedgerEntries) || '-03-31') || ' days') || ' 01:00:00') AND datetime(LedgerEntries) < datetime(date(strftime('%Y', LedgerEntries) || '-10-31', '-' || strftime('%w', strftime('%Y', LedgerEntries) || '-10-31') || ' days') || ' 01:00:00') THEN strftime('%Y-%m-%d %H:%M:%f', LedgerEntries, '+3 hours') ELSE strftime('%Y-%m-%d %H:%M:%f', LedgerEntries, '+2 hours') END;
UPDATE BorrowedAt SET Borrowings = CASE WHEN datetime(Borrowings) >= datetime(date(strftime('%Y', Borrowings) || '-03-31', '-' || strftime('%w', strftime('%Y', Borrowings) || '-03-31') || ' days') || ' 01:00:00') AND datetime(Borrowings) < datetime(date(strftime('%Y', Borrowings) || '-10-31', '-' || strftime('%w', strftime('%Y', Borrowings) || '-10-31') || ' days') || ' 01:00:00') THEN strftime('%Y-%m-%d %H:%M:%f', Borrowings, '+3 hours') ELSE strftime('%Y-%m-%d %H:%M:%f', Borrowings, '+2 hours') END;
UPDATE ReturnedAt SET Borrowings = CASE WHEN datetime(Borrowings) >= datetime(date(strftime('%Y', Borrowings) || '-03-31', '-' || strftime('%w', strftime('%Y', Borrowings) || '-03-31') || ' days') || ' 01:00:00') AND datetime(Borrowings) < datetime(date(strftime('%Y', Borrowings) || '-10-31', '-' || strftime('%w', strftime('%Y', Borrowings) || '-10-31') || ' days') || ' 01:00:00') THEN strftime('%Y-%m-%d %H:%M:%f', Borrowings, '+3 hours') ELSE strftime('%Y-%m-%d %H:%M:%f', Borrowings, '+2 hours') END;
UPDATE MovementDate SET MedicineStockMovements = CASE WHEN datetime(MedicineStockMovements) >= datetime(date(strftime('%Y', MedicineStockMovements) || '-03-31', '-' || strftime('%w', strftime('%Y', MedicineStockMovements) || '-03-31') || ' days') || ' 01:00:00') AND datetime(MedicineStockMovements) < datetime(date(strftime('%Y', MedicineStockMovements) || '-10-31', '-' || strftime('%w', strftime('%Y', MedicineStockMovements) || '-10-31') || ' days') || ' 01:00:00') THEN strftime('%Y-%m-%d %H:%M:%f', MedicineStockMovements, '+3 hours') ELSE strftime('%Y-%m-%d %H:%M:%f', MedicineStockMovements, '+2 hours') END;
                """);
        else if (ActiveProvider.Contains("SqlServer", StringComparison.OrdinalIgnoreCase))
            migrationBuilder.Sql("""
                UPDATE Payments SET PaidAt = CONVERT(datetime2, (PaidAt AT TIME ZONE 'UTC') AT TIME ZONE 'GTB Standard Time');
                UPDATE LedgerEntries SET EntryDate = CONVERT(datetime2, (EntryDate AT TIME ZONE 'UTC') AT TIME ZONE 'GTB Standard Time');
                UPDATE Borrowings SET BorrowedAt = CONVERT(datetime2, (BorrowedAt AT TIME ZONE 'UTC') AT TIME ZONE 'GTB Standard Time');
                UPDATE Borrowings SET ReturnedAt = CONVERT(datetime2, (ReturnedAt AT TIME ZONE 'UTC') AT TIME ZONE 'GTB Standard Time') WHERE ReturnedAt IS NOT NULL;
                UPDATE MedicineStockMovements SET MovementDate = CONVERT(datetime2, (MovementDate AT TIME ZONE 'UTC') AT TIME ZONE 'GTB Standard Time');
                """);
        else if (ActiveProvider.Contains("MySql", StringComparison.OrdinalIgnoreCase))
            migrationBuilder.Sql("""
                UPDATE Payments SET PaidAt = CONVERT_TZ(PaidAt, '+00:00', 'Europe/Athens');
                UPDATE LedgerEntries SET EntryDate = CONVERT_TZ(EntryDate, '+00:00', 'Europe/Athens');
                UPDATE Borrowings SET BorrowedAt = CONVERT_TZ(BorrowedAt, '+00:00', 'Europe/Athens');
                UPDATE Borrowings SET ReturnedAt = CONVERT_TZ(ReturnedAt, '+00:00', 'Europe/Athens') WHERE ReturnedAt IS NOT NULL;
                UPDATE MedicineStockMovements SET MovementDate = CONVERT_TZ(MovementDate, '+00:00', 'Europe/Athens');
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
