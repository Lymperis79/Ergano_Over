namespace ErganiManager.Core.Interfaces;

/// <summary>
/// Reads and writes the menu restrictions used when a user signs in offline.
/// </summary>
public interface IOfflineMenuStore
{
    void Set(int userId, string? allowedMenus);
    string? Get(int userId);
}
