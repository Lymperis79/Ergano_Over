using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErganiManager.Core.Interfaces;
using ErganiManager.Core.Services;
using ErganiManager.Core.Models;
using ErganiManager.Data;
using ErganiManager.Data.Entities;
using ErganiManager.ErganiApi.Services;
using ErganiManager.LocalCache;
using ErganiManager.LocalCache.Entities;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;

namespace ErganiManager.UI.ViewModels;

public partial class ScanResultRow : ObservableObject
{
    public DateTime ScannedAt { get; init; }

    public string EmployeeName { get; init; } =
        string.Empty;

    public string MovementType { get; init; } =
        string.Empty;

    /// <summary>Id of the locally queued scan this row stands for (null if it was never queued).</summary>
    public int? PendingId { get; init; }

    /// <summary>True while the scan is still waiting to be delivered to Ergani.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusIcon))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private bool _isPending;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusIcon))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private bool _success;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private string _protocol = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private string _errorDescription = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private int _retryAttempts;

    public string TimeText =>
        ScannedAt.ToString("HH:mm:ss");

    public string MovementIcon =>
        MovementType == "Arrival"
            ? "🟢"
            : "🔴";

    public string StatusIcon =>
        IsPending
            ? "⏳"
            : Success
                ? "✅"
                : "❌";

    public string StatusText =>
        IsPending
            ? (RetryAttempts > 0
                ? string.Format(Tr.Loc["Vm.Retrying to Ergani — attempt {0}"], RetryAttempts) +
                  (string.IsNullOrEmpty(ErrorDescription) ? "…" : $" ({ErrorDescription})")
                : (string.IsNullOrEmpty(ErrorDescription)
                    ? Tr.Loc["Vm.Sending to Ergani in the background…"]
                    : string.Format(Tr.Loc["Vm.Waiting — will retry automatically ({0})"], ErrorDescription)))
            : Success
                ? string.Format(Tr.Loc["Vm.Protocol: {0}"], Protocol)
                : ErrorDescription;
}

/// <summary>
/// Parsed data from an Ergani scanner string such as:
///
/// ergInm:XXXX;In:XXXX;afm:XXXX;id:XXXX
/// </summary>
public sealed class ErganiScanData
{
    public string? ErgInm { get; init; }

    public string? In { get; init; }

    public string? Afm { get; init; }

    public string? Id { get; init; }
}

