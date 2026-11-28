using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErganiManager.Core.Interfaces;
using ErganiManager.Core.Models;
using ErganiManager.UI.Services;
using ErganiManager.Data;
using ErganiManager.ErganiApi.Services;
using ErganiManager.LocalCache;
using Microsoft.EntityFrameworkCore;

namespace ErganiManager.UI.ViewModels;

public partial class WorkCardHistoryViewModel : ViewModelBase, IAdminSectionViewModel
{
    private readonly IWorkCardHistoryService _historyService;
    private readonly IEmployeeService _employeeService;
    private readonly IBranchService _branchService;
    private readonly IErganiDocumentService _documentService;
    private readonly ErganiRetryService _retryService;
    private readonly WorkCardLogRetryService _logRetryService;
    private readonly IErganiPortalService _portalService;
    private readonly IConnectionStateService _connectionState;
    private UserSession? _session;
    private Task _filtersLoadTask = Task.CompletedTask;

    /// <summary>Raised when a PDF or Excel file has been saved successfully.</summary>
    public event Action<string, string>? FileSaved;

    public ObservableCollection<WorkCardHistoryDto> Records { get; } = new();

    public ObservableCollection<EmployeeDto> AvailableEmployees { get; } = new();
    public ObservableCollection<EmployeeDto> FilteredEmployees { get; } = new();

    [ObservableProperty]
    private string _employeeSearchText = string.Empty;

    [ObservableProperty]
    private bool _isEmployeeDropdownOpen;

    partial void OnEmployeeSearchTextChanged(string value)
    {
        RefreshFilteredEmployees();
        IsEmployeeDropdownOpen = !string.IsNullOrWhiteSpace(value);
    }

    partial void OnFilterEmployeeChanged(EmployeeDto? value)
    {
        // Keep the search query empty after selection so reopening the picker shows
        // every company employee, rather than filtering the list to "All employees".
        if (value is not null)
        {
            IsEmployeeDropdownOpen = false;
            if (!string.IsNullOrEmpty(EmployeeSearchText))
                EmployeeSearchText = string.Empty;
        }
    }

    private void RefreshFilteredEmployees()
    {
        var query = EmployeeSearchText?.Trim();
        var matches = string.IsNullOrWhiteSpace(query)
            ? AvailableEmployees.ToList()
            : AvailableEmployees.Where(e =>
                    e is not null &&
                    ((!string.IsNullOrWhiteSpace(e.FullName) &&
                      e.DisplayName.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                     (!string.IsNullOrWhiteSpace(e.TaxId) && e.TaxId.Contains(query, StringComparison.OrdinalIgnoreCase))) ||
                     e.Id.ToString().Contains(query, StringComparison.Ordinal)))
                .ToList();

        FilteredEmployees.Clear();
        foreach (var employee in matches)
            FilteredEmployees.Add(employee);
    }

    public ObservableCollection<BranchDto> AvailableBranches { get; } = new();

    [ObservableProperty]
    private bool _hasActiveCompany;

