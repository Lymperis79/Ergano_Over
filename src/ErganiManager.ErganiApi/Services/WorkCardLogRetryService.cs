using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ErganiManager.Core.Interfaces;
using ErganiManager.Data;
using ErganiManager.ErganiApi.Models;
using ErganiManager.LocalCache;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ErganiManager.ErganiApi.Services;

public enum LogRetryStatus { Succeeded, Failed, Skipped }

public record LogRetryResult(int LogId, LogRetryStatus Status, string? Message);

public record LogRetryUpdate(int LogId, LogRetryStatus Status, string? Message, int RetryCount = 0, string? Protocol = null);

/// <summary>
/// Manual retry of work cards that failed to upload, driven from the API Log page.
///
/// Rules:
///  * The failed ApiSubmissionLog row is UPDATED IN PLACE — no new log line is created,
///    whether the retry succeeds or fails again. RetryCount / LastRetryAt track the attempts.
///  * The original movement timestamp in the stored request payload determines whether
///    f_aitiologia is required. Retry time and ApiSubmissionLog.SubmissionDate must never
///    change the original clock-in/out timing:
///      - movement within the on-time window (default 10 minutes) → f_aitiologia is EMPTY
///      - movement older than the on-time window                  → the selected justification is sent
///  * When a retry succeeds the matching WorkCard record is marked as submitted.
/// </summary>
public class WorkCardLogRetryService
{
    /// <summary>Raised whenever a manual API-log retry changes state.</summary>
    public event EventHandler<LogRetryUpdate>? RetryUpdated;

    private void Notify(int logId, LogRetryStatus status, string? message, int retryCount = 0, string? protocol = null)
    {
        try { RetryUpdated?.Invoke(this, new LogRetryUpdate(logId, status, message, retryCount, protocol)); }
        catch (Exception ex) { _logger.LogWarning(ex, "API-log retry notification failed."); }
    }

    // One retry batch at a time, so a double-click can never send the same card twice.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    private static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true };

    private static readonly TimeSpan DelayBetweenCalls = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Ergani's on-time window, measured from the first attempt. Configurable in
    /// Administration (default 10 minutes); read on every use so a change applies immediately.
    /// </summary>
    public static TimeSpan OnTimeWindow => ErganiManager.Core.Services.RoundingSettingsService.Active.OnTimeWindow;

    /// <summary>Used when the caller does not pick a code. 002 = problem with employer systems.</summary>
    public const string DefaultLateJustification = AitiologiaCodes.EmployerSystemUnavailable;

    private readonly IErganiClient _erganiClient;
    private readonly ICredentialProtector _credentialProtector;
    private readonly IConnectionStateService _connectionState;
    private readonly ILogger<WorkCardLogRetryService> _logger;

    public WorkCardLogRetryService(
        IErganiClient erganiClient,
        ICredentialProtector credentialProtector,
        IConnectionStateService connectionState,
        ILogger<WorkCardLogRetryService> logger)
    {
        _erganiClient = erganiClient;
        _credentialProtector = credentialProtector;
        _connectionState = connectionState;
        _logger = logger;
    }

    /// <param name="lateJustificationCode">
    /// f_aitiologia code (001/002/003) sent for movements whose original clock time is
    /// more than the configured on-time window in the past.
    /// </param>
    public async Task<IReadOnlyList<LogRetryResult>> RetryAsync(
        IEnumerable<int> logIds, string? lateJustificationCode = null, CancellationToken ct = default)
    {
        var lateCode = string.IsNullOrWhiteSpace(lateJustificationCode)
            ? DefaultLateJustification
            : lateJustificationCode.Trim();

        var ids = logIds.Distinct().ToList();
        var results = new List<LogRetryResult>();
        if (ids.Count == 0) return results;

        await Gate.WaitAsync(ct);
        try
        {
            await using var db = new AppDbContext(_connectionState.GetDbOptions());

            for (var i = 0; i < ids.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                results.Add(await RetryOneAsync(db, ids[i], lateCode, ct));

                if (i < ids.Count - 1)
                    await Task.Delay(DelayBetweenCalls, ct);
            }
        }
        finally
        {
            Gate.Release();
        }

        return results;
    }

    private async Task<LogRetryResult> RetryOneAsync(AppDbContext db, int logId, string lateCode, CancellationToken ct)
    {
        var log = await db.ApiSubmissionLogs.FirstOrDefaultAsync(l => l.Id == logId, ct);

        if (log == null)
            return new(logId, LogRetryStatus.Skipped, "Log entry not found.");
        if (log.Success)
            return new(logId, LogRetryStatus.Skipped, "Already submitted successfully.");
        if (log.SubmissionType != "WorkCard")
            return new(logId, LogRetryStatus.Skipped, "Only work card submissions can be retried.");
        if (string.IsNullOrWhiteSpace(log.RequestPayloadJson))
            return new(logId, LogRetryStatus.Skipped, "No stored request payload to resend.");

        WorkCardSubmissionEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<WorkCardSubmissionEnvelope>(log.RequestPayloadJson, ReadOptions);
        }
        catch (JsonException ex)
        {
            return new(logId, LogRetryStatus.Skipped, $"Stored payload could not be read: {ex.Message}");
        }

