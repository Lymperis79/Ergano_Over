namespace ErganiManager.Licensing;

/// <summary>
/// License configuration metadata. The active license payload is owned by the
/// UI's singleton ILicenseService; this type intentionally stores no mutable state.
/// </summary>
public static class LicenseState
{
    /// <summary>False while no public key is built in: then no license check is required.</summary>
    public static bool Enforced => LicenseKeys.IsConfigured;
}
