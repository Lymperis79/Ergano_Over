using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SPharmacyLog.Data;

#nullable disable

namespace SPharmacyLog.Data.Migrations;

[DbContext(typeof(PharmacyDbContext))]
[Migration("20261124100000_RemoveSubscriptionNextDueDate")]
public sealed class RemoveSubscriptionNextDueDate : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        if (ActiveProvider.Contains("Sqlite", StringComparison.OrdinalIgnoreCase))
        {
            // SQLite cannot change ExpiryDate from nullable to NOT NULL.
            // Rebuild the table while retaining audit metadata and existing rows.
            migrationBuilder.Sql("""
                PRAGMA foreign_keys = OFF;
                UPDATE Subscriptions SET ExpiryDate = NextDueDate WHERE ExpiryDate IS NULL;
                CREATE TABLE Subscriptions_New (
                    Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                    CustomerId INTEGER NOT NULL,
                    Title TEXT NOT NULL,
                    Barcode TEXT NULL,
                    StartDate TEXT NOT NULL,
                    ExpiryDate TEXT NOT NULL,
                    Frequency TEXT NOT NULL,
                    Status INTEGER NOT NULL,
                    Notes TEXT NULL,
                    CreatedAt TEXT NOT NULL,
                    CreatedBy TEXT NOT NULL,
                    LastModifiedAt TEXT NOT NULL,
                    LastModifiedBy TEXT NOT NULL,
                    FOREIGN KEY(CustomerId) REFERENCES Customers(Id) ON DELETE CASCADE
                );
                INSERT INTO Subscriptions_New
                    (Id, CustomerId, Title, Barcode, StartDate, ExpiryDate, Frequency,
                     Status, Notes, CreatedAt, CreatedBy, LastModifiedAt, LastModifiedBy)
                SELECT
                    Id, CustomerId, Title, Barcode, StartDate, ExpiryDate, Frequency,
                    Status, Notes, CreatedAt, CreatedBy, LastModifiedAt, LastModifiedBy
                FROM Subscriptions;
                DROP TABLE Subscriptions;
                ALTER TABLE Subscriptions_New RENAME TO Subscriptions;
                CREATE INDEX IX_Subscriptions_Status ON Subscriptions(Status);
                PRAGMA foreign_keys = ON;
                """, suppressTransaction: true);
            return;
        }

        var dateColumnType = "datetime2";

        migrationBuilder.Sql("UPDATE Subscriptions SET ExpiryDate = NextDueDate WHERE ExpiryDate IS NULL");

        migrationBuilder.AlterColumn<DateTime>(
            name: "ExpiryDate",
            table: "Subscriptions",
            type: dateColumnType,
            nullable: false,
            oldClrType: typeof(DateTime),
            oldType: dateColumnType,
            oldNullable: true);

        migrationBuilder.DropColumn(name: "NextDueDate", table: "Subscriptions");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        if (ActiveProvider.Contains("Sqlite", StringComparison.OrdinalIgnoreCase))
        {
            migrationBuilder.Sql("""
                PRAGMA foreign_keys = OFF;
                CREATE TABLE Subscriptions_New (
                    Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
                    CustomerId INTEGER NOT NULL,
                    Title TEXT NOT NULL,
                    Barcode TEXT NULL,
                    StartDate TEXT NOT NULL,
                    NextDueDate TEXT NOT NULL,
                    ExpiryDate TEXT NULL,
                    Frequency TEXT NOT NULL,
                    Status INTEGER NOT NULL,
                    Notes TEXT NULL,
                    CreatedAt TEXT NOT NULL,
                    CreatedBy TEXT NOT NULL,
                    LastModifiedAt TEXT NOT NULL,
                    LastModifiedBy TEXT NOT NULL,
                    FOREIGN KEY(CustomerId) REFERENCES Customers(Id) ON DELETE CASCADE
                );
                INSERT INTO Subscriptions_New
                    (Id, CustomerId, Title, Barcode, StartDate, NextDueDate, ExpiryDate,
                     Frequency, Status, Notes, CreatedAt, CreatedBy, LastModifiedAt, LastModifiedBy)
                SELECT
                    Id, CustomerId, Title, Barcode, StartDate, ExpiryDate, ExpiryDate,
                    Frequency, Status, Notes, CreatedAt, CreatedBy, LastModifiedAt, LastModifiedBy
                FROM Subscriptions;
                DROP TABLE Subscriptions;
                ALTER TABLE Subscriptions_New RENAME TO Subscriptions;
                CREATE INDEX IX_Subscriptions_Status ON Subscriptions(Status);
                PRAGMA foreign_keys = ON;
                """, suppressTransaction: true);
            return;
        }

        migrationBuilder.AddColumn<DateTime>(
            name: "NextDueDate",
            table: "Subscriptions",
            type: "datetime2",
            nullable: false,
            defaultValue: new DateTime(1970, 1, 1));

        migrationBuilder.Sql("UPDATE Subscriptions SET NextDueDate = ExpiryDate");

        migrationBuilder.AlterColumn<DateTime>(
            name: "ExpiryDate",
            table: "Subscriptions",
            type: "datetime2",
            nullable: true,
            oldClrType: typeof(DateTime),
            oldType: "datetime2");
    }
}
