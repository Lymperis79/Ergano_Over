using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ErganiManager.LocalCache.Migrations
{
    /// <inheritdoc />
    public partial class InitialLocalCache : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CachedCompanySettings",
                columns: table => new
                {
                    CompanyId = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CompanyName = table.Column<string>(type: "TEXT", nullable: false),
                    EarlyClockInBlockMinutes = table.Column<int>(type: "INTEGER", nullable: false),
                    EarlyDepartureAlertMinutes = table.Column<int>(type: "INTEGER", nullable: false),
                    EarlyClockInWarningMinutes = table.Column<int>(type: "INTEGER", nullable: false),
                    EarlyClockOutWarningMinutes = table.Column<int>(type: "INTEGER", nullable: false),
                    ShortClockInOutAlertEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    ShortClockInOutAlertMinutes = table.Column<int>(type: "INTEGER", nullable: false),
                    RepeatedClockInAlertEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    RepeatedClockInAlertMinutes = table.Column<int>(type: "INTEGER", nullable: false),
                    BlockClockInWithoutSchedule = table.Column<bool>(type: "INTEGER", nullable: false),
                    BlockClockInOnRestOrAbsentDay = table.Column<bool>(type: "INTEGER", nullable: false),
                    OfficialHolidayDatesJson = table.Column<string>(type: "TEXT", nullable: false),
                    AlertEvents = table.Column<int>(type: "INTEGER", nullable: false),
                    ClockInAlertMinutes = table.Column<int>(type: "INTEGER", nullable: false),
                    LastSyncAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CachedCompanySettings", x => x.CompanyId);
                });

            migrationBuilder.CreateTable(
                name: "CachedEmployees",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    CompanyId = table.Column<int>(type: "INTEGER", nullable: false),
                    BranchId = table.Column<int>(type: "INTEGER", nullable: false),
                    BarcodeId = table.Column<string>(type: "TEXT", nullable: false),
                    TaxId = table.Column<string>(type: "TEXT", nullable: false),
                    FullName = table.Column<string>(type: "TEXT", nullable: false),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false),
                    LastSyncAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CachedEmployees", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CachedSchedules",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    EmployeeId = table.Column<int>(type: "INTEGER", nullable: false),
                    ScheduleDate = table.Column<DateOnly>(type: "TEXT", nullable: false),
                    StartTime = table.Column<TimeOnly>(type: "TEXT", nullable: true),
                    EndTime = table.Column<TimeOnly>(type: "TEXT", nullable: true),
                    WorkType = table.Column<int>(type: "INTEGER", nullable: false),
                    LastSyncAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CachedSchedules", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CachedUsers",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    SourceUserId = table.Column<int>(type: "INTEGER", nullable: false),
                    Username = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    PasswordHash = table.Column<string>(type: "TEXT", nullable: false),
                    Role = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    CompanyId = table.Column<int>(type: "INTEGER", nullable: true),
                    CompanyName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    BranchId = table.Column<int>(type: "INTEGER", nullable: true),
                    BranchName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false),
                    LastSyncAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CachedUsers", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "FailedSubmissions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    EmployeeId = table.Column<int>(type: "INTEGER", nullable: false),
                    CompanyId = table.Column<int>(type: "INTEGER", nullable: false),
                    BranchId = table.Column<int>(type: "INTEGER", nullable: false),
                    MovementType = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    OriginalScannedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    FailureReason = table.Column<string>(type: "TEXT", maxLength: 30, nullable: false),
                    ErrorDescription = table.Column<string>(type: "TEXT", nullable: true),
                    RetryCount = table.Column<int>(type: "INTEGER", nullable: false),
                    LastRetryAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastRetryError = table.Column<string>(type: "TEXT", nullable: true),
                    Resolved = table.Column<bool>(type: "INTEGER", nullable: false),
                    ReviewRequired = table.Column<bool>(type: "INTEGER", nullable: false),
                    ReviewReason = table.Column<string>(type: "TEXT", nullable: true),
                    ResolvedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ResolvedProtocol = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FailedSubmissions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "LocalSyncChanges",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ChangeId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    EntityType = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    Operation = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    EntityKey = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    CompanyId = table.Column<int>(type: "INTEGER", nullable: false),
                    DeviceId = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    PayloadVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    PayloadJson = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LastAttemptAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LeaseUntilUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    Status = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    AttemptCount = table.Column<int>(type: "INTEGER", nullable: false),
                    LastError = table.Column<string>(type: "TEXT", nullable: true),
                    BaseServerVersion = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    AppliedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ServerResultJson = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LocalSyncChanges", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "LocalSyncCheckpoints",
                columns: table => new
                {
                    Key = table.Column<string>(type: "TEXT", maxLength: 160, nullable: false),
                    CompanyId = table.Column<int>(type: "INTEGER", nullable: false),
                    DeviceId = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    LastPullAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastPushAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastSuccessfulSyncAtUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LastError = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LocalSyncCheckpoints", x => x.Key);
                });

            migrationBuilder.CreateTable(
                name: "PendingSubmissions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ClientEventId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    EmployeeId = table.Column<int>(type: "INTEGER", nullable: false),
                    CompanyId = table.Column<int>(type: "INTEGER", nullable: false),
                    BranchId = table.Column<int>(type: "INTEGER", nullable: false),
                    EmployeeBarcodeId = table.Column<string>(type: "TEXT", maxLength: 50, nullable: false),
                    MovementType = table.Column<string>(type: "TEXT", maxLength: 20, nullable: false),
                    ScannedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    ProcessingUntilUtc = table.Column<DateTime>(type: "TEXT", nullable: true),
                    ErganiProtocol = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    ErganiSubmissionId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: true),
                    ErganiResponseRawJson = table.Column<string>(type: "TEXT", nullable: true),
                    Synced = table.Column<bool>(type: "INTEGER", nullable: false),
                    ReviewRequired = table.Column<bool>(type: "INTEGER", nullable: false),
                    ReviewReason = table.Column<string>(type: "TEXT", nullable: true),
                    SyncedAt = table.Column<DateTime>(type: "TEXT", nullable: true),
                    SyncAttempts = table.Column<int>(type: "INTEGER", nullable: false),
                    LastSyncError = table.Column<string>(type: "TEXT", nullable: true),
                    LateJustification = table.Column<string>(type: "TEXT", maxLength: 3, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PendingSubmissions", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CachedEmployees_CompanyId_BarcodeId",
                table: "CachedEmployees",
                columns: new[] { "CompanyId", "BarcodeId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CachedSchedules_EmployeeId_ScheduleDate",
                table: "CachedSchedules",
                columns: new[] { "EmployeeId", "ScheduleDate" });

            migrationBuilder.CreateIndex(
                name: "IX_CachedUsers_Username",
                table: "CachedUsers",
                column: "Username",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FailedSubmissions_CompanyId",
                table: "FailedSubmissions",
                column: "CompanyId");

            migrationBuilder.CreateIndex(
                name: "IX_FailedSubmissions_Resolved",
                table: "FailedSubmissions",
                column: "Resolved");

            migrationBuilder.CreateIndex(
                name: "IX_LocalSyncChanges_ChangeId",
                table: "LocalSyncChanges",
                column: "ChangeId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_LocalSyncChanges_CompanyId_EntityType_EntityKey",
                table: "LocalSyncChanges",
                columns: new[] { "CompanyId", "EntityType", "EntityKey" });

            migrationBuilder.CreateIndex(
                name: "IX_LocalSyncChanges_Status_CreatedAtUtc",
                table: "LocalSyncChanges",
                columns: new[] { "Status", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_LocalSyncCheckpoints_CompanyId_DeviceId",
                table: "LocalSyncCheckpoints",
                columns: new[] { "CompanyId", "DeviceId" });

            migrationBuilder.CreateIndex(
                name: "IX_PendingSubmissions_ClientEventId",
                table: "PendingSubmissions",
                column: "ClientEventId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PendingSubmissions_Synced",
                table: "PendingSubmissions",
                column: "Synced");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CachedCompanySettings");

            migrationBuilder.DropTable(
                name: "CachedEmployees");

            migrationBuilder.DropTable(
                name: "CachedSchedules");

            migrationBuilder.DropTable(
                name: "CachedUsers");

            migrationBuilder.DropTable(
                name: "FailedSubmissions");

            migrationBuilder.DropTable(
                name: "LocalSyncChanges");

            migrationBuilder.DropTable(
                name: "LocalSyncCheckpoints");

            migrationBuilder.DropTable(
                name: "PendingSubmissions");
        }
    }
}
