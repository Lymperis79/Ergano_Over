using System.Threading.Tasks;
using ErganiManager.UI.ViewModels;

namespace ErganiManager.UI.Services;

/// <summary>
/// Explicitly coordinates the active schedules view model with background portal imports.
/// Replaces hidden static view-model state while keeping one shared application-level owner.
/// </summary>
public sealed class SchedulesViewModelCoordinator
{
    public SchedulesViewModel? Current { get; private set; }
    public bool AutomaticPortalImportActive { get; private set; }

    public void Register(SchedulesViewModel viewModel)
    {
        Current = viewModel;
    }

    public bool IsCurrent(SchedulesViewModel viewModel) =>
        ReferenceEquals(Current, viewModel);

    public void SetAutomaticPortalImportActive(bool active)
    {
        AutomaticPortalImportActive = active;
    }

    public Task RefreshCurrentCalendarAsync() =>
        Current?.RefreshAsync() ?? Task.CompletedTask;
}
