using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ErganiManager.Data.Migrations
{
    /// <inheritdoc />
    public partial class InitialSqlServer : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ApiSubmissionLogs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CompanyId = table.Column<int>(type: "int", nullable: false),
                    EmployeeId = table.Column<int>(type: "int", nullable: true),
                    EmployeeIdsJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    SubmissionType = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    RequestPayloadJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ResponseRawJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    SubmissionId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Protocol = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    SubmissionDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                    HttpStatusCode = table.Column<int>(type: "int", nullable: true),
                    Success = table.Column<bool>(type: "bit", nullable: false),
                    ErrorMessage = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    DurationMs = table.Column<long>(type: "bigint", nullable: false),
                    RetryCount = table.Column<int>(type: "int", nullable: false),
                    LastRetryAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    WorkCardId = table.Column<int>(type: "int", nullable: true),
                    ScheduleDate = table.Column<DateOnly>(type: "date", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ApiSubmissionLogs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AppLogs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Level = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Message = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ExceptionDetail = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Timestamp = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UserId = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppLogs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AppSecrets",
                columns: table => new
                {
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Value = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppSecrets", x => x.Name);
                });

            migrationBuilder.CreateTable(
                name: "Companies",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    TaxId = table.Column<string>(type: "nvarchar(9)", maxLength: 9, nullable: false),
                    ErganiUsername = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    ErganiPasswordEncrypted = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ErganiUsertype = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    ErganiBaseUrl = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    DailyOvertimeThresholdHours = table.Column<double>(type: "float", nullable: false),
                    EarlyClockInBlockMinutes = table.Column<int>(type: "int", nullable: false),
                    EarlyDepartureAlertMinutes = table.Column<int>(type: "int", nullable: false),
                    EarlyClockInWarningMinutes = table.Column<int>(type: "int", nullable: false),
                    EarlyClockOutWarningMinutes = table.Column<int>(type: "int", nullable: false),
                    ShortClockInOutAlertEnabled = table.Column<bool>(type: "bit", nullable: false),
                    ShortClockInOutAlertMinutes = table.Column<int>(type: "int", nullable: false),
                    RepeatedClockInAlertEnabled = table.Column<bool>(type: "bit", nullable: false),
                    RepeatedClockInAlertMinutes = table.Column<int>(type: "int", nullable: false),
                    BlockClockInWithoutSchedule = table.Column<bool>(type: "bit", nullable: false),
                    BlockClockInOnRestOrAbsentDay = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    OfficialHolidayDatesJson = table.Column<string>(type: "nvarchar(max)", nullable: false, defaultValue: "[]"),
                    AlertEvents = table.Column<int>(type: "int", nullable: false),
                    ClockInAlertMinutes = table.Column<int>(type: "int", nullable: false),
                    AlertEmailEnabled = table.Column<bool>(type: "bit", nullable: false),
                    AlertNotificationEnabled = table.Column<bool>(type: "bit", nullable: false),
                    AutoRetryFailedSubmissions = table.Column<bool>(type: "bit", nullable: false),
                    AlertEmailRecipients = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    SmtpHost = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    SmtpPort = table.Column<int>(type: "int", nullable: true),
                    SmtpUser = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    SmtpPasswordEncrypted = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    SmtpUseTls = table.Column<bool>(type: "bit", nullable: false),
                    Logo = table.Column<byte[]>(type: "varbinary(max)", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Companies", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EmailLogs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CompanyId = table.Column<int>(type: "int", nullable: false),
                    EventCode = table.Column<int>(type: "int", nullable: false),
                    Title = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    Subject = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    Recipients = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Body = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ErrorMessage = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    SentAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmailLogs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EmployeeImports",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CompanyId = table.Column<int>(type: "int", nullable: false),
                    FileName = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    ImportedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ImportedByUserId = table.Column<int>(type: "int", nullable: false),
                    TotalRows = table.Column<int>(type: "int", nullable: false),
                    SuccessCount = table.Column<int>(type: "int", nullable: false),
                    ErrorCount = table.Column<int>(type: "int", nullable: false),
                    ErrorDetailsJson = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EmployeeImports", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ErganiImportLogs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CompanyId = table.Column<int>(type: "int", nullable: false),
                    ImportedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ImportedBy = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    FileName = table.Column<string>(type: "nvarchar(260)", maxLength: 260, nullable: false),
                    Origin = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    FromDate = table.Column<DateOnly>(type: "date", nullable: false),
                    ToDate = table.Column<DateOnly>(type: "date", nullable: false),
                    EmployeeCount = table.Column<int>(type: "int", nullable: false),
                    ScheduleDays = table.Column<int>(type: "int", nullable: false),
                    OvertimeRecords = table.Column<int>(type: "int", nullable: false),
                    HolidayDays = table.Column<int>(type: "int", nullable: false),
                    SkippedRows = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ErganiImportLogs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "LeaveTypeConfigurations",
                columns: table => new
                {
                    Code = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    IsHourly = table.Column<bool>(type: "bit", nullable: false),
                    IsPaid = table.Column<bool>(type: "bit", nullable: false),
                    PaymentCategory = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false, defaultValue: ""),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LeaveTypeConfigurations", x => x.Code);
                });

            migrationBuilder.CreateTable(
                name: "LicenseSessions",
                columns: table => new
                {
                    MachineCode = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    MachineName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Licensee = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    StartedUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastSeenUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LicenseSessions", x => x.MachineCode);
                });

            migrationBuilder.CreateTable(
                name: "NotificationLogs",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CompanyId = table.Column<int>(type: "int", nullable: false),
                    EventCode = table.Column<int>(type: "int", nullable: false),
                    Title = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Message = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    IsRead = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NotificationLogs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "OfficialHolidayDefinitions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    CountryCode = table.Column<string>(type: "nvarchar(2)", maxLength: 2, nullable: false),
                    Source = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    IsCustom = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastSyncedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OfficialHolidayDefinitions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ReportDefinitions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CompanyId = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    SourceEntity = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    ColumnsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    FiltersJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CreatedByUserId = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    IsShared = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportDefinitions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ScheduleChangeHistory",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    EmployeeId = table.Column<int>(type: "int", nullable: false),
                    ScheduleDate = table.Column<DateOnly>(type: "date", nullable: false),
                    ChangeSource = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    PreviousSnapshotJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    NewWorkType = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    NewPeriodsJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ChangedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScheduleChangeHistory", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ScheduleCloneBatches",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CompanyId = table.Column<int>(type: "int", nullable: false),
                    SourceEmployeeId = table.Column<int>(type: "int", nullable: false),
                    SourceEmployeeName = table.Column<string>(type: "nvarchar(250)", maxLength: 250, nullable: false),
                    PerformedBy = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    FirstDate = table.Column<DateOnly>(type: "date", nullable: false),
                    LastDate = table.Column<DateOnly>(type: "date", nullable: false),
                    DayCount = table.Column<int>(type: "int", nullable: false),
                    IsWholePeriod = table.Column<bool>(type: "bit", nullable: false),
                    DatesJson = table.Column<string>(type: "nvarchar(max)", nullable: false, defaultValue: "[]"),
                    TargetEmployeeIdsJson = table.Column<string>(type: "nvarchar(max)", nullable: false, defaultValue: "[]"),
                    TargetNames = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    EntriesWritten = table.Column<int>(type: "int", nullable: false),
                    ReplacedEntries = table.Column<int>(type: "int", nullable: false),
                    ReplacedSubmittedEntries = table.Column<int>(type: "int", nullable: false),
                    ReplacedOvertimeEntries = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                    OvertimeSnapshotJson = table.Column<string>(type: "nvarchar(max)", nullable: false, defaultValue: "[]"),
                    IncludesHolidays = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                    CopiedLeaveEntries = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                    ReplacedLeaveEntries = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                    LeaveSnapshotJson = table.Column<string>(type: "nvarchar(max)", nullable: false, defaultValue: "[]"),
                    SnapshotJson = table.Column<string>(type: "nvarchar(max)", nullable: false, defaultValue: "[]"),
                    UndoneAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UndoneBy = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScheduleCloneBatches", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Branches",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CompanyId = table.Column<int>(type: "int", nullable: false),
                    BranchNumber = table.Column<int>(type: "int", nullable: false),
                    Address = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    SepeServiceCode = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    OaedServiceCode = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    ActivityCode = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    KallikratisMunicipalCode = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    WeatherShowTemperature = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    WeatherShowCondition = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    WeatherShowHumidity = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    WeatherShowWind = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    WeatherShowFeelsLike = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    WeatherShowLocation = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    WeatherManualAddress = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    WeatherLatitude = table.Column<double>(type: "float", nullable: true),
                    WeatherLongitude = table.Column<double>(type: "float", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Branches", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Branches_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TerminalAnnouncements",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CompanyId = table.Column<int>(type: "int", nullable: false),
                    Message = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TerminalAnnouncements", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TerminalAnnouncements_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Employees",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    CompanyId = table.Column<int>(type: "int", nullable: false),
                    BranchId = table.Column<int>(type: "int", nullable: false),
                    FirstName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    LastName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    TaxId = table.Column<string>(type: "nvarchar(9)", maxLength: 9, nullable: false),
                    SocialSecurityNumber = table.Column<string>(type: "nvarchar(11)", maxLength: 11, nullable: false),
                    BarcodeId = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    ProfessionCode = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false),
                    WeeklyWorkdays = table.Column<int>(type: "int", nullable: false),
                    FatherName = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    MotherName = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    BirthDate = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    Sex = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Nationality = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    MaritalStatus = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    NumberOfChildren = table.Column<int>(type: "int", nullable: true),
                    IdentityDocumentType = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    IdentityDocumentNumber = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    EmploymentStartDate = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    EmploymentClassification = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ExperienceYears = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    EmploymentRelationship = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    EmploymentStatus = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    WeeklyHours = table.Column<double>(type: "float", nullable: true),
                    WorkScheduleDescription = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    BreakDescription = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    EducationLevel = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    DigitalTimeOrganization = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    FullEmploymentHours = table.Column<double>(type: "float", nullable: true),
                    BreakMinutes = table.Column<int>(type: "int", nullable: true),
                    BreakWithinWorkingHours = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    UsesDigitalWorkCard = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    FlexibleScheduleMinutes = table.Column<int>(type: "int", nullable: true),
                    LastModifiedDate = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    NormalDailyHours = table.Column<double>(type: "float", nullable: false, defaultValue: 8.0),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Employees", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Employees_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_Employees_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Users",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    Username = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    PasswordHash = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Role = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    CompanyId = table.Column<int>(type: "int", nullable: true),
                    BranchId = table.Column<int>(type: "int", nullable: true),
                    AllowedMenus = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CanSaveCredentials = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastLoginAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Users", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Users_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_Users_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "Leaves",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    EmployeeId = table.Column<int>(type: "int", nullable: false),
                    BranchId = table.Column<int>(type: "int", nullable: false),
                    LeaveDate = table.Column<DateOnly>(type: "date", nullable: false),
                    LeaveTypeCode = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    StartTime = table.Column<TimeOnly>(type: "time", nullable: true),
                    EndTime = table.Column<TimeOnly>(type: "time", nullable: true),
                    DeclaredStartTime = table.Column<TimeOnly>(type: "time", nullable: true),
                    DeclaredEndTime = table.Column<TimeOnly>(type: "time", nullable: true),
                    ReferenceYear = table.Column<int>(type: "int", nullable: true),
                    EntitledDays = table.Column<int>(type: "int", nullable: true),
                    Comments = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    SubmittedToErgani = table.Column<bool>(type: "bit", nullable: false),
                    SubmissionId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Protocol = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    ResponseRawJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    RequestPayloadJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    SubmittedDate = table.Column<DateOnly>(type: "date", nullable: true),
                    HttpStatusCode = table.Column<int>(type: "int", nullable: true),
                    LastError = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Leaves", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Leaves_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_Leaves_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Overtimes",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    EmployeeId = table.Column<int>(type: "int", nullable: false),
                    BranchId = table.Column<int>(type: "int", nullable: false),
                    OvertimeDate = table.Column<DateOnly>(type: "date", nullable: false),
                    StartTime = table.Column<TimeOnly>(type: "time", nullable: false),
                    EndTime = table.Column<TimeOnly>(type: "time", nullable: false),
                    Justification = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    WeeklyWorkdaysNumber = table.Column<int>(type: "int", nullable: false),
                    AseeApproval = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    IsCancelled = table.Column<bool>(type: "bit", nullable: false),
                    SubmittedToErgani = table.Column<bool>(type: "bit", nullable: false),
                    SubmissionId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Protocol = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    ResponseRawJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    RequestPayloadJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    SubmittedDate = table.Column<DateOnly>(type: "date", nullable: true),
                    HttpStatusCode = table.Column<int>(type: "int", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Overtimes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Overtimes_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_Overtimes_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Schedules",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    EmployeeId = table.Column<int>(type: "int", nullable: false),
                    BranchId = table.Column<int>(type: "int", nullable: false),
                    ScheduleDate = table.Column<DateOnly>(type: "date", nullable: false),
                    WorkType = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ScheduleType = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Source = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    StartTime = table.Column<TimeOnly>(type: "time", nullable: true),
                    EndTime = table.Column<TimeOnly>(type: "time", nullable: true),
                    SubmittedToErgani = table.Column<bool>(type: "bit", nullable: false),
                    HasPendingChange = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                    PendingPreviousSnapshotJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    SubmissionId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Protocol = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Comments = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Schedules", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Schedules_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_Schedules_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WorkCards",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    EmployeeId = table.Column<int>(type: "int", nullable: false),
                    BranchId = table.Column<int>(type: "int", nullable: false),
                    MovementType = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    MovementDateTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                    SubmissionDate = table.Column<DateOnly>(type: "date", nullable: false),
                    LateJustification = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    IsAutomatic = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                    SubmittedToErgani = table.Column<bool>(type: "bit", nullable: false),
                    SubmissionId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Protocol = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    ResponseRawJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    WasEarlyDeparture = table.Column<bool>(type: "bit", nullable: false),
                    EarlyDepartureMinutes = table.Column<int>(type: "int", nullable: true),
                    EmailAlertSent = table.Column<bool>(type: "bit", nullable: false),
                    EmailAlertSentAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    WasBlockedEarlyAttempt = table.Column<bool>(type: "bit", nullable: false),
                    BlockedAttemptTime = table.Column<DateTime>(type: "datetime2", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkCards", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WorkCards_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_WorkCards_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ScheduleWorkingPeriods",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ScheduleId = table.Column<int>(type: "int", nullable: false),
                    PeriodNumber = table.Column<int>(type: "int", nullable: false),
                    StartTime = table.Column<TimeOnly>(type: "time", nullable: false),
                    EndTime = table.Column<TimeOnly>(type: "time", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScheduleWorkingPeriods", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ScheduleWorkingPeriods_Schedules_ScheduleId",
                        column: x => x.ScheduleId,
                        principalTable: "Schedules",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ApiSubmissionLogs_CompanyId",
                table: "ApiSubmissionLogs",
                column: "CompanyId");

            migrationBuilder.CreateIndex(
                name: "IX_ApiSubmissionLogs_SubmissionDate",
                table: "ApiSubmissionLogs",
                column: "SubmissionDate");

            migrationBuilder.CreateIndex(
                name: "IX_AppLogs_Timestamp",
                table: "AppLogs",
                column: "Timestamp");

            migrationBuilder.CreateIndex(
                name: "IX_Branches_CompanyId_BranchNumber",
                table: "Branches",
                columns: new[] { "CompanyId", "BranchNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Companies_TaxId",
                table: "Companies",
                column: "TaxId");

            migrationBuilder.CreateIndex(
                name: "IX_EmailLogs_CompanyId_CreatedAt",
                table: "EmailLogs",
                columns: new[] { "CompanyId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeImports_CompanyId",
                table: "EmployeeImports",
                column: "CompanyId");

            migrationBuilder.CreateIndex(
                name: "IX_Employees_BranchId",
                table: "Employees",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_Employees_CompanyId_BarcodeId",
                table: "Employees",
                columns: new[] { "CompanyId", "BarcodeId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Employees_TaxId",
                table: "Employees",
                column: "TaxId");

            migrationBuilder.CreateIndex(
                name: "IX_Leaves_BranchId",
                table: "Leaves",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_Leaves_EmployeeId_LeaveDate",
                table: "Leaves",
                columns: new[] { "EmployeeId", "LeaveDate" });

            migrationBuilder.CreateIndex(
                name: "IX_OfficialHolidayDefinitions_Date",
                table: "OfficialHolidayDefinitions",
                column: "Date",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Overtimes_BranchId",
                table: "Overtimes",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_Overtimes_EmployeeId",
                table: "Overtimes",
                column: "EmployeeId");

            migrationBuilder.CreateIndex(
                name: "IX_ReportDefinitions_CompanyId",
                table: "ReportDefinitions",
                column: "CompanyId");

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleChangeHistory_EmployeeId_ScheduleDate_ChangedAtUtc",
                table: "ScheduleChangeHistory",
                columns: new[] { "EmployeeId", "ScheduleDate", "ChangedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleCloneBatches_CompanyId",
                table: "ScheduleCloneBatches",
                column: "CompanyId");

            migrationBuilder.CreateIndex(
                name: "IX_Schedules_BranchId",
                table: "Schedules",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_Schedules_EmployeeId_ScheduleDate",
                table: "Schedules",
                columns: new[] { "EmployeeId", "ScheduleDate" });

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleWorkingPeriods_ScheduleId_PeriodNumber",
                table: "ScheduleWorkingPeriods",
                columns: new[] { "ScheduleId", "PeriodNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TerminalAnnouncements_CompanyId_IsActive_ExpiresAtUtc",
                table: "TerminalAnnouncements",
                columns: new[] { "CompanyId", "IsActive", "ExpiresAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Users_BranchId",
                table: "Users",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_Users_CompanyId",
                table: "Users",
                column: "CompanyId");

            migrationBuilder.CreateIndex(
                name: "IX_Users_Username",
                table: "Users",
                column: "Username",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorkCards_BranchId",
                table: "WorkCards",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_WorkCards_EmployeeId_MovementDateTime",
                table: "WorkCards",
                columns: new[] { "EmployeeId", "MovementDateTime" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ApiSubmissionLogs");

            migrationBuilder.DropTable(
                name: "AppLogs");

            migrationBuilder.DropTable(
                name: "AppSecrets");

            migrationBuilder.DropTable(
                name: "EmailLogs");

            migrationBuilder.DropTable(
                name: "EmployeeImports");

            migrationBuilder.DropTable(
                name: "ErganiImportLogs");

            migrationBuilder.DropTable(
                name: "Leaves");

            migrationBuilder.DropTable(
                name: "LeaveTypeConfigurations");

            migrationBuilder.DropTable(
                name: "LicenseSessions");

            migrationBuilder.DropTable(
                name: "NotificationLogs");

            migrationBuilder.DropTable(
                name: "OfficialHolidayDefinitions");

            migrationBuilder.DropTable(
                name: "Overtimes");

            migrationBuilder.DropTable(
                name: "ReportDefinitions");

            migrationBuilder.DropTable(
                name: "ScheduleChangeHistory");

            migrationBuilder.DropTable(
                name: "ScheduleCloneBatches");

            migrationBuilder.DropTable(
                name: "ScheduleWorkingPeriods");

            migrationBuilder.DropTable(
                name: "TerminalAnnouncements");

            migrationBuilder.DropTable(
                name: "Users");

            migrationBuilder.DropTable(
                name: "WorkCards");

            migrationBuilder.DropTable(
                name: "Schedules");

            migrationBuilder.DropTable(
                name: "Employees");

            migrationBuilder.DropTable(
                name: "Branches");

            migrationBuilder.DropTable(
                name: "Companies");
        }
    }
}
