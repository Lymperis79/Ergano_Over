using CommunityToolkit.Mvvm.ComponentModel;
using System;

namespace ErganiManager.UI.ViewModels;

public abstract class ViewModelBase : ObservableObject
{
    /// <summary>
    /// Exposes the localization service to every ViewModel via a shorthand
    /// property. AXAML bindings use {Binding Loc[KeyName]} — the indexer
    /// on ILocalizationService returns the translated string for KeyName.
    /// </summary>
    public ILocalizationService Loc { get; }

    /// <summary>The company picture shown in the login and terminal windows
    /// (bind to <c>Logo.Current</c> / <c>Logo.HasLogo</c>).</summary>
    public ErganiManager.UI.Services.CompanyLogoService Logo { get; }

    protected ViewModelBase(
        ILocalizationService localization,
        ErganiManager.UI.Services.CompanyLogoService logo)
    {
        Loc = localization ?? throw new ArgumentNullException(nameof(localization));
        Logo = logo ?? throw new ArgumentNullException(nameof(logo));

        // Raising PropertyChanged("Loc") alone isn't enough — Avalonia sees the same
        // ILocalizationService reference and skips re-evaluating the indexer.
        // Raising PropertyChanged(string.Empty) tells Avalonia ALL properties changed,
        // forcing every {Binding Loc[xxx]} across the entire ViewModel to refresh.
        Loc.LanguageChanged += (_, _) => OnPropertyChanged(string.Empty);
    }
}
