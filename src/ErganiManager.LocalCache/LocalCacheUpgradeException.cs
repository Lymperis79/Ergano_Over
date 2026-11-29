namespace ErganiManager.LocalCache;

/// <summary>
/// Signals that the durable offline cache could not be opened or upgraded safely.
/// The cache is preserved; the desktop application can offer an explicit recovery flow.
/// </summary>
public sealed class LocalCacheUpgradeException : Exception
{
    public LocalCacheUpgradeException(string message) : base(message) { }

    public LocalCacheUpgradeException(string message, Exception innerException)
        : base(message, innerException) { }
}
