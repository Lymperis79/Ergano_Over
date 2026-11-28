using System;
using System.Threading;

namespace ErganiManager.UI.Localization;

/// <summary>
/// Static access to the localization service for code that has no ViewModel
/// (value converters, window code-behind, the splash screen).
/// The application composition root initializes this once at startup.
/// </summary>
public static class Tr
{
    private static ILocalizationService? _localization;

    public static ILocalizationService Loc =>
        _localization ?? throw new InvalidOperationException("Localization has not been initialized.");

    public static void Initialize(ILocalizationService localization)
    {
        ArgumentNullException.ThrowIfNull(localization);

        var existing = Interlocked.CompareExchange(ref _localization, localization, null);
        if (existing != null && !ReferenceEquals(existing, localization))
        {
            throw new InvalidOperationException(
                "The localization bridge has already been initialized with another service instance.");
        }
    }
}
