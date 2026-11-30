using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SPharmacyLog.Data;

#nullable disable

namespace SPharmacyLog.Data.Migrations;

[DbContext(typeof(PharmacyDbContext))]
[Migration("20261126180000_AddBorrowingBasketAndPrescriptionNumber")]
public sealed class AddBorrowingBasketAndPrescriptionNumber : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        var textColumnType = ActiveProvider.Contains("Sqlite", StringComparison.OrdinalIgnoreCase)
            ? "TEXT"
            : "nvarchar(max)";

        migrationBuilder.AddColumn<string>(
            name: "PrescriptionNumber",
            table: "Borrowings",
            type: textColumnType,
            nullable: true);

        if (ActiveProvider.Contains("Sqlite", StringComparison.OrdinalIgnoreCase))
        {
            // SQLite cannot ALTER a column to nullable. Rebuild this table safely
            // while preserving all borrowing records and its unique index.
            migrationBuilder.Sql("PRAGMA foreign_keys = OFF;", suppressTransaction: true);
            migrationBuilder.Sql("""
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
                    FOREIGN KEY(CustomerId) REFERENCES Customers(Id) ON DELETE CASCADE,
                    FOREIGN KEY(SerializedPackScanId) REFERENCES SerializedPackScans(Id) ON DELETE RESTRICT
                );
                INSERT INTO Borrowings_New (
                    Id, CustomerId, MedicineName, OriginalBarcode, InternalBarcode,
                    Quantity, BorrowedAt, DueDate, ReturnedAt, Status, Value, Notes, PrescriptionNumber,
                    SerializedPackScanId
                )
                SELECT
                    Id, CustomerId, MedicineName, OriginalBarcode, InternalBarcode,
                    Quantity, BorrowedAt, DueDate, ReturnedAt, Status, Value, Notes, PrescriptionNumber,
                    SerializedPackScanId
                FROM Borrowings;
                DROP TABLE Borrowings;
                ALTER TABLE Borrowings_New RENAME TO Borrowings;
                CREATE UNIQUE INDEX IX_Borrowings_InternalBarcode ON Borrowings(InternalBarcode);
                CREATE INDEX IX_Borrowings_SerializedPackScanId ON Borrowings(SerializedPackScanId);
                """, suppressTransaction: true);
            migrationBuilder.Sql("PRAGMA foreign_keys = ON;", suppressTransaction: true);
        }
        else
        {
            migrationBuilder.AlterColumn<int>(
                name: "CustomerId",
                table: "Borrowings",
                type: "int",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "int");
        }
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        if (ActiveProvider.Contains("Sqlite", StringComparison.OrdinalIgnoreCase))
        {
            migrationBuilder.Sql("PRAGMA foreign_keys = OFF;", suppressTransaction: true);
            migrationBuilder.Sql("""
                CREATE TABLE Borrowings_New (
                    Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                    CustomerId INTEGER NOT NULL DEFAULT 0,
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
                    SerializedPackScanId INTEGER NULL,
                    FOREIGN KEY(CustomerId) REFERENCES Customers(Id) ON DELETE CASCADE,
                    FOREIGN KEY(SerializedPackScanId) REFERENCES SerializedPackScans(Id) ON DELETE RESTRICT
                );
                INSERT INTO Borrowings_New (
                    Id, CustomerId, MedicineName, OriginalBarcode, InternalBarcode,
                    Quantity, BorrowedAt, DueDate, ReturnedAt, Status, Value, Notes, SerializedPackScanId
                )
                SELECT
                    Id, COALESCE(CustomerId, 0), MedicineName, OriginalBarcode, InternalBarcode,
                    Quantity, BorrowedAt, DueDate, ReturnedAt, Status, Value, Notes, SerializedPackScanId
                FROM Borrowings;
                DROP TABLE Borrowings;
                ALTER TABLE Borrowings_New RENAME TO Borrowings;
                CREATE UNIQUE INDEX IX_Borrowings_InternalBarcode ON Borrowings(InternalBarcode);
                """, suppressTransaction: true);
            migrationBuilder.Sql("PRAGMA foreign_keys = ON;", suppressTransaction: true);
        }
        else
        {
            migrationBuilder.AlterColumn<int>(
                name: "CustomerId",
                table: "Borrowings",
                type: "int",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "int",
                oldNullable: true);
        }

        migrationBuilder.DropColumn(name: "PrescriptionNumber", table: "Borrowings");
    }
}