        var entries = envelope?.Cards?.Card?
            .Where(c => c.Details?.CardDetails != null)
            .SelectMany(c => c.Details.CardDetails)
            .ToList();

        if (envelope == null || entries == null || entries.Count == 0)
            return new(logId, LogRetryStatus.Skipped, "Stored payload contains no work card entries.");

        // A scan that is still queued locally is sent by the background service on its own.
        // Retrying it here as well could deliver the same card to Ergani twice.
        if (log.EmployeeId is int queuedEmployeeId)
        {
            var scannedAt = entries[0].MovementDateTime.DateTime;
            var from = scannedAt.AddSeconds(-1);
            var to   = scannedAt.AddSeconds(1);

            using var cache = LocalCacheDbContextFactory.Create();
            var stillQueued = await cache.PendingSubmissions.AnyAsync(p =>
                p.EmployeeId == queuedEmployeeId && !p.Synced &&
                p.ScannedAt >= from && p.ScannedAt <= to, ct);

            if (stillQueued)
                return new(logId, LogRetryStatus.Skipped,
                    "Still queued — the background sender will retry it automatically.");
        }

        // Determine lateness from the ORIGINAL movement timestamp, not from when the
        // offline/failed API-log row was created or when this retry happens. This is
        // essential for historical manual cards: their first offline attempt may have
        // happened only seconds ago, while the actual movement is already late.
        var nowUtc = DateTimeOffset.UtcNow;
        foreach (var entry in entries)
        {
            var movementAge = nowUtc - entry.MovementDateTime.ToUniversalTime();
            entry.LateDeclarationJustification =
                movementAge > OnTimeWindow ? lateCode : string.Empty;
        }

        var firstMovementAge = nowUtc - entries[0].MovementDateTime.ToUniversalTime();
        _logger.LogInformation(
            "Retry of log entry {LogId}: original movement {Minutes:F0} min ago → f_aitiologia '{Code}'.",
            logId, firstMovementAge.TotalMinutes, entries[0].LateDeclarationJustification);

        var company = await db.Companies.FindAsync(new object[] { log.CompanyId }, ct);
        if (company == null)
            return new(logId, LogRetryStatus.Skipped, "Company no longer exists.");

        var credentials = new ErganiCredentials
        {
            Username = company.ErganiUsername,
            Password = _credentialProtector.Unprotect(company.ErganiPasswordEncrypted),
            Usertype = company.ErganiUsertype,
            BaseUrl  = company.ErganiBaseUrl
        };

        Notify(logId, LogRetryStatus.Failed, "Retrying...", log.RetryCount, log.Protocol);

        ErganiCallResult<List<ErganiSubmissionResponse>> call;
        try
        {
            call = await _erganiClient.SubmitWorkCardAsync(credentials, envelope, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // e.g. authentication failure — still counts as an attempt on this row.
            _logger.LogWarning(ex, "Retry of log entry {LogId} threw.", logId);
            log.RetryCount++;
            log.LastRetryAt = DateTime.UtcNow;
            log.ErrorMessage = ex.Message;
            await db.SaveChangesAsync(ct);
            Notify(logId, LogRetryStatus.Failed, ex.Message, log.RetryCount, log.Protocol);
            return new(logId, LogRetryStatus.Failed, ex.Message);
        }

        var first = call.Data?.FirstOrDefault();
        var ok = call.Success && first is not { IsBusinessError: true };

        // ── Update the SAME row ───────────────────────────────────────────
        log.RetryCount++;
        log.LastRetryAt = DateTime.UtcNow;
        log.RequestPayloadJson = call.RequestPayloadJson;   // what was actually sent this time
        log.ResponseRawJson = call.ResponseRawJson;
        log.HttpStatusCode = call.HttpStatusCode;
        log.DurationMs = call.DurationMs;
        log.Success = ok;
        log.ErrorMessage = ok ? null : (call.ErrorMessage ?? first?.Description ?? "Retry failed.");

        if (ok)
        {
            log.SubmissionId = first?.SubmissionId;
            log.Protocol = first?.Protocol;
            await MarkWorkCardsSubmittedAsync(db, log, entries, first, call, ct);
            await ResolveMatchingLocalReviewAsync(log, entries, first, call, ct);
        }

        await db.SaveChangesAsync(ct);

        _logger.LogInformation(
            "Retry #{Retry} of log entry {LogId}: {Outcome}.",
            log.RetryCount, logId, ok ? "succeeded" : "failed");

        Notify(logId, ok ? LogRetryStatus.Succeeded : LogRetryStatus.Failed,
            log.ErrorMessage, log.RetryCount, log.Protocol);

        return new(logId, ok ? LogRetryStatus.Succeeded : LogRetryStatus.Failed, log.ErrorMessage);
    }

