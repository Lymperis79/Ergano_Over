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
        if (ActiveProvider.Contains("Sqlite", StringComparison.OrdinalIgnoreCase))
        {
            migrationBuilder.Sql("""
                CREATE TABLE Payments_new (Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, CustomerId INTEGER NOT NULL, Amount TEXT NOT NULL, PaidAt TEXT NOT NULL, Method TEXT NOT NULL, Reference TEXT NULL, Notes TEXT NULL, RecordedBy TEXT NOT NULL, FOREIGN KEY(CustomerId) REFERENCES Customers(Id) ON DELETE RESTRICT);
                INSERT INTO Payments_new SELECT Id, CustomerId, Amount, PaidAt, Method, Reference, Notes, RecordedBy FROM Payments;
                DROP TABLE Payments;
                ALTER TABLE Payments_new RENAME TO Payments;
                CREATE INDEX IX_Payments_CustomerId ON Payments(CustomerId);

                CREATE TABLE LedgerEntries_new (Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, CustomerId INTEGER NOT NULL, Type INTEGER NOT NULL, Amount TEXT NOT NULL, EntryDate TEXT NOT NULL, Description TEXT NOT NULL, SourceReference TEXT NULL, RecordedBy TEXT NOT NULL, FOREIGN KEY(CustomerId) REFERENCES Customers(Id) ON DELETE RESTRICT);
                INSERT INTO LedgerEntries_new SELECT Id, CustomerId, Type, Amount, EntryDate, Description, SourceReference, RecordedBy FROM LedgerEntries;
                DROP TABLE LedgerEntries;
                ALTER TABLE LedgerEntries_new RENAME TO LedgerEntries;
                CREATE INDEX IX_LedgerEntries_CustomerId_EntryDate ON LedgerEntries(CustomerId, EntryDate);

                CREATE TABLE Borrowings_new (Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, CustomerId INTEGER NULL, MedicineName TEXT NOT NULL, OriginalBarcode TEXT NULL, InternalBarcode TEXT NOT NULL, Quantity INTEGER NOT NULL, BorrowedAt TEXT NOT NULL, DueDate TEXT NULL, ReturnedAt TEXT NULL, Status INTEGER NOT NULL, Value TEXT NULL, Notes TEXT NULL, PrescriptionNumber TEXT NULL, SerializedPackScanId INTEGER NULL, FOREIGN KEY(CustomerId) REFERENCES Customers(Id) ON DELETE SET NULL, FOREIGN KEY(SerializedPackScanId) REFERENCES SerializedPackScans(Id) ON DELETE RESTRICT);
                INSERT INTO Borrowings_new SELECT Id, CustomerId, MedicineName, OriginalBarcode, InternalBarcode, Quantity, BorrowedAt, DueDate, ReturnedAt, Status, Value, Notes, PrescriptionNumber, SerializedPackScanId FROM Borrowings;
                DROP TABLE Borrowings;
                ALTER TABLE Borrowings_new RENAME TO Borrowings;
                CREATE UNIQUE INDEX IX_Borrowings_InternalBarcode ON Borrowings(InternalBarcode);
                CREATE INDEX IX_Borrowings_SerializedPackScanId ON Borrowings(SerializedPackScanId);
                CREATE INDEX IX_Borrowings_CustomerId ON Borrowings(CustomerId);
                """);
            return;
        }
        if (ActiveProvider.Contains("SqlServer", StringComparison.OrdinalIgnoreCase))
        {
            migrationBuilder.Sql("""
                ALTER TABLE [Payments] DROP CONSTRAINT [FK_Payments_Customers_CustomerId];
                ALTER TABLE [Payments] ADD CONSTRAINT [FK_Payments_Customers_CustomerId] FOREIGN KEY ([CustomerId]) REFERENCES [Customers]([Id]) ON DELETE NO ACTION;
                ALTER TABLE [LedgerEntries] DROP CONSTRAINT [FK_LedgerEntries_Customers_CustomerId];
                ALTER TABLE [LedgerEntries] ADD CONSTRAINT [FK_LedgerEntries_Customers_CustomerId] FOREIGN KEY ([CustomerId]) REFERENCES [Customers]([Id]) ON DELETE NO ACTION;
                ALTER TABLE [Borrowings] DROP CONSTRAINT [FK_Borrowings_Customers_CustomerId];
                ALTER TABLE [Borrowings] ADD CONSTRAINT [FK_Borrowings_Customers_CustomerId] FOREIGN KEY ([CustomerId]) REFERENCES [Customers]([Id]) ON DELETE SET NULL;
                """);
            return;
        }
        if (ActiveProvider.Contains("MySql", StringComparison.OrdinalIgnoreCase))
        {
            migrationBuilder.Sql("""
                ALTER TABLE Payments DROP FOREIGN KEY FK_Payments_Customers_CustomerId;
                ALTER TABLE Payments ADD CONSTRAINT FK_Payments_Customers_CustomerId FOREIGN KEY (CustomerId) REFERENCES Customers(Id) ON DELETE RESTRICT;
                ALTER TABLE LedgerEntries DROP FOREIGN KEY FK_LedgerEntries_Customers_CustomerId;
                ALTER TABLE LedgerEntries ADD CONSTRAINT FK_LedgerEntries_Customers_CustomerId FOREIGN KEY (CustomerId) REFERENCES Customers(Id) ON DELETE RESTRICT;
                ALTER TABLE Borrowings DROP FOREIGN KEY FK_Borrowings_Customers_CustomerId;
                ALTER TABLE Borrowings ADD CONSTRAINT FK_Borrowings_Customers_CustomerId FOREIGN KEY (CustomerId) REFERENCES Customers(Id) ON DELETE SET NULL;
                """);
            return;
        }
        throw new NotSupportedException($"Unsupported provider: {ActiveProvider}");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        if (ActiveProvider.Contains("Sqlite", StringComparison.OrdinalIgnoreCase))
        {
            migrationBuilder.Sql("""
                CREATE TABLE Payments_old (Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, CustomerId INTEGER NOT NULL, Amount TEXT NOT NULL, PaidAt TEXT NOT NULL, Method TEXT NOT NULL, Reference TEXT NULL, Notes TEXT NULL, RecordedBy TEXT NOT NULL, FOREIGN KEY(CustomerId) REFERENCES Customers(Id) ON DELETE CASCADE);
                INSERT INTO Payments_old SELECT Id, CustomerId, Amount, PaidAt, Method, Reference, Notes, RecordedBy FROM Payments;
                DROP TABLE Payments;
                ALTER TABLE Payments_old RENAME TO Payments;
                CREATE INDEX IX_Payments_CustomerId ON Payments(CustomerId);
                CREATE TABLE LedgerEntries_old (Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, CustomerId INTEGER NOT NULL, Type INTEGER NOT NULL, Amount TEXT NOT NULL, EntryDate TEXT NOT NULL, Description TEXT NOT NULL, SourceReference TEXT NULL, RecordedBy TEXT NOT NULL, FOREIGN KEY(CustomerId) REFERENCES Customers(Id) ON DELETE CASCADE);
                INSERT INTO LedgerEntries_old SELECT Id, CustomerId, Type, Amount, EntryDate, Description, SourceReference, RecordedBy FROM LedgerEntries;
                DROP TABLE LedgerEntries;
                ALTER TABLE LedgerEntries_old RENAME TO LedgerEntries;
                CREATE INDEX IX_LedgerEntries_CustomerId_EntryDate ON LedgerEntries(CustomerId, EntryDate);
                CREATE TABLE Borrowings_old (Id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, CustomerId INTEGER NULL, MedicineName TEXT NOT NULL, OriginalBarcode TEXT NULL, InternalBarcode TEXT NOT NULL, Quantity INTEGER NOT NULL, BorrowedAt TEXT NOT NULL, DueDate TEXT NULL, ReturnedAt TEXT NULL, Status INTEGER NOT NULL, Value TEXT NULL, Notes TEXT NULL, PrescriptionNumber TEXT NULL, SerializedPackScanId INTEGER NULL, FOREIGN KEY(CustomerId) REFERENCES Customers(Id) ON DELETE CASCADE, FOREIGN KEY(SerializedPackScanId) REFERENCES SerializedPackScans(Id) ON DELETE RESTRICT);
                INSERT INTO Borrowings_old SELECT Id, CustomerId, MedicineName, OriginalBarcode, InternalBarcode, Quantity, BorrowedAt, DueDate, ReturnedAt, Status, Value, Notes, PrescriptionNumber, SerializedPackScanId FROM Borrowings;
                DROP TABLE Borrowings;
                ALTER TABLE Borrowings_old RENAME TO Borrowings;
                CREATE UNIQUE INDEX IX_Borrowings_InternalBarcode ON Borrowings(InternalBarcode);
                CREATE INDEX IX_Borrowings_SerializedPackScanId ON Borrowings(SerializedPackScanId);
                CREATE INDEX IX_Borrowings_CustomerId ON Borrowings(CustomerId);
                """);
            return;
        }
        if (ActiveProvider.Contains("SqlServer", StringComparison.OrdinalIgnoreCase))
        {
            migrationBuilder.Sql("""
                ALTER TABLE [Payments] DROP CONSTRAINT [FK_Payments_Customers_CustomerId];
                ALTER TABLE [Payments] ADD CONSTRAINT [FK_Payments_Customers_CustomerId] FOREIGN KEY ([CustomerId]) REFERENCES [Customers]([Id]) ON DELETE CASCADE;
                ALTER TABLE [LedgerEntries] DROP CONSTRAINT [FK_LedgerEntries_Customers_CustomerId];
                ALTER TABLE [LedgerEntries] ADD CONSTRAINT [FK_LedgerEntries_Customers_CustomerId] FOREIGN KEY ([CustomerId]) REFERENCES [Customers]([Id]) ON DELETE CASCADE;
                ALTER TABLE [Borrowings] DROP CONSTRAINT [FK_Borrowings_Customers_CustomerId];
                ALTER TABLE [Borrowings] ADD CONSTRAINT [FK_Borrowings_Customers_CustomerId] FOREIGN KEY ([CustomerId]) REFERENCES [Customers]([Id]) ON DELETE CASCADE;
                """);
            return;
        }
        if (ActiveProvider.Contains("MySql", StringComparison.OrdinalIgnoreCase))
        {
            migrationBuilder.Sql("""
                ALTER TABLE Payments DROP FOREIGN KEY FK_Payments_Customers_CustomerId;
                ALTER TABLE Payments ADD CONSTRAINT FK_Payments_Customers_CustomerId FOREIGN KEY (CustomerId) REFERENCES Customers(Id) ON DELETE CASCADE;
                ALTER TABLE LedgerEntries DROP FOREIGN KEY FK_LedgerEntries_Customers_CustomerId;
                ALTER TABLE LedgerEntries ADD CONSTRAINT FK_LedgerEntries_Customers_CustomerId FOREIGN KEY (CustomerId) REFERENCES Customers(Id) ON DELETE CASCADE;
                ALTER TABLE Borrowings DROP FOREIGN KEY FK_Borrowings_Customers_CustomerId;
                ALTER TABLE Borrowings ADD CONSTRAINT FK_Borrowings_Customers_CustomerId FOREIGN KEY (CustomerId) REFERENCES Customers(Id) ON DELETE CASCADE;
                """);
            return;
        }
        throw new NotSupportedException($"Unsupported provider: {ActiveProvider}");
    }
}
