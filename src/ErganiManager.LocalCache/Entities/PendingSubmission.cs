using System.ComponentModel.DataAnnotations;

namespace ErganiManager.LocalCache.Entities;

/// <summary>
/// A clock-in/out scan that was captured while the main database (and/or the
/// Ergani API) was unreachable. Held here until a background sync job can
/// process it against the main database and submit it to Ergani.
/// </summary>
public class PendingSubmission
{
    public int Id { get; set; }

    /// <summary>Stable ID supplied by a remote client to make retries idempotent.</summary>
    [MaxLength(64)]
    public string? ClientEventId { get; set; }

    public int EmployeeId { get; set; } // matches Employee.Id in main DB
    public int CompanyId { get; set; }
    public int BranchId { get; set; }

    [Required, MaxLength(50)]
    public string EmployeeBarcodeId { get; set; } = string.Empty;

    [Required, MaxLength(20)]
    public string MovementType { get; set; } = string.Empty; // "Arrival" or "Departure"

    public DateTime ScannedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Original timestamp reported by the scanning device, retained for audit.</summary>
    public DateTime? ClientScannedAt { get; set; }

    /// <summary>UTC time when the mobile API first received this event.</summary>
    public DateTime? ServerReceivedAtUtc { get; set; }

    /// <summary>True when the device is replaying an event captured while offline.</summary>
    public bool IsOfflineReplay { get; set; }

    /// <summary>Signed client-minus-server clock difference in seconds for online scans.</summary>
    public int? ClientClockDifferenceSeconds { get; set; }

    /// <summary>Whether the timestamp was held for an administrator to inspect.</summary>
    public bool TimestampReviewRequired { get; set; }

    public string? TimestampReviewReason { get; set; }

    /// <summary>Lease preventing another worker from submitting this event concurrently.</summary>
    public DateTime? ProcessingUntilUtc { get; set; }

    /// <summary>Ergani acknowledgement details; retained for idempotent client retries and audit.</summary>
    [MaxLength(100)]
    public string? ErganiProtocol { get; set; }
    [MaxLength(100)]
    public string? ErganiSubmissionId { get; set; }
    public string? ErganiResponseRawJson { get; set; }

    public bool Synced { get; set; } = false;

    /// <summary>Blocked from automatic retry because another protocol-bearing event exists on this employee's workday.</summary>
    public bool ReviewRequired { get; set; }
    public string? ReviewReason { get; set; }
    public DateTime? SyncedAt { get; set; }

    public int SyncAttempts { get; set; } = 0;
    public string? LastSyncError { get; set; }

    /// <summary>
    /// Ergani f_aitiologia code (001 / 002 / 003) that describes WHY this card could not be sent
    /// on time. It is filled in while the outage is happening (internet down → 001, Ergani down →
    /// 003) and used when the card is finally sent, together with the original scan time.
    /// Null = no outage was observed (a late card then gets 002, employer systems problem).
    /// </summary>
    [MaxLength(3)]
    public string? LateJustification { get; set; }
}