    /// <summary>
    /// An administrator-approved API-log retry supersedes the earlier chronology-review
    /// decision for the same scan. Resolve matching local queue rows as well as the main
    /// WorkCard, otherwise history keeps showing the stale ReviewRequired flag.
    /// Rows that already have a protocol are immutable and are deliberately left untouched.
    /// </summary>
    private static async Task ResolveMatchingLocalReviewAsync(
        ErganiManager.Data.Entities.ApiSubmissionLog log,
        List<WorkCardEntry> entries,
        ErganiSubmissionResponse? response,
        ErganiCallResult<List<ErganiSubmissionResponse>> call,
        CancellationToken ct)
    {
        if (log.EmployeeId is not int employeeId || entries.Count == 0)
            return;

        using var cache = LocalCacheDbContextFactory.Create();
        var entry = entries[0];
        var scanned = entry.MovementDateTime.DateTime;
        var from = scanned.AddSeconds(-1);
        var to = scanned.AddSeconds(1);

        var pending = await cache.PendingSubmissions
            .Where(p => p.CompanyId == log.CompanyId
                        && p.EmployeeId == employeeId
                        && p.MovementType == (entry.MovementType == WorkCardMovementTypeCodes.Departure
                            ? "Departure" : "Arrival")
                        && p.ScannedAt >= from && p.ScannedAt <= to
                        && string.IsNullOrEmpty(p.ErganiProtocol))
            .ToListAsync(ct);

        foreach (var item in pending)
        {
            item.Synced = true;
            item.SyncedAt = DateTime.UtcNow;
            item.ProcessingUntilUtc = null;
            item.ErganiProtocol = response?.Protocol;
            item.ErganiSubmissionId = response?.SubmissionId;
            item.ErganiResponseRawJson = call.ResponseRawJson;
            item.LastSyncError = null;
            item.ReviewRequired = false;
            item.ReviewReason = null;
        }

        var failed = await cache.FailedSubmissions
            .Where(f => f.CompanyId == log.CompanyId
                        && f.EmployeeId == employeeId
                        && f.MovementType == (entry.MovementType == WorkCardMovementTypeCodes.Departure
                            ? "Departure" : "Arrival")
                        && f.OriginalScannedAt >= from && f.OriginalScannedAt <= to
                        && !f.Resolved
                        && string.IsNullOrEmpty(f.ResolvedProtocol))
            .ToListAsync(ct);

        foreach (var item in failed)
        {
            item.Resolved = true;
            item.ResolvedAt = DateTime.UtcNow;
            item.ResolvedProtocol = response?.Protocol;
            item.LastRetryError = null;
            item.ReviewRequired = false;
            item.ReviewReason = null;
        }

        if (pending.Count > 0 || failed.Count > 0)
            await cache.SaveChangesAsync(ct);
    }

    private static async Task MarkWorkCardsSubmittedAsync(
        AppDbContext db,
        ErganiManager.Data.Entities.ApiSubmissionLog log,
        List<WorkCardEntry> entries,
        ErganiSubmissionResponse? response,
        ErganiCallResult<List<ErganiSubmissionResponse>> call,
        CancellationToken ct)
    {
        if (log.EmployeeId is not int employeeId) return;

        foreach (var entry in entries)
        {
            var movementType = entry.MovementType == WorkCardMovementTypeCodes.Departure
                ? ErganiManager.Data.Entities.MovementType.Departure
                : ErganiManager.Data.Entities.MovementType.Arrival;

            // Clock time as originally scanned (local); ±1s tolerance for timestamp rounding.
            var scanned = entry.MovementDateTime.DateTime;
            var from = scanned.AddSeconds(-1);
            var to   = scanned.AddSeconds(1);

            var workCard = await db.WorkCards.FirstOrDefaultAsync(w =>
                w.EmployeeId == employeeId &&
                w.MovementType == movementType &&
                w.MovementDateTime >= from &&
                w.MovementDateTime <= to &&
                !w.SubmittedToErgani, ct);

            if (workCard == null) continue;

            workCard.SubmittedToErgani = true;
            workCard.Protocol = response?.Protocol;
            workCard.SubmissionId = response?.SubmissionId;
            workCard.ResponseRawJson = call.ResponseRawJson;
        }
    }
}
