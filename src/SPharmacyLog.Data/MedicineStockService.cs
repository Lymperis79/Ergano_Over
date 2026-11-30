using System.Data;
using Microsoft.EntityFrameworkCore;
using SPharmacyLog.Data.Entities;

namespace SPharmacyLog.Data;

public enum MedicineStockOperationStatus
{
    Success,
    InsufficientStock,
    MedicineNotFound
}

public sealed record MedicineStockOperationResult(
    MedicineStockOperationStatus Status,
    decimal Available);

public sealed class MedicineStockService
{
    private readonly PharmacyDbContext db;

    public MedicineStockService(PharmacyDbContext db)
    {
        this.db = db;
    }

    public async Task<MedicineStockOperationResult> SaveMovementAsync(
        int medicineId,
        MedicineStockMovementType type,
        decimal quantity,
        string performedBy,
        string? barcodeScanned = null,
        string? notes = null,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(type))
            throw new ArgumentOutOfRangeException(nameof(type));

        if (quantity < 0 || (type != MedicineStockMovementType.Count && quantity <= 0))
            throw new ArgumentOutOfRangeException(nameof(quantity));

        await using var transaction =
            await db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, cancellationToken);

        // Acquire the medicine-row write lock BEFORE reading stock.
        // The update obtains the provider's write lock; the separate existence
        // check avoids relying on affected-row counts (which differ by provider).
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE Medicines SET Name = Name WHERE Id = {medicineId}",
            cancellationToken);

        var medicineExists = await db.Medicines
            .AnyAsync(m => m.Id == medicineId, cancellationToken);

        if (!medicineExists)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new MedicineStockOperationResult(
                MedicineStockOperationStatus.MedicineNotFound, 0);
        }

        var movedAt = DateTime.UtcNow;

        if (type == MedicineStockMovementType.Remove)
        {
            var allMovements = await db.MedicineStockMovements
                .Where(m => m.MedicineId == medicineId)
                .Where(m => !db.MedicineStockMovements.Any(count =>
                    count.MedicineId == m.MedicineId
                    && count.Type == MedicineStockMovementType.Count
                    && count.ExpiryDate == null
                    && (count.BatchLot == null || count.BatchLot == "")
                    && count.Id > m.Id))
                .OrderBy(m => m.Id)
                .ToListAsync(cancellationToken);

            var balances = CalculateBalances(allMovements);

            var buckets = balances
                .Where(b => b.Value > 0)
                .Select(b => new
                {
                    b.Key.Expiry,
                    b.Key.Lot,
                    Balance = b.Value
                })
                .OrderBy(b => b.Expiry ?? DateTime.MaxValue)
                .ThenBy(b => b.Lot)
                .ToList();

            var available = buckets.Sum(b => b.Balance);

            if (quantity > available)
            {
                await transaction.RollbackAsync(cancellationToken);
                return new MedicineStockOperationResult(
                    MedicineStockOperationStatus.InsufficientStock,
                    available);
            }

            var remaining = quantity;

            foreach (var bucket in buckets)
            {
                if (remaining <= 0)
                    break;

                var take = Math.Min(remaining, bucket.Balance);

                db.MedicineStockMovements.Add(new MedicineStockMovement
                {
                    MedicineId = medicineId,
                    Type = MedicineStockMovementType.Remove,
                    Quantity = take,
                    MovementDate = movedAt,
                    ExpiryDate = bucket.Expiry,
                    BatchLot = string.IsNullOrEmpty(bucket.Lot) ? null : bucket.Lot,
                    BarcodeScanned = barcodeScanned,
                    PerformedBy = performedBy,
                    Notes = notes
                });

                remaining -= take;
            }
        }
        else
        {
            db.MedicineStockMovements.Add(new MedicineStockMovement
            {
                MedicineId = medicineId,
                Type = type,
                Quantity = type == MedicineStockMovementType.Count ? 0 : quantity,
                CountedQuantity = type == MedicineStockMovementType.Count ? quantity : null,
                MovementDate = movedAt,
                BarcodeScanned = barcodeScanned,
                PerformedBy = performedBy,
                Notes = notes
            });
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new MedicineStockOperationResult(
            MedicineStockOperationStatus.Success, 0);
    }

    public static decimal CalculateAvailable(IEnumerable<MedicineStockMovement> movements)
    {
        return CalculateBalances(movements)
            .Values
            .Where(value => value > 0)
            .Sum();
    }
    private static Dictionary<(DateTime? Expiry, string Lot), decimal> CalculateBalances(
        IEnumerable<MedicineStockMovement> movements)
    {
        var balances = new Dictionary<(DateTime? Expiry, string Lot), decimal>();

        foreach (var movement in movements.OrderBy(m => m.Id))
            ApplyMovement(balances, movement);

        return balances;
    }

    public static void ApplyMovement(
        Dictionary<(DateTime? Expiry, string Lot), decimal> balances,
        MedicineStockMovement movement)
    {
        var key = (movement.ExpiryDate?.Date, movement.BatchLot ?? "");

        if (movement.Type == MedicineStockMovementType.Count)
        {
            if (!movement.ExpiryDate.HasValue &&
                string.IsNullOrWhiteSpace(movement.BatchLot))
            {
                balances.Clear();
            }
            else if (movement.ExpiryDate.HasValue &&
                     string.IsNullOrWhiteSpace(movement.BatchLot))
            {
                foreach (var oldKey in balances.Keys
                    .Where(k => k.Expiry == movement.ExpiryDate.Value.Date)
                    .ToList())
                {
                    balances.Remove(oldKey);
                }
            }
            else if (!movement.ExpiryDate.HasValue &&
                     !string.IsNullOrWhiteSpace(movement.BatchLot))
            {
                foreach (var oldKey in balances.Keys
                    .Where(k => k.Lot.Equals(
                        movement.BatchLot, StringComparison.OrdinalIgnoreCase))
                    .ToList())
                {
                    balances.Remove(oldKey);
                }
            }

            balances[key] = movement.CountedQuantity ?? 0;
        }
        else if (movement.Type == MedicineStockMovementType.Add)
        {
            balances[key] = balances.GetValueOrDefault(key) + movement.Quantity;
        }
        else
        {
            balances[key] = balances.GetValueOrDefault(key) - movement.Quantity;
        }
    }
}



