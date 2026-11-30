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

        if (ActiveProvider.Contains("Sqlite", StringComparison.OrdinalIgnoreCase))
        {
            // SQLite requires table rebuilds to change foreign-key actions.
            // Keep the rebuild atomic while foreign-key enforcement is temporarily disabled.
            migrationBuilder.Sql("""
                PRAGMA foreign_keys = OFF;
                BEGIN;

                CREATE TABLE Payments_New (
                    Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                    CustomerId INTEGER NOT NULL,
                    Amount TEXT NOT NULL,
                    PaidAt TEXT NOT NULL,
                    Method TEXT NOT NULL,
                    Reference TEXT NULL,
                    Notes TEXT NULL,
                    RecordedBy TEXT NOT NULL,
                    FOREIGN KEY(CustomerId) REFERENCES Customers(Id) ON DELETE RESTRICT
                );
                INSERT INTO Payments_New
                    (Id, CustomerId, Amount, PaidAt, Method, Reference, Notes, RecordedBy)
                SELECT Id, CustomerId, Amount, PaidAt, Method, Reference, Notes, RecordedBy
                FROM Payments;
                DROP TABLE Payments;
                ALTER TABLE Payments_New RENAME TO Payments;
                CREATE INDEX IX_Payments_CustomerId ON Payments(CustomerId);

                CREATE TABLE LedgerEntries_New (
                    Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                    CustomerId INTEGER NOT NULL,
                    Type INTEGER NOT NULL,
                    Amount TEXT NOT NULL,
                    EntryDate TEXT NOT NULL,
                    Description TEXT NOT NULL,
                    SourceReference TEXT NULL,
                    RecordedBy TEXT NOT NULL,
                    FOREIGN KEY(CustomerId) REFERENCES Customers(Id) ON DELETE RESTRICT
                );
                INSERT INTO LedgerEntries_New
                    (Id, CustomerId, Type, Amount, EntryDate, Description, SourceReference, RecordedBy)
                SELECT Id, CustomerId, Type, Amount, EntryDate, Description, SourceReference, RecordedBy
                FROM LedgerEntries;
                DROP TABLE LedgerEntries;
                ALTER TABLE LedgerEntries_New RENAME TO LedgerEntries;
                CREATE INDEX IX_LedgerEntries_CustomerId_EntryDate
                    ON LedgerEntries(CustomerId, EntryDate);

                CREATE TABLE Borrowings_New (
                    Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                    CustomerId INTEGER NULL,
                    MedicineName TEXT NOT NULL,
                    OriginalBarcode TEXT NULL,
                    InternalBarcode TEXT NOT NULL,
                    Quantity INTEGER NOT NULL,
                    BorrowedAt TEXT NOT NULL,
                    DueDate TEXT NULL,
                    ReturnedAt TEXT NULL,
                    Status INTEGER NOT NULL,
                    Value TEXT NULL,
                    Notes TEXT NULL,
                    PrescriptionNumber TEXT NULL,
                    SerializedPackScanId INTEGER NULL,
                    FOREIGN KEY(CustomerId) REFERENCES Customers(Id) ON DELETE SET NULL,
                    FOREIGN KEY(SerializedPackScanId) REFERENCES SerializedPackScans(Id) ON DELETE RESTRICT
                );
                INSERT INTO Borrowings_New
                    (Id, CustomerId, MedicineName, OriginalBarcode, InternalBarcode,
                     Quantity, BorrowedAt, DueDate, ReturnedAt, Status, Value, Notes,
                     PrescriptionNumber, SerializedPackScanId)
                SELECT Id, CustomerId, MedicineName, OriginalBarcode, InternalBarcode,
                       Quantity, BorrowedAt, DueDate, ReturnedAt, Status, Value, Notes,
                       PrescriptionNumber, SerializedPackScanId
                FROM Borrowings;
                DROP TABLE Borrowings;
                ALTER TABLE Borrowings_New RENAME TO Borrowings;
                CREATE INDEX IX_Borrowings_CustomerId ON Borrowings(CustomerId);
                CREATE UNIQUE INDEX IX_Borrowings_InternalBarcode ON Borrowings(InternalBarcode);
                CREATE INDEX IX_Borrowings_SerializedPackScanId ON Borrowings(SerializedPackScanId);

                COMMIT;
                PRAGMA foreign_keys = ON;
                """, suppressTransaction: true);
        }
        else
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

        // Earlier releases stored transaction timestamps in Greece local time.
        // Normalize those historical values once so all new and existing event times
        // use UTC consistently. Date-only business fields are intentionally untouched.
        if (ActiveProvider.Contains("Sqlite", StringComparison.OrdinalIgnoreCase))
            migrationBuilder.Sql("""
                -- Explicit Greece civil-time rules: EET (UTC+2) and EEST (UTC+3).
                -- No dependence on the host computer's local timezone.
                UPDATE Payments SET PaidAt = CASE WHEN datetime(PaidAt) >= datetime(date(strftime('%Y', PaidAt) || '-03-31', '-' || strftime('%w', strftime('%Y', PaidAt) || '-03-31') || ' days') || ' 03:00:00') AND datetime(PaidAt) < datetime(date(strftime('%Y', PaidAt) || '-10-31', '-' || strftime('%w', strftime('%Y', PaidAt) || '-10-31') || ' days') || ' 04:00:00') THEN strftime('%Y-%m-%d %H:%M:%f', PaidAt, '-3 hours') ELSE strftime('%Y-%m-%d %H:%M:%f', PaidAt, '-2 hours') END;
                UPDATE LedgerEntries SET EntryDate = CASE WHEN datetime(EntryDate) >= datetime(date(strftime('%Y', EntryDate) || '-03-31', '-' || strftime('%w', strftime('%Y', EntryDate) || '-03-31') || ' days') || ' 03:00:00') AND datetime(EntryDate) < datetime(date(strftime('%Y', EntryDate) || '-10-31', '-' || strftime('%w', strftime('%Y', EntryDate) || '-10-31') || ' days') || ' 04:00:00') THEN strftime('%Y-%m-%d %H:%M:%f', EntryDate, '-3 hours') ELSE strftime('%Y-%m-%d %H:%M:%f', EntryDate, '-2 hours') END;
                UPDATE Borrowings SET BorrowedAt = CASE WHEN datetime(BorrowedAt) >= datetime(date(strftime('%Y', BorrowedAt) || '-03-31', '-' || strftime('%w', strftime('%Y', BorrowedAt) || '-03-31') || ' days') || ' 03:00:00') AND datetime(BorrowedAt) < datetime(date(strftime('%Y', BorrowedAt) || '-10-31', '-' || strftime('%w', strftime('%Y', BorrowedAt) || '-10-31') || ' days') || ' 04:00:00') THEN strftime('%Y-%m-%d %H:%M:%f', BorrowedAt, '-3 hours') ELSE strftime('%Y-%m-%d %H:%M:%f', BorrowedAt, '-2 hours') END;
                UPDATE Borrowings SET ReturnedAt = CASE WHEN datetime(ReturnedAt) >= datetime(date(strftime('%Y', ReturnedAt) || '-03-31', '-' || strftime('%w', strftime('%Y', ReturnedAt) || '-03-31') || ' days') || ' 03:00:00') AND datetime(ReturnedAt) < datetime(date(strftime('%Y', ReturnedAt) || '-10-31', '-' || strftime('%w', strftime('%Y', ReturnedAt) || '-10-31') || ' days') || ' 04:00:00') THEN strftime('%Y-%m-%d %H:%M:%f', ReturnedAt, '-3 hours') ELSE strftime('%Y-%m-%d %H:%M:%f', ReturnedAt, '-2 hours') END WHERE ReturnedAt IS NOT NULL;
                UPDATE MedicineStockMovements SET MovementDate = CASE WHEN datetime(MovementDate) >= datetime(date(strftime('%Y', MovementDate) || '-03-31', '-' || strftime('%w', strftime('%Y', MovementDate) || '-03-31') || ' days') || ' 03:00:00') AND datetime(MovementDate) < datetime(date(strftime('%Y', MovementDate) || '-10-31', '-' || strftime('%w', strftime('%Y', MovementDate) || '-10-31') || ' days') || ' 04:00:00') THEN strftime('%Y-%m-%d %H:%M:%f', MovementDate, '-3 hours') ELSE strftime('%Y-%m-%d %H:%M:%f', MovementDate, '-2 hours') END;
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
                UPDATE Payments SET PaidAt = CASE WHEN datetime(PaidAt) >= datetime(date(strftime('%Y', PaidAt) || '-03-31', '-' || strftime('%w', strftime('%Y', PaidAt) || '-03-31') || ' days') || ' 01:00:00') AND datetime(PaidAt) < datetime(date(strftime('%Y', PaidAt) || '-10-31', '-' || strftime('%w', strftime('%Y', PaidAt) || '-10-31') || ' days') || ' 01:00:00') THEN strftime('%Y-%m-%d %H:%M:%f', PaidAt, '+3 hours') ELSE strftime('%Y-%m-%d %H:%M:%f', PaidAt, '+2 hours') END;
                UPDATE LedgerEntries SET EntryDate = CASE WHEN datetime(EntryDate) >= datetime(date(strftime('%Y', EntryDate) || '-03-31', '-' || strftime('%w', strftime('%Y', EntryDate) || '-03-31') || ' days') || ' 01:00:00') AND datetime(EntryDate) < datetime(date(strftime('%Y', EntryDate) || '-10-31', '-' || strftime('%w', strftime('%Y', EntryDate) || '-10-31') || ' days') || ' 01:00:00') THEN strftime('%Y-%m-%d %H:%M:%f', EntryDate, '+3 hours') ELSE strftime('%Y-%m-%d %H:%M:%f', EntryDate, '+2 hours') END;
                UPDATE Borrowings SET BorrowedAt = CASE WHEN datetime(BorrowedAt) >= datetime(date(strftime('%Y', BorrowedAt) || '-03-31', '-' || strftime('%w', strftime('%Y', BorrowedAt) || '-03-31') || ' days') || ' 01:00:00') AND datetime(BorrowedAt) < datetime(date(strftime('%Y', BorrowedAt) || '-10-31', '-' || strftime('%w', strftime('%Y', BorrowedAt) || '-10-31') || ' days') || ' 01:00:00') THEN strftime('%Y-%m-%d %H:%M:%f', BorrowedAt, '+3 hours') ELSE strftime('%Y-%m-%d %H:%M:%f', BorrowedAt, '+2 hours') END;
                UPDATE Borrowings SET ReturnedAt = CASE WHEN datetime(ReturnedAt) >= datetime(date(strftime('%Y', ReturnedAt) || '-03-31', '-' || strftime('%w', strftime('%Y', ReturnedAt) || '-03-31') || ' days') || ' 01:00:00') AND datetime(ReturnedAt) < datetime(date(strftime('%Y', ReturnedAt) || '-10-31', '-' || strftime('%w', strftime('%Y', ReturnedAt) || '-10-31') || ' days') || ' 01:00:00') THEN strftime('%Y-%m-%d %H:%M:%f', ReturnedAt, '+3 hours') ELSE strftime('%Y-%m-%d %H:%M:%f', ReturnedAt, '+2 hours') END WHERE ReturnedAt IS NOT NULL;
                UPDATE MedicineStockMovements SET MovementDate = CASE WHEN datetime(MovementDate) >= datetime(date(strftime('%Y', MovementDate) || '-03-31', '-' || strftime('%w', strftime('%Y', MovementDate) || '-03-31') || ' days') || ' 01:00:00') AND datetime(MovementDate) < datetime(date(strftime('%Y', MovementDate) || '-10-31', '-' || strftime('%w', strftime('%Y', MovementDate) || '-10-31') || ' days') || ' 01:00:00') THEN strftime('%Y-%m-%d %H:%M:%f', MovementDate, '+3 hours') ELSE strftime('%Y-%m-%d %H:%M:%f', MovementDate, '+2 hours') END;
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
        if (!ActiveProvider.Contains("Sqlite", StringComparison.OrdinalIgnoreCase))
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
}