public partial class WorkCardScanViewModel :
    ViewModelBase,
    IAdminSectionViewModel
{
    private readonly IWorkCardSubmitter _workCardSubmitter;
    private readonly ErganiRetryService _retryService;
    private readonly IConnectionStateService _connectionState;
    private readonly ICompanyService _companyService;
    private readonly ICompanyContext _companyContext;
    private readonly WorkCardIntervalAlertService _intervalAlerts;

    private UserSession? _session;

    /*
     * The last failed submission is kept here so that the retry
     * dialog can submit exactly the same employee/movement again.
     */
    private WorkCardSubmissionRequest? _retryRequest;
    private bool _retryIsBusinessError;

    private static readonly TimeSpan ScanCooldown =
        TimeSpan.FromSeconds(20);

    private readonly Dictionary<string, DateTime> _lastScanTime =
        new();

    public ObservableCollection<ScanResultRow> RecentScans { get; } =
        new();

    public ObservableCollection<CompanyDto> AvailableCompanies { get; } =
        new();

    [ObservableProperty]
    private CompanyDto? _selectedCompany;

    /*
     * The main AdminShell is the source of truth for the company.
     *
     * Therefore the scan window displays the selected company but
     * does not independently switch companies.
     */
    [ObservableProperty]
    private bool _canChangeCompany;

    /*
     * Ergani f_aitiologia codes.
     *
     * 001 = Problem with electricity / telecommunications
     * 002 = Problem with employer systems
     * 003 = Problem connecting to ERGANI
     */
    public ObservableCollection<LocalizedCodeOption> AvailableAitiologiai { get; }

    [ObservableProperty] private bool _hasActiveCompany;
    [ObservableProperty] private string _noCompanyMessage = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSubmit))]
    private string _barcodeInput = string.Empty;

    public bool CanSubmit =>
        !IsProcessing && !string.IsNullOrWhiteSpace(BarcodeInput);
    [ObservableProperty] private bool _isArrival = true;
    public bool IsDeparture
    {
        get => !IsArrival;
        set
        {
            if (value) IsArrival = false;
        }
    }
    partial void OnIsArrivalChanged(bool value) => OnPropertyChanged(nameof(IsDeparture));

    [ObservableProperty] private bool _autoDetect = true;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSubmit))]
    private bool _isProcessing;

    /*
     * Manual date/time override.
     * Only used when AutoDetect = false.
     */
    [ObservableProperty] private DateTimeOffset? _movementDate = DateTimeOffset.Now;

    [ObservableProperty] private TimeSpan? _movementTime = DateTime.Now.TimeOfDay;

    /// <summary>Ergani f_aitiologia code sent when a manual card is more than 10 minutes late.</summary>
    [ObservableProperty] private string? _manualLateReason = "002";

    /// <summary>Switching to a manual card starts from the current date and time, not from the
    /// moment this window was created.</summary>
    partial void OnAutoDetectChanged(bool value)
    {
        if (!value) SetManualTimeToNow();
    }

    [RelayCommand]
    private void SetManualTimeToNow()
    {
        MovementDate = DateTimeOffset.Now;
        MovementTime = new TimeSpan(DateTime.Now.Hour, DateTime.Now.Minute, 0);
    }

    /*
     * Normal response
     */
    [ObservableProperty] private string _responseTitle = string.Empty;
    [ObservableProperty] private string _responseDetail = string.Empty;
    [ObservableProperty] private bool _responseSuccess;
    [ObservableProperty] private bool _hasResponse;

    /*
     * Retry dialog
     */
    [ObservableProperty] private bool _isRetryDialogOpen;

    [ObservableProperty] private string _retryEmployeeName = string.Empty;

    [ObservableProperty] private string _retryMovementType = string.Empty;

    [ObservableProperty] private DateTime _retryDateTime;

    [ObservableProperty] private string? _retryAitiologia;

    public WorkCardScanViewModel(
        IWorkCardSubmitter workCardSubmitter,
        ErganiRetryService retryService,
        IConnectionStateService connectionState,
        ICompanyService companyService,
        ICompanyContext companyContext,
        WorkCardIntervalAlertService intervalAlerts,
        ILocalizationService localization,
        ErganiManager.UI.Services.CompanyLogoService logo)
    : base(localization, logo)
    {
        _workCardSubmitter = workCardSubmitter;
        _retryService = retryService;
        _retryService.QueuedScanUpdated += OnQueuedScanUpdated;
        _connectionState = connectionState;
        _companyService = companyService;
        _companyContext = companyContext;
        _intervalAlerts = intervalAlerts;
        AvailableAitiologiai = AitiologiaOptions.Create(Loc);

        /*
         * If the company is changed from the main AdminShell,
         * immediately update the company displayed in this window.
         */
        _companyContext.CompanyChanged +=
            OnCompanyContextChanged;
    }

    public void Initialize(UserSession session)
    {
        /*
         * The AdminShell passes a company-scoped session here.
         */
        _session = session;

        var companyId =
            session.CompanyId ??
            _companyContext.ActiveCompanyId;

        HasActiveCompany =
            companyId.HasValue;

        NoCompanyMessage =
            companyId.HasValue
                ? string.Empty
                : Loc["Vm.Select a company first."];

        /*
         * The company ComboBox is a display of the main
         * window's selected company.
         */
        CanChangeCompany = false;

        /*
         * Load the company list asynchronously.
         */
        _ = LoadCompaniesAsync(companyId);
    }

    private async Task LoadCompaniesAsync(
        int? selectedCompanyId)
    {
        try
        {
            var companies =
                await _companyService
                    .GetAllAsync()
                    .ConfigureAwait(false);

            var activeCompanies =
                companies
                    .Where(c => c.IsActive)
                    .ToList();

            await Avalonia.Threading.Dispatcher.UIThread
                .InvokeAsync(() =>
                {
                    AvailableCompanies.Clear();

                    foreach (var company in activeCompanies)
                    {
                        AvailableCompanies.Add(company);
                    }

                    /*
                     * First priority:
                     * company passed by the AdminShell.
                     */
                    if (selectedCompanyId.HasValue)
                    {
                        SelectedCompany =
                            AvailableCompanies.FirstOrDefault(
                                c => c.Id ==
                                     selectedCompanyId.Value);
                    }

                    /*
                     * Second priority:
                     * currently active company in ICompanyContext.
                     */
                    if (SelectedCompany == null)
                    {
                        var activeId =
                            _companyContext.ActiveCompanyId;

                        if (activeId.HasValue)
                        {
                            SelectedCompany =
                                AvailableCompanies.FirstOrDefault(
                                    c => c.Id == activeId.Value);
                        }
                    }

                    /*
                     * If there is exactly one active company,
                     * show it automatically.
                     */
                    if (SelectedCompany == null &&
                        AvailableCompanies.Count == 1)
                    {
                        SelectedCompany =
                            AvailableCompanies[0];
                    }

                    HasActiveCompany =
                        SelectedCompany != null;

                    NoCompanyMessage =
                        SelectedCompany != null
                            ? string.Empty
                            : Loc["Vm.Select a company first."];
                });
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(
                ex,
                "Failed to load companies for barcode scan window");

            await Avalonia.Threading.Dispatcher.UIThread
                .InvokeAsync(() =>
                {
                    AvailableCompanies.Clear();
                    SelectedCompany = null;
                    HasActiveCompany = false;

                    NoCompanyMessage =
                        Loc["Vm.Unable to load companies."];
                });
        }
    }

    private void OnCompanyContextChanged(
        object? sender,
        EventArgs e)
    {
        var companyId =
            _companyContext.ActiveCompanyId;

        if (!companyId.HasValue)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                SelectedCompany = null;
                HasActiveCompany = false;
                NoCompanyMessage =
                    Loc["Vm.Select a company first."];
            });

            return;
        }

        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            var company =
                AvailableCompanies.FirstOrDefault(
                    c => c.Id == companyId.Value);

            if (company == null)
            {
                /*
                 * The company list may still be loading.
                 * Load it again.
                 */
                _ = LoadCompaniesAsync(companyId);
                return;
            }

            SelectedCompany = company;
            HasActiveCompany = true;
            NoCompanyMessage = string.Empty;

            /*
             * Keep the session used by this window synchronized
             * with the main window.
             */
            if (_session != null)
            {
                _session =
                    new UserSession
                    {
                        UserId = _session.UserId,
                        Username = _session.Username,
                        Role = _session.Role,

                        CompanyId = company.Id,
                        CompanyName = company.Name,

                        BranchId = null,
                        BranchName = null,

                        IsOfflineSession =
                            _session.IsOfflineSession
                    };
            }
        });
    }

    partial void OnSelectedCompanyChanged(
        CompanyDto? value)
    {
        HasActiveCompany =
            value != null;

        NoCompanyMessage =
            value != null
                ? string.Empty
                : Loc["Vm.Select a company first."];
    }

    // ────────────────────────────────────────────────────────────────────────
    // SCAN PARSING
    // ────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Accepts:
    ///
    /// xxxx
    ///
    /// or:
    ///
    /// ergInm:xxxx;In:xxxx;afm:xxxx;id:xxxx
    ///
    /// Returns the normalized AFM when the input represents an AFM.
    /// </summary>
    private static string? ExtractAfm(
        string input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return null;

        var value =
            input.Trim();

        /*
         * Plain AFM.
         */
        if (IsValidAfm(value))
            return value;

        /*
         * Ergani scanner format.
         */
        var parsed =
            ParseErganiScanString(value);

        if (parsed == null)
            return null;

        if (IsValidAfm(parsed.Afm))
            return parsed.Afm;

        return null;
    }

    private static bool IsValidAfm(
        string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return false;

        var digits =
            new string(
                value
                    .Where(char.IsDigit)
                    .ToArray());

        return digits.Length == 9;
    }

    /// <summary>
    /// Parses the scanner string:
    ///
    /// ergInm:xxxx;
    /// In:xxxx;
    /// afm:xxxx;
    /// id:xxxx
    ///
    /// into a small strongly typed object.
    /// </summary>
    private static ErganiScanData? ParseErganiScanString(
        string input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return null;

        if (!input.Contains(':'))
            return null;

        var values =
            new Dictionary<string, string>(
                StringComparer.OrdinalIgnoreCase);

        var parts =
            input.Split(
                ';',
                StringSplitOptions.RemoveEmptyEntries);

        foreach (var part in parts)
        {
            var separator =
                part.IndexOf(':');

            if (separator <= 0)
                continue;

            var key =
                part[..separator]
                    .Trim();

            var value =
                part[(separator + 1)..]
                    .Trim();

            if (string.IsNullOrWhiteSpace(key))
                continue;

            values[key] = value;
        }

        if (values.Count == 0)
            return null;

        values.TryGetValue(
            "ergInm",
            out var ergInm);

        values.TryGetValue(
            "In",
            out var firstName);

        values.TryGetValue(
            "afm",
            out var afm);

        values.TryGetValue(
            "id",
            out var id);

        /*
         * If there is no AFM at all, this is not an Ergani
         * employee string for our purposes.
         */
        if (string.IsNullOrWhiteSpace(afm))
            return null;

        return new ErganiScanData
        {
            ErgInm = ergInm,
            In = firstName,
            Afm = NormalizeAfm(afm),
            Id = id
        };
    }

    private static string? NormalizeAfm(
        string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var digits =
            new string(
                value
                    .Where(char.IsDigit)
                    .ToArray());

        if (digits.Length != 9)
            return null;

        /*
         * Preserve leading zeroes.
         */
        return digits.PadLeft(9, '0');
    }

    

    // ────────────────────────────────────────────────────────────────────────
    // SCAN SUBMISSION
    // ────────────────────────────────────────────────────────────────────────

    [RelayCommand]
    private async Task SubmitScanAsync()
    {
        /*
         * Always use the company selected in the main shell/context.
         */
        var companyId =
            SelectedCompany?.Id ??
            _companyContext.ActiveCompanyId;

        if (!companyId.HasValue)
        {
            ShowResponse(
                false,
                Loc["Vm.No Company"],
                Loc["Vm.Select a company before submitting a work card."]);

            return;
        }

        var scanValue =
            BarcodeInput.Trim();

        if (string.IsNullOrWhiteSpace(scanValue))
            return;

        /*
         * Determine whether the input is:
         *
         * 1. plain AFM
         * 2. Ergani serialized string containing AFM
         * 3. barcode
         */
        var afm =
            ExtractAfm(scanValue);

        var isAfmScan =
            afm != null;

        /*
         * Use the normalized AFM as the cooldown key.
         *
         * This means:
         *
         * XXXX
         *
         * and
         *
         * ergInm:...;afm:XXXX;...
         *
         * are considered the same employee scan.
         */
        var cooldownKey =
            isAfmScan
                ? $"AFM:{afm}"
                : $"BARCODE:{scanValue}";

        /*
         * Prevent accidental duplicate scans.
         */
        // (A manual card for a forgotten scan is exempt: arrival and departure are entered back to back.)
        if (AutoDetect && _lastScanTime.TryGetValue(
                cooldownKey,
                out var lastTime))
        {
            var elapsed =
                DateTime.Now - lastTime;

            if (elapsed < ScanCooldown)
            {
                Serilog.Log.Warning(
                    "Blocked scan: Source={ScanSource}, CompanyId={CompanyId}, ScanKey={ScanKey}, AttemptedAction={AttemptedAction}, Reason={Reason}, Time={ScanTime}",
                    "WorkCardScanView", companyId.Value, cooldownKey, AutoDetect ? "Auto-detect" : (IsArrival ? "Arrival" : "Departure"),
                    "Duplicate scan cooldown", DateTime.Now);
                var remaining =
                    (int)Math.Ceiling(
                        (ScanCooldown - elapsed)
                            .TotalSeconds);

                ShowResponse(
                    false,
                    Loc["Vm.⏳ Already Scanned"],
                    Loc["Vm.This employee was scanned"] + $" {(int)elapsed.TotalSeconds}" + Loc["Vm.s ago."] + "\n" +
                    Loc["Vm.Please wait"] + $" {remaining} " + Loc["Vm.more second(s)."]);

                BarcodeInput = string.Empty;

                return;
            }
        }

        IsProcessing = true;
        HasResponse = false;

        try
        {
            CachedEmployee? employee = null;
            using var cache = LocalCacheDbContextFactory.Create();
            

            // Restore the original barcode lookup.
            // This preserves the scan behavior that was working before.
            employee = await cache.CachedEmployees
                .FirstOrDefaultAsync(e =>
                    e.CompanyId == companyId.Value &&
                    e.TaxId == afm &&
                    e.IsActive);

            if (employee == null)
            {
                if (isAfmScan)
                {
                    ShowResponse(
                        false,
                        Loc["Vm.Unknown Employee"],
                        Loc["Vm.No active employee found "] + " " +
                        Loc["Vm.with AFM"] + $" '{afm}' " +
                        Loc["Vm.for the selected company. "]);
                }
                else
                {
                    ShowResponse(
                        false,
                         Loc["Vm.Unknown Badge"],
                        Loc["Vm.No active employee found "] + " " +
                        Loc["Vm.with barcode"] + $" '{scanValue}'.");
                }

                return;
            }

            /*
             * Determine movement.
             */
            string movement;
            DateTime scanTime;

            if (AutoDetect)
            {
                // Arrival or departure is decided below by the shift resolver.
                movement = string.Empty;
                scanTime = DateTime.Now;
            }
            else
            {
                movement =
                    IsArrival
                        ? "Arrival"
                        : "Departure";

                var date =
                    (
                        MovementDate ??
                        DateTimeOffset.Now
                    )
                    .LocalDateTime
                    .Date;

                var time =
                    MovementTime ??
                    DateTime.Now.TimeOfDay;

                scanTime =
                    date + time;

                if (scanTime > DateTime.Now.AddMinutes(1))
                {
                    ShowResponse(false, Loc["Vm.🚫 Time is in the future"],
                        Loc["Vm.The date and time of a manual work card cannot be in the future."]);
                    return;
                }
            }

            // Enforce the same schedule rules as the dedicated barcode terminal.
            // Use the date selected for this scan (not necessarily today's date when
            // the operator is entering a historical/manual movement).
            var companySettings = await cache.CachedCompanySettings.FindAsync(companyId.Value);

            // Match the dedicated Terminal's movement resolution. The local queue is the
            // primary source for offline events, but successful manual Work Card submissions
            // are written directly to the main database and may not exist in PendingSubmissions.
            // Read the latest submitted main-database movement while online so the next
            // auto-detected scan correctly closes a manually submitted arrival.
            string? latestMainMovement = null;
            DateTime? latestMainMovementAt = null;
            if (_connectionState.CurrentState == AppConnectionState.Normal)
            {
                try
                {
                    await using var mainDb = new AppDbContext(_connectionState.GetDbOptions());
                    var latestMainWorkCard = await mainDb.WorkCards
                        .AsNoTracking()
                        .Where(w => w.EmployeeId == employee.Id &&
                                    w.SubmittedToErgani &&
                                    !w.WasBlockedEarlyAttempt)
                        .OrderByDescending(w => w.MovementDateTime)
                        .Select(w => new { w.MovementType, w.MovementDateTime })
                        .FirstOrDefaultAsync();

                    if (latestMainWorkCard != null)
                    {
                        latestMainMovement = latestMainWorkCard.MovementType.ToString();
                        latestMainMovementAt = latestMainWorkCard.MovementDateTime;
                    }
                }
                catch (Exception ex)
                {
                    // Keep scanning available if the main database is momentarily unavailable.
                    // ShiftResolver will still use the persisted local scan queue.
                    Serilog.Log.Warning(ex,
                        "Could not read the latest submitted Work Card before resolving a manual-scan-screen movement.");
                }
            }

            // Movement (when auto-detected) and the governing schedule. For an overnight shift a departure
            // belongs to the schedule of the day the shift started.
            var shift = await ShiftResolver.ResolveAsync(
                cache, employee.Id, scanTime, companySettings?.EarlyClockInBlockMinutes ?? 0,
                AutoDetect ? null : movement,
                latestMainMovement: latestMainMovement,
                latestMainMovementAt: latestMainMovementAt);
            if (AutoDetect) movement = shift.Movement;
            var schedule = shift.Schedule;
            var isOfficialHoliday = movement == "Arrival" &&
                CompanyHolidayCalendar.IsEnabled(companySettings?.OfficialHolidayDatesJson, DateOnly.FromDateTime(scanTime));

            // A departure is never blocked: it closes an arrival that already exists.
            if (!isOfficialHoliday && movement == "Arrival" && schedule != null && schedule.WorkType is 2 or 3 &&
                (companySettings == null || companySettings.BlockClockInOnRestOrAbsentDay))
            {
                var dayType = schedule.WorkType == 2 ? Loc["Vm.rest day"] : Loc["Vm.absence day"];
                LogBlockedScan("WorkCardScanView", employee, companyId.Value, movement,
                    $"Schedule marked as {dayType}", scanTime);
                ShowResponse(false, Loc["Vm.🚫 Scan blocked"],
                    string.Format(Loc["Vm.This date is marked as a {0}. Clock-in and clock-out are not allowed."], dayType));
                return;
            }

            if (!isOfficialHoliday && movement == "Arrival" && schedule == null &&
                companySettings?.BlockClockInWithoutSchedule == true)
            {
                LogBlockedScan("WorkCardScanView", employee, companyId.Value, movement,
                    "Clock-in blocked: no schedule", scanTime);
                ShowResponse(false, Loc["Vm.🚫 Scan blocked"],
                    Loc["Vm.No schedule exists for this date. Clock-in is blocked by the company settings."]);
                return;
            }

            // 0 = option off. Full date-times are compared, so shifts around midnight work.
            if (!isOfficialHoliday && movement == "Arrival" && shift.ShiftStart is { } shiftStart
                && companySettings is { EarlyClockInBlockMinutes: > 0 })
            {
                var earliestAllowed = shiftStart.AddMinutes(-companySettings.EarlyClockInBlockMinutes);
                if (scanTime < earliestAllowed)
                {
                    LogBlockedScan("WorkCardScanView", employee, companyId.Value, movement,
                        $"Clock-in blocked: too early; shift starts {shiftStart:HH:mm}, earliest allowed {earliestAllowed:HH:mm}", scanTime);
                    ShowResponse(false, Loc["Vm.🚫 Too early to clock in"],
                        string.Format(Loc["Vm.Shift starts at {0}. Earliest allowed clock-in is {1}."], shiftStart.ToString("HH:mm"), earliestAllowed.ToString("HH:mm")));
                    return;
                }
            }

            /*
             * Build request once.
             *
             * This same request is reused when Retry is selected.
             */
            var intervalWarning = await _intervalAlerts.EvaluateAndAlertAsync(
                companyId.Value, employee.Id, employee.FullName, employee.TaxId, movement, scanTime);
            var scheduleWarning = await _intervalAlerts.EvaluateScheduleWarningAsync(
                companyId.Value, employee.Id, employee.FullName, employee.TaxId, movement, scanTime,
                shift.ShiftStart, shift.ShiftEnd);
            if (!string.IsNullOrWhiteSpace(scheduleWarning))
                intervalWarning = string.IsNullOrWhiteSpace(intervalWarning)
                    ? scheduleWarning
                    : intervalWarning + Environment.NewLine + scheduleWarning;

            var request =
                new WorkCardSubmissionRequest
                {
                    EmployeeId =
                        employee.Id,

                    CompanyId =
                        companyId.Value,

                    BranchId =
                        employee.BranchId,

                    MovementType =
                        movement,

                    MovementDateTime =
                        scanTime
                };

            var name =
                employee.FullName;

            // Forgotten card entered by hand: sent to Ergani at once so the operator sees the
            // result and the chosen late reason is used (it is not put in the offline queue).
            if (!AutoDetect)
            {
                await SubmitManualCardAsync(request, name, movement, scanTime, intervalWarning);
                BarcodeInput = string.Empty;
                return;
            }

            /*
             * Save-first: record the scan locally and free the scanner at once so the
             * next person can scan. The background service sends it to Ergani and keeps
             * retrying while the connection is down.
             */
            // Durable duplicate prevention: the in-memory cooldown alone is lost on restart.
            // Check every recent queue row, including already-synced rows, so a restart or
            // successful background upload cannot make the same scan immediately repeatable.
            var duplicateSince = scanTime - ScanCooldown;
            var recentDuplicate = await cache.PendingSubmissions.AnyAsync(p =>
                p.CompanyId == companyId.Value &&
                p.EmployeeId == employee.Id &&
                p.ScannedAt >= duplicateSince &&
                p.ScannedAt <= scanTime.AddSeconds(1));

            if (recentDuplicate)
            {
                Serilog.Log.Warning(
                    "Blocked scan: Source={ScanSource}, EmployeeId={EmployeeId}, CompanyId={CompanyId}, Movement={Movement}, Reason={Reason}, Time={ScanTime}",
                    "WorkCardScanView", employee.Id, companyId.Value, movement,
                    "Persistent duplicate scan prevention", scanTime);
                ShowResponse(false, Loc["Vm.⏳ Already Scanned"],
                    Loc["Vm.This employee was scanned recently."] + "\n" +
                    Loc["Vm.Please wait before scanning again."]);
                BarcodeInput = string.Empty;
                return;
            }

            var queued = new PendingSubmission
            {
                EmployeeId = employee.Id,
                CompanyId = companyId.Value,
                BranchId = employee.BranchId,
                EmployeeBarcodeId = employee.BarcodeId,
                MovementType = movement,
                ScannedAt = scanTime,
                Synced = false
            };

            cache.PendingSubmissions.Add(queued);

            await cache.SaveChangesAsync();

            // Write a visible API-log row immediately, even if the PC has no internet.
            // The actual sender reuses this WorkCard and updates the linked log with Ergani's
            // final response, instead of making the offline attempt invisible.
            await TryCreateQueuedWorkCardLogAsync(
                employee.Id, companyId.Value, employee.BranchId, movement, scanTime);

            _retryService.TriggerNow();

            ShowResponse(
                true,
                $"✅ {(movement == "Arrival" ? Loc[L.Arrival] : Loc[L.Departure]).ToUpper()} — {name}",
                Loc["Vm.Saved — sending to Ergani in the background."] + "\n" +
                string.Format(Loc["Vm.Time:          {0}"], scanTime.ToString("HH:mm:ss dd/MM/yyyy")) +
                (string.IsNullOrWhiteSpace(intervalWarning) ? string.Empty : "\n⚠️ " + intervalWarning));

            RecentScans.Insert(
                0,
                new ScanResultRow
                {
                    ScannedAt = scanTime,
                    EmployeeName = name,
                    MovementType = movement,
                    PendingId = queued.Id,
                    IsPending = true   // updated automatically when the background send finishes
                });

            ClearRetryState();

            while (RecentScans.Count > 50)
            {
                RecentScans.RemoveAt(
                    RecentScans.Count - 1);
            }

            _lastScanTime[cooldownKey] =
                DateTime.Now;

            BarcodeInput =
                string.Empty;
        }
        catch (Exception ex)
        {
            ShowResponse(
                false,
                Loc["Vm.Error"],
                ex.Message);
        }
        finally
        {
            IsProcessing = false;
        }
    }

    // ────────────────────────────────────────────────────────────────────────
    // RETRY
    // ────────────────────────────────────────────────────────────────────────

    private async Task TryCreateQueuedWorkCardLogAsync(
        int employeeId, int companyId, int branchId, string movement, DateTime scanTime)
    {
        try
        {
            await using var db = new AppDbContext(_connectionState.GetDbOptions());
            var movementType = movement == "Arrival"
                ? ErganiManager.Data.Entities.MovementType.Arrival
                : ErganiManager.Data.Entities.MovementType.Departure;
            var from = scanTime.AddSeconds(-1);
            var to = scanTime.AddSeconds(1);

            var card = await db.WorkCards.FirstOrDefaultAsync(w =>
                w.EmployeeId == employeeId &&
                w.MovementType == movementType &&
                w.MovementDateTime >= from &&
                w.MovementDateTime <= to);

            if (card == null)
            {
                card = new WorkCard
                {
                    EmployeeId = employeeId,
                    BranchId = branchId,
                    MovementType = movementType,
                    MovementDateTime = scanTime,
                    SubmissionDate = DateOnly.FromDateTime(scanTime.Date),
                    SubmittedToErgani = false,
                    CreatedAt = DateTime.UtcNow
                };
                db.WorkCards.Add(card);
                await db.SaveChangesAsync();
            }

            var log = await db.ApiSubmissionLogs.FirstOrDefaultAsync(l =>
                l.WorkCardId == card.Id && l.SubmissionType == "WorkCard");

            if (log == null)
            {
                log = new ApiSubmissionLog
                {
                    CompanyId = companyId,
                    EmployeeId = employeeId,
                    SubmissionType = "WorkCard",
                    WorkCardId = card.Id,
                    SubmissionDate = DateTime.UtcNow
                };
                db.ApiSubmissionLogs.Add(log);
            }

            if (log.Success)
                return;

            // Do not replace a real failed API attempt with a synthetic
            // queuedOffline payload. The failed request/response, HTTP status,
            // duration and original error are the audit details administrators
            // need in API Log and for a later manual retry.
            //
            // A placeholder is created only when no API attempt/log existed
            // (for example, a scan queued while the main API was unavailable).
            if (string.IsNullOrWhiteSpace(log.RequestPayloadJson))
            {
                log.RequestPayloadJson = System.Text.Json.JsonSerializer.Serialize(new
                {
                    queuedOffline = true,
                    employeeId,
                    companyId,
                    branchId,
                    movement,
                    movementDateTime = scanTime
                });
                log.ErrorMessage = "Saved locally; queued and awaiting automatic submission.";
            }

            log.Success = false;
            log.Protocol = null;
            log.SubmissionId = null;
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            // The local cache remains authoritative if the main database is unavailable too.
            Serilog.Log.Warning(ex,
                "Could not create the initial API log for queued work card. EmployeeId={EmployeeId}, ScanTime={ScanTime}",
                employeeId, scanTime);
        }
    }

    private async Task SubmitManualCardAsync(
        WorkCardSubmissionRequest request, string name, string movement, DateTime scanTime, string? intervalWarning)
    {
        var isLate = DateTime.Now - scanTime > WorkCardLogRetryService.OnTimeWindow;

        if (isLate && string.IsNullOrWhiteSpace(ManualLateReason))
        {
            ShowResponse(false, Loc["Vm.Reason Required"], Loc["Vm.Please select an Ergani justification code."]);
            return;
        }

        // An empty reason means "on time": Ergani gets an empty f_aitiologia.
        var reason = isLate ? ManualLateReason! : string.Empty;
        var result = await _workCardSubmitter.SubmitAsync(request, reason);

        if (result.Success)
        {
            ShowResponse(
                true,
                $"✅ {(movement == "Arrival" ? Loc[L.Arrival] : Loc[L.Departure]).ToUpper()} — {name}",
                string.Format(Loc["Vm.Protocol:      {0}"], result.Protocol) + "\n" +
                string.Format(Loc["Vm.Time:          {0}"], scanTime.ToString("HH:mm:ss dd/MM/yyyy")) +
                (isLate ? "\n" + string.Format(Loc["Vm.Reason:        {0}"], reason) : string.Empty) +
                (string.IsNullOrWhiteSpace(intervalWarning) ? string.Empty : "\n⚠️ " + intervalWarning));

            RecentScans.Insert(0, new ScanResultRow
            {
                ScannedAt = scanTime,
                EmployeeName = name,
                MovementType = movement,
                Success = true,
                Protocol = result.Protocol ?? string.Empty
            });

            while (RecentScans.Count > 50)
                RecentScans.RemoveAt(RecentScans.Count - 1);

            ClearRetryState();
        }
        else
        {
            ShowResponse(
                false,
                string.Format(Loc["Vm.❌ Failed — {0}"], name),
                result.ErrorMessage ?? Loc["Vm.Ergani rejected the retry submission."]);

            // The retry dialog lets the operator pick a reason and send the same card again.
            _retryIsBusinessError = result.IsBusinessError;
            OpenRetryDialog(request, name, movement, scanTime);
        }
    }

    private void OpenRetryDialog(
        WorkCardSubmissionRequest request,
        string employeeName,
        string movementType,
        DateTime movementDateTime)
    {
        _retryRequest =
            request;

        RetryEmployeeName =
            employeeName;

        RetryMovementType =
            movementType;

        RetryDateTime =
            movementDateTime;

        RetryAitiologia =
            AvailableAitiologiai
                .FirstOrDefault()?.Code;

        IsRetryDialogOpen =
            true;
    }

    [RelayCommand]
    private void CloseRetryDialog()
    {
        ClearRetryState();
    }

    [RelayCommand]
    private async Task SubmitRetryAsync()
    {
        if (_retryRequest == null)
        {
            IsRetryDialogOpen =
                false;

            ShowResponse(
                false,
                Loc["Vm.Retry Error"],
                Loc["Vm.There is no failed submission available to retry."]);

            return;
        }

        if (string.IsNullOrWhiteSpace(
                RetryAitiologia))
        {
            ShowResponse(
                false,
                Loc["Vm.Reason Required"],
                Loc["Vm.Please select an Ergani justification code."]);

            return;
        }

        IsProcessing =
            true;

        try
        {
            var request =
                _retryRequest;

            // A transport/service failure is not retried directly from the dialog.
            // Persist it in the same durable queue used by automatic scans, together
            // with the operator-selected reason, then let ErganiRetryService deliver it.
            if (!_retryIsBusinessError)
            {
                await QueueManualRetryAsync(request, RetryAitiologia!);
                return;
            }

            var result =
                await _workCardSubmitter
                    .SubmitAsync(
                        request,
                        RetryAitiologia);

            if (result.Success)
            {
                ShowResponse(
                    true,
                    string.Format(Loc["Vm.✅ Retry Successful — {0}"], RetryEmployeeName),
                    string.Format(Loc["Vm.Protocol:      {0}"], result.Protocol) + "\n" +
                    string.Format(Loc["Vm.Submission ID: {0}"], result.SubmissionId) + "\n" +
                    string.Format(Loc["Vm.Time:          {0}"], request.MovementDateTime.ToString("HH:mm:ss dd/MM/yyyy")) + "\n" +
                    string.Format(Loc["Vm.Reason:        {0}"], RetryAitiologia));

                RecentScans.Insert(
                    0,
                    new ScanResultRow
                    {
                        ScannedAt =
                            request.MovementDateTime,

                        EmployeeName =
                            RetryEmployeeName,

                        MovementType =
                            RetryMovementType,

                        Success =
                            true,

                        Protocol =
                            result.Protocol ??
                            string.Empty
                    });

                while (RecentScans.Count > 50)
                {
                    RecentScans.RemoveAt(
                        RecentScans.Count - 1);
                }

                ClearRetryState();
            }
            else
            {
                var error =
                    result.ErrorMessage ??
                    Loc["Vm.Ergani rejected the retry submission."];

                ShowResponse(
                    false,
                    string.Format(Loc["Vm.❌ Retry Failed — {0}"], RetryEmployeeName),
                    error);

                IsRetryDialogOpen =
                    true;
            }
        }
        catch (Exception ex)
        {
            ShowResponse(
                false,
                Loc["Vm.Retry Error"],
                ex.Message);

            IsRetryDialogOpen =
                true;
        }
        finally
        {
            IsProcessing =
                false;
        }
    }

    private async Task QueueManualRetryAsync(
        WorkCardSubmissionRequest request, string justification)
    {
        using var cache = LocalCacheDbContextFactory.Create();
        var employee = await cache.CachedEmployees
            .FirstOrDefaultAsync(e => e.Id == request.EmployeeId);

        if (employee == null || string.IsNullOrWhiteSpace(employee.BarcodeId))
            throw new InvalidOperationException(
                Loc["Vm.Employee barcode ID is missing. The manual scan cannot be queued."]);

        var from = request.MovementDateTime.AddSeconds(-1);
        var to = request.MovementDateTime.AddSeconds(1);
        var queued = await cache.PendingSubmissions.FirstOrDefaultAsync(p =>
            p.CompanyId == request.CompanyId &&
            p.EmployeeId == request.EmployeeId &&
            p.MovementType == request.MovementType &&
            p.ScannedAt >= from && p.ScannedAt <= to);

        if (queued == null)
        {
            queued = new PendingSubmission
            {
                EmployeeId = request.EmployeeId,
                CompanyId = request.CompanyId,
                BranchId = request.BranchId,
                EmployeeBarcodeId = employee.BarcodeId,
                MovementType = request.MovementType,
                ScannedAt = request.MovementDateTime,
                Synced = false,
                LateJustification = justification
            };
            cache.PendingSubmissions.Add(queued);
        }
        else
        {
            if (queued.Synced || !string.IsNullOrWhiteSpace(queued.ErganiProtocol))
                throw new InvalidOperationException(
                    Loc["Vm.This movement has already been acknowledged by Ergani."]);
            queued.LateJustification = justification;
            queued.LastSyncError = null;
            queued.ProcessingUntilUtc = null;
        }

        await cache.SaveChangesAsync();

        await TryCreateQueuedWorkCardLogAsync(
            request.EmployeeId, request.CompanyId, request.BranchId,
            request.MovementType, request.MovementDateTime);

        RecentScans.Insert(0, new ScanResultRow
        {
            PendingId = queued.Id,
            ScannedAt = request.MovementDateTime,
            EmployeeName = RetryEmployeeName,
            MovementType = request.MovementType,
            IsPending = true
        });
        while (RecentScans.Count > 50)
            RecentScans.RemoveAt(RecentScans.Count - 1);

        ShowResponse(
            false,
            string.Format(Loc["Vm.⏳ Saved locally — awaiting Ergani submission — {0}"], RetryEmployeeName),
            Loc["Vm.The manual clock-in/out and selected reason have been saved locally. Ergani will be retried automatically when the connection is available."]);

        ClearRetryState();
        _retryService.TriggerNow();
    }

    private void ClearRetryState()
    {
        _retryRequest =
            null;
        _retryIsBusinessError = false;

        RetryEmployeeName =
            string.Empty;

        RetryMovementType =
            string.Empty;

        RetryDateTime =
            default;

        RetryAitiologia =
            null;

        IsRetryDialogOpen =
            false;
    }

    // ────────────────────────────────────────────────────────────────────────
    // RESPONSE / HISTORY
    // ────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Called (from the background sender's thread) when a queued scan is delivered, rejected
    /// or is still waiting. Updates the matching row in the recent-scans list in place.
    /// </summary>
    private void OnQueuedScanUpdated(object? sender, QueuedScanUpdate update)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            var row = RecentScans.FirstOrDefault(r => r.PendingId == update.PendingId);
            if (row == null) return;

            row.RetryAttempts = update.Attempts;

            switch (update.Status)
            {
                case QueuedScanStatus.Sent:
                    row.IsPending = false;
                    row.Success = true;
                    row.ErrorDescription = string.Empty;
                    row.Protocol = update.Protocol ?? string.Empty;
                    break;

                case QueuedScanStatus.Rejected:
                    row.IsPending = false;
                    row.Success = false;
                    row.ErrorDescription = update.Error ?? Loc["Vm.Rejected by Ergani."];
                    break;

                default: // Waiting
                    row.IsPending = true;
                    row.ErrorDescription = update.Error ?? string.Empty;
                    break;
            }

            // Keep the big message at the top in step when it belongs to the latest scan.
            if (RecentScans.Count > 0 && ReferenceEquals(RecentScans[0], row))
            {
                var title = $"{(row.MovementType == "Arrival" ? Loc[L.Arrival] : Loc[L.Departure]).ToUpper()} — {row.EmployeeName}";

                if (update.Status == QueuedScanStatus.Sent)
                    ShowResponse(
                        true,
                        string.Format(Loc["Vm.✅ {0} — Successfully sent"], title),
                        string.Format(Loc["Vm.Protocol:      {0}"], row.Protocol) + "\n" +
                        string.Format(Loc["Vm.Time:          {0}"], row.ScannedAt.ToString("HH:mm:ss dd/MM/yyyy")));
                else if (update.Status == QueuedScanStatus.Waiting)
                    ShowResponse(
                        false,
                        string.Format(Loc["Vm.⏳ Retry sending — {0}"], row.EmployeeName),
                        string.Format(Loc["Vm.Attempt:       {0}"], row.RetryAttempts) + "\n" +
                        Loc["Vm.Status:        Waiting for Ergani / internet"] + "\n" +
                        (string.IsNullOrWhiteSpace(row.ErrorDescription) ? string.Empty : string.Format(Loc["Vm.Reason:        {0}"], row.ErrorDescription)));
                else
                    ShowResponse(
                        false,
                        string.Format(Loc["Vm.❌ Failed — {0}"], row.EmployeeName),
                        row.ErrorDescription);
            }
        });
    }

    private void ShowResponse(
        bool success,
        string title,
        string detail)
    {
        ResponseSuccess =
            success;

        ResponseTitle =
            title;

        ResponseDetail =
            detail;

        HasResponse =
            true;
    }

    [RelayCommand]
    private void ClearResponse()
    {
        HasResponse =
            false;

        BarcodeInput =
            string.Empty;
    }

    [RelayCommand]
    private void ClearHistory()
    {
        RecentScans.Clear();
    }
    private static void LogBlockedScan(
        string source, CachedEmployee employee, int companyId,
        string attemptedAction, string reason, DateTime scanTime)
    {
        // Audit-only. Blocked scans must never create a PendingSubmission.
        Serilog.Log.Warning(
            "Blocked scan: Source={ScanSource}, EmployeeId={EmployeeId}, EmployeeName={EmployeeName}, Barcode={Barcode}, CompanyId={CompanyId}, AttemptedAction={AttemptedAction}, Reason={Reason}, Time={ScanTime}",
            source, employee.Id, employee.FullName, employee.BarcodeId, companyId,
            attemptedAction, reason, scanTime);
    }

}