    [ObservableProperty]
    private string _noCompanyMessage = string.Empty;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty] private bool _isResponseOpen;
    [ObservableProperty] private string _responseTitle = string.Empty;
    [ObservableProperty] private string _responseText = string.Empty;

    // --------------------------------------------------------------------
    // Filters
    //
    // Avalonia DatePicker.SelectedDate uses DateTimeOffset?.
    // Keep these properties as DateTimeOffset? so no converter is required.
    // --------------------------------------------------------------------

    [ObservableProperty]
    private DateTimeOffset? _filterFromDate =
        new DateTimeOffset(DateTime.Today.AddDays(-0));

    [ObservableProperty]
    private DateTimeOffset? _filterToDate =
        new DateTimeOffset(DateTime.Today);

    [ObservableProperty]
    private EmployeeDto? _filterEmployee;

    [ObservableProperty]
    private BranchDto? _filterBranch;

    [ObservableProperty]
    private bool _filterEarlyDepartureOnly;

    [ObservableProperty]
    private bool _showOnlyAttention;

    public WorkCardHistoryViewModel(
        IWorkCardHistoryService historyService,
        IEmployeeService employeeService,
        IBranchService branchService,
        IErganiDocumentService documentService,
        IConnectionStateService connectionState,
        ErganiRetryService retryService,
        WorkCardLogRetryService logRetryService,
        IErganiPortalService portalService,
        ILocalizationService localization,
        ErganiManager.UI.Services.CompanyLogoService logo)
    : base(localization, logo)
    {
        _historyService = historyService;
        _employeeService = employeeService;
        _branchService = branchService;
        _documentService = documentService;
        _connectionState = connectionState;
        _retryService = retryService;
        _logRetryService = logRetryService;
        _portalService = portalService;
        _portalService.Progress += message =>
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() => StatusMessage = message);
        };
        _retryService.QueuedScanUpdated += OnQueuedScanUpdated;
    }

    public void Initialize(UserSession session)
    {
        _session = session;

        HasActiveCompany = session.CompanyId.HasValue;

        NoCompanyMessage = session.CompanyId.HasValue
            ? string.Empty
            : Loc["Vm.Select a company first (Super Admin: pick a company from the Companies tab)."];

        _filtersLoadTask = HasActiveCompany
            ? LoadFiltersAsync()
            : Task.CompletedTask;
    }

    /// <summary>
    /// Called by the shell whenever the Work Cards form becomes active.
    /// Waits for employee/branch filters to initialize before loading the results.
    /// </summary>
    public async Task LoadOnFormSelectedAsync()
    {
        ShowOnlyAttention = false;
        if (!HasActiveCompany)
            return;

        await _filtersLoadTask;
        await LoadAsync();
    }

    /// <summary>Opens the Ergani Work Cards page, logs in, fills today's date in both fields and searches.</summary>
    [RelayCommand]
    private async Task OpenErganiWorkCardsPortalAsync()
    {
        if (_session?.CompanyId is not int companyId)
        {
            StatusMessage = Loc["Vm.Select a company first."];
            return;
        }

        StatusMessage = Loc["Vm.Opening the Ergani Work Cards portal…"];
        try
        {
            StatusMessage = await _portalService.OpenWorkCardsAsync(companyId, DateOnly.FromDateTime(DateTime.Today));
        }
        catch (Exception ex)
        {
            StatusMessage = $"❌ {ex.GetType().Name}: {ex.GetBaseException().Message}";
        }
    }

    private async Task LoadFiltersAsync()
    {
        if (_session?.CompanyId is not int companyId)
            return;

        var employees =
            await _employeeService
                .GetByCompanyAsync(companyId, activeOnly: false);

        AvailableEmployees.Clear();

        AvailableEmployees.Add(
            new EmployeeDto
            {
                Id = 0,
                FirstName = Loc["Vm.All Employees"],
                LastName = string.Empty
            });

        foreach (var employee in employees)
            AvailableEmployees.Add(employee);

        RefreshFilteredEmployees();

        var branches =
            await _branchService
                .GetByCompanyAsync(companyId);

        AvailableBranches.Clear();

        AvailableBranches.Add(
            new BranchDto
            {
                Id = 0,
                Name = Loc["Vm.All Branches"]
            });

        foreach (var branch in branches)
            AvailableBranches.Add(branch);

        FilterEmployee = AvailableEmployees[0];
        FilterBranch = AvailableBranches[0];

        StatusMessage =
            Loc["Vm.Set filters and press Load to view records."];

        // Do not automatically load records.
        // Records are loaded only when the user presses Load.
    }

    /// <summary>Loads the work-card records that need administrator attention.</summary>
    public async Task OpenForAttentionAsync(int? employeeId = null, DateOnly? workDate = null)
    {
        await _filtersLoadTask;
        var date = workDate ?? DateOnly.FromDateTime(DateTime.Today);
        FilterFromDate = new DateTimeOffset((workDate.HasValue ? date : date.AddDays(-30)).ToDateTime(TimeOnly.MinValue));
        FilterToDate = new DateTimeOffset(date.ToDateTime(TimeOnly.MaxValue));
        FilterEmployee = employeeId.HasValue
            ? AvailableEmployees.FirstOrDefault(e => e.Id == employeeId.Value) ?? AvailableEmployees.FirstOrDefault()
            : AvailableEmployees.FirstOrDefault();
        FilterBranch = AvailableBranches.FirstOrDefault();
        ShowOnlyAttention = true;
        await LoadAsync();
    }

    [RelayCommand]
    private void ExportToExcel()
    {
        if (!Records.Any())
        {
            StatusMessage =
                Loc["Vm.No records to export — apply filters and load first."];

            return;
        }

        try
        {
            var folder =
                Environment.GetFolderPath(
                    Environment.SpecialFolder.Desktop);

            var filePath =
                ExcelImportExportService.ExportWorkCardHistory(
                    Records.ToList(),
                    folder);

            var message = string.Format(Loc["Vm.✅ Exported to Desktop: {0}"], Path.GetFileName(filePath));
            StatusMessage = message;
            FileSaved?.Invoke(message, filePath);
        }
        catch (Exception ex)
        {
            StatusMessage =
                string.Format(Loc["Vm.❌ Export failed: {0}"], ex.Message);
        }
    }

    [RelayCommand]
    private void ShowResponseFor(WorkCardHistoryDto record)
    {
        if (string.IsNullOrWhiteSpace(record.ResponseRawJson)) { StatusMessage = Loc["Vm.No stored Ergani response is available for this record."]; return; }
        ResponseTitle = string.Format(Loc["Vm.Ergani Response — {0}"], record.EmployeeFullName); ResponseText = record.ResponseRawJson; IsResponseOpen = true;
    }

    [RelayCommand] private void CloseResponse() => IsResponseOpen = false;

    [RelayCommand]
    private async Task DownloadPdfAsync(WorkCardHistoryDto record)
    {
        if (_session?.CompanyId is not int companyId || string.IsNullOrWhiteSpace(record.Protocol)) { StatusMessage = Loc["Vm.A protocol is required before downloading the PDF."]; return; }
        try
        {
            var bytes = await _documentService.DownloadPdfAsync(companyId, "Documents/WRKCardSE", record.Protocol, record.SubmissionDate);
            var folder = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            var safeName = string.Join("_", record.EmployeeFullName.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
            var path = Path.Combine(folder, $"Ergani_WorkCard_{safeName}_{record.MovementDateTime:yyyyMMdd_HHmmss}_{record.Protocol}.pdf");
            await File.WriteAllBytesAsync(path, bytes);
            var message = string.Format(Loc["Vm.✅ PDF saved to Desktop: {0}"], Path.GetFileName(path));
            StatusMessage = message;
            FileSaved?.Invoke(message, path);
        }
        catch (Exception ex) { StatusMessage = string.Format(Loc["Vm.❌ PDF download failed: {0}"], ex.Message); }
    }


    [RelayCommand]
    private void SelectAllRetryable()
    {
        var retryable = Records.Where(r => r.CanRetry).ToList();
        if (retryable.Count == 0)
            return;

        var selectAll = retryable.Any(r => !r.IsSelected);
        foreach (var row in retryable)
            row.IsSelected = selectAll;

        StatusMessage = selectAll
            ? string.Format(Loc["Vm.Selected {0} retryable work card(s)."], retryable.Count)
            : Loc["Vm.Retry selection cleared."];
    }

    /// <summary>
    /// Records an administrator's decision not to submit selected chronology-conflict rows.
    /// Rows are retained in the local cache for audit; protocol-bearing rows are never changed.
    /// </summary>
    [RelayCommand]
    private async Task MarkSelectedReviewedDoNotSubmitAsync()
    {
        var selected = Records.Where(r => r.IsSelected && r.ReviewRequired).ToList();
        if (selected.Count == 0)
        {
            StatusMessage = "Select one or more records marked for manual review first.";
            return;
        }

        using var cache = LocalCacheDbContextFactory.Create();
        var changed = 0;
        var protectedCount = 0;

        foreach (var row in selected)
        {
            if (row.LocalPendingId is int pendingId)
            {
                var item = await cache.PendingSubmissions.FindAsync(pendingId);
                if (item == null || (item.Synced && !item.ReviewRequired)) continue;
                if (!string.IsNullOrWhiteSpace(item.ErganiProtocol))
                {
                    protectedCount++;
                    continue;
                }

                item.Synced = true; // resolved from the retry queue, not deleted
                item.SyncedAt = DateTime.UtcNow;
                item.ProcessingUntilUtc = null;
                item.LastSyncError = "Administrator reviewed the chronology conflict and chose not to submit this scan.";
                item.ReviewRequired = false;
                changed++;
            }
            else if (row.LocalFailedId is int failedId)
            {
                var item = await cache.FailedSubmissions.FindAsync(failedId);
                if (item == null || item.Resolved) continue;
                if (!string.IsNullOrWhiteSpace(item.ResolvedProtocol))
                {
                    protectedCount++;
                    continue;
                }

                item.Resolved = true; // retained as an audit record
                item.ResolvedAt = DateTime.UtcNow;
                item.LastRetryError = "Administrator reviewed the chronology conflict and chose not to submit this scan.";
                item.ReviewRequired = false;
                changed++;
            }
        }

        await cache.SaveChangesAsync();
        await LoadAsync();

        StatusMessage = $"Marked {changed} record(s) as reviewed — not submitted. "
            + (protectedCount > 0 ? $"{protectedCount} protocol-bearing record(s) were protected and left unchanged." : string.Empty);
    }

    [RelayCommand]
    private async Task MarkReviewedDoNotSubmitRecordAsync(WorkCardHistoryDto record)
    {
        if (record == null || !record.ReviewRequired)
            return;

        foreach (var row in Records)
            row.IsSelected = false;
        record.IsSelected = true;
        await MarkSelectedReviewedDoNotSubmitAsync();
    }

    [RelayCommand]
    private async Task RetryReviewedRecordAsync(WorkCardHistoryDto record)
    {
        if (record == null || !record.ReviewRequired || !record.CanRetry)
            return;

        foreach (var row in Records)
            row.IsSelected = false;
        record.IsSelected = true;
        await RetrySelectedAsync();
    }

    [RelayCommand]
    private async Task RetrySelectedAsync()
    {
        if (_session?.CompanyId is not int companyId)
            return;

        var selected = Records.Where(r => r.IsSelected && r.CanRetry).ToList();
        if (selected.Count == 0)
        {
            StatusMessage = Loc["Vm.Select one or more failed/waiting work cards first."];
            return;
        }

        StatusMessage = string.Format(Loc["Vm.Retry sending {0} work card(s)..."], selected.Count);
        var success = 0;
        var failed = 0;

        try
        {
            // Current offline scans live in PendingSubmissions. Retry exactly the
            // rows selected by the operator rather than waking the entire queue.
            var pendingIds = selected
                .Where(r => r.LocalPendingId.HasValue)
                .Select(r => r.LocalPendingId!.Value)
                .ToList();

            if (pendingIds.Count > 0)
            {
                var pendingResults = await _retryService.RetryPendingAsync(pendingIds);
                foreach (var result in pendingResults)
                {
                    if (result.Success)
                    {
                        success++;
                        StatusMessage = string.IsNullOrWhiteSpace(result.Protocol)
                            ? string.Format(Loc["Vm.Successfully sent pending scan #{0}."], result.PendingId)
                            : string.Format(Loc["Vm.Successfully sent pending scan #{0} — Protocol: {1}"], result.PendingId, result.Protocol);
                    }
                    else
                    {
                        failed++;
                        StatusMessage = string.Format(Loc["Vm.Retry failed for pending scan #{0}: {1}"], result.PendingId, result.Error);
                    }
                }
            }

            // WorkCards that exist but were not accepted by Ergani are retried using
            // the same in-place API-log retry mechanism used by Submission Log.
            var workCardIds = selected
                .Where(r => r.Id > 0 && !r.SubmittedToErgani && !r.IsLocalPending)
                .Select(r => r.Id)
                .ToList();

            if (workCardIds.Count > 0)
            {
                await using var db = new AppDbContext(_retryConnectionOptions());
                var logIds = await db.ApiSubmissionLogs
                    .Where(l => l.CompanyId == companyId &&
                                l.WorkCardId.HasValue &&
                                workCardIds.Contains(l.WorkCardId.Value) &&
                                l.SubmissionType == "WorkCard" &&
                                !l.Success)
                    .Select(l => l.Id)
                    .ToListAsync();

                if (logIds.Count > 0)
                {
                    var results = await _logRetryService.RetryAsync(logIds);
                    success += results.Count(r => r.Status == LogRetryStatus.Succeeded);
                    failed += results.Count(r => r.Status == LogRetryStatus.Failed);
                }
            }

            // Legacy failures are retried only by this explicit selected-ID path.
            // This is the administrator's deliberate override of the automatic pause.
            var failedIds = selected
                .Where(r => r.LocalFailedId.HasValue)
                .Select(r => r.LocalFailedId!.Value)
                .ToList();
            if (failedIds.Count > 0)
            {
                await _retryService.RetryFailedManuallyAsync(companyId, failedIds);
                StatusMessage = $"Manual retry attempted for {failedIds.Count} selected failed record(s). Check the updated status and protocol in the history.";
            }

            await LoadAsync();
            foreach (var row in Records)
                row.IsSelected = false;

            if (success > 0 || failed > 0)
                StatusMessage = string.Format(Loc["Vm.Retry finished: {0} successfully sent, {1} failed."], success, failed);
        }
        catch (Exception ex)
        {
            StatusMessage = string.Format(Loc["Vm.❌ Retry failed: {0}"], ex.Message);
        }
    }

    private DbContextOptions<AppDbContext> _retryConnectionOptions() => _historyDbOptions();

    private DbContextOptions<AppDbContext> _historyDbOptions()
    {
        // Use the same configured provider/options as the history service.
        // IConnectionStateService is intentionally not exposed by that service,
        // so resolve it from the current app connection state via the constructor below.
        return _connectionState.GetDbOptions();
    }

    private async Task RefreshAfterQueuedSendAsync(string employeeName, string? protocol)
    {
        await LoadAsync();
        StatusMessage = string.IsNullOrWhiteSpace(protocol)
            ? string.Format(Loc["Vm.✅ Successfully sent {0}."], employeeName)
            : string.Format(Loc["Vm.✅ Successfully sent {0} — Protocol: {1}"], employeeName, protocol);
    }

    private void OnQueuedScanUpdated(object? sender, QueuedScanUpdate update)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            var row = Records.FirstOrDefault(r => r.LocalPendingId == update.PendingId);
            if (row == null)
                return;

            row.RetryAttempts = update.Attempts;
            row.RetryError = update.Error;

            if (update.Status == QueuedScanStatus.Sent)
            {
                row.IsLocalPending = false;
                row.SubmittedToErgani = true;
                row.Protocol = update.Protocol;
                _ = RefreshAfterQueuedSendAsync(row.EmployeeFullName, update.Protocol);
            }
            else if (update.Status == QueuedScanStatus.Waiting)
            {
                StatusMessage = string.Format(Loc["Vm.⏳ Retry sending {0} — attempt {1}"], row.EmployeeFullName, update.Attempts) +
                                (string.IsNullOrWhiteSpace(update.Error) ? "..." : $": {update.Error}");
            }
            else
            {
                row.IsLocalPending = false;
                row.IsLocalFailed = true;
                StatusMessage = string.Format(Loc["Vm.❌ Ergani rejected {0}: {1}"], row.EmployeeFullName, update.Error);
            }
        });
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        if (_session?.CompanyId is not int companyId)
            return;

        IsLoading = true;
        StatusMessage = string.Empty;

        try
        {
            /*
             * DatePicker returns DateTimeOffset?.
             *
             * We are interested in the calendar date selected by
             * the user, not the UTC timestamp.
             */
            var fromDate =
                (FilterFromDate ?? DateTimeOffset.Now.AddDays(-0))
                .Date;

            var toDate =
                (FilterToDate ?? DateTimeOffset.Now)
                .Date;

            /*
             * Protect against an inverted date range.
             */
            if (toDate < fromDate)
            {
                toDate = fromDate;
            }

            var filter = new WorkCardHistoryFilter
            {
                FromDate = DateOnly.FromDateTime(fromDate),

                ToDate = DateOnly.FromDateTime(toDate),

                EmployeeId =
                    FilterEmployee?.Id == 0
                        ? null
                        : FilterEmployee?.Id,

                BranchId =
                    FilterBranch?.Id == 0
                        ? null
                        : FilterBranch?.Id,

                EarlyDepartureOnly =
                    FilterEarlyDepartureOnly
                        ? true
                        : null
            };

            var results =
                await _historyService
                    .GetAsync(companyId, filter)
                    .ConfigureAwait(false);

            // Dashboard / Daily Status shortcuts show only records that can still require
            // action: review-paused, waiting, failed, or otherwise not submitted.
            if (ShowOnlyAttention)
                results = results.Where(r => r.ReviewRequired || r.CanRetry).ToList();

            await Avalonia.Threading.Dispatcher.UIThread
                .InvokeAsync(() =>
                {
                    Records.Clear();

                    foreach (var record in results)
                        Records.Add(record);
                });

            var reviewCount = results.Count(r => r.ReviewRequired);
            StatusMessage = ShowOnlyAttention
                ? $"Showing {results.Count} record(s) that need attention. {reviewCount} require chronology review. Select a record and choose Submit / Retry or Mark reviewed — do not submit."
                : reviewCount > 0
                    ? $"⚠️ {reviewCount} attendance record(s) paused for manual review because another event for the same employee/workday has an Ergani protocol. Check the Ergani portal and response before choosing Retry or Mark reviewed — do not submit."
                    : results.Count == 1000
                    ? Loc["Vm.Showing first 1,000 records — narrow the date range for more precision."]
                    : string.Format(Loc["Vm.{0} record(s) found."], results.Count);
        }
        catch (Exception ex)
        {
            StatusMessage = $"❌ {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }
}