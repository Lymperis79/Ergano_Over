using System;
using System.Linq;
using System.IO;
using System.Text.Json;
using System.Text;
using System.Security.Cryptography;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ErganiManager.Core.Interfaces;
using ErganiManager.Core.Models;
using ErganiManager.ErganiApi;
using ErganiManager.ErganiApi.Models;
using ErganiManager.ErganiApi.Services;
using Microsoft.EntityFrameworkCore;

namespace ErganiManager.UI.ViewModels;

public partial class LoginViewModel : ViewModelBase
{
    private readonly IAuthService _authService;
    private readonly IErganiHealthCheckService _erganiHealth;
    private readonly IConnectionStateService _connectionState;
    private static readonly string SavedLoginPath = Path.Combine(ErganiManager.LocalCache.AppPaths.GetAppDataFolder(), "saved-login.dat");

    public event EventHandler<UserSession>? LoginSucceeded;

    [ObservableProperty] private string _username = string.Empty;
    [ObservableProperty] private string _password = string.Empty;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isDegradedMode;
    [ObservableProperty] private bool _rememberCredentials;
    [ObservableProperty] private bool _autoLoginEnabled;
    [ObservableProperty] private bool _autoLoginOnOpen = true;
    private bool _suppressCredentialDelete;

    /// <summary>Shown when new tables/columns could not be added to the database (see the log for details).</summary>
    [ObservableProperty] private string _upgradeWarning = string.Empty;

    // Ergani status
    [ObservableProperty] private string _erganiStatusIcon  = "⚪";
    [ObservableProperty] private string _erganiStatusText  = string.Empty;  // set in the constructor (needs Loc)
    [ObservableProperty] private string _erganiStatusColor = "#888888";
    [ObservableProperty] private bool   _isCheckingErgani;

    public string DegradedBannerText =>
        Loc["Vm.⚠️ Database unavailable — working in offline mode. Only previously synced users can log in."];

    public LoginViewModel(IAuthService authService, IErganiHealthCheckService erganiHealth,
        IConnectionStateService connectionState,
        ILocalizationService localization,
        ErganiManager.UI.Services.CompanyLogoService logo)
    : base(localization, logo)
    {
        _authService  = authService;
        _erganiHealth = erganiHealth;
        _connectionState = connectionState;
        LoadSavedCredentials();
        UpgradeWarning = connectionState.UpgradeWarning ?? string.Empty;
        ErganiStatusText = Loc["Vm.Ergani API: Not checked"];
    }

    [RelayCommand]
    private async Task LoginAsync()
    {
        ErrorMessage = string.Empty;

        if (string.IsNullOrWhiteSpace(Username) || string.IsNullOrWhiteSpace(Password))
        {
            ErrorMessage = Loc["Vm.Please enter both username and password."];
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _authService.LoginAsync(Username, Password);
            if (result.Success && result.Session != null)
            {
                SaveCredentials(result.Session);
                LoginSucceeded?.Invoke(this, result.Session);
            }
            else
                ErrorMessage = result.ErrorMessage ?? Loc["Vm.Login failed."];
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Unexpected error during login.");
            ErrorMessage = string.Format(Loc["Vm.Login error: {0}"], ex.Message);
        }
        finally
        {
            UpgradeWarning = _connectionState.UpgradeWarning ?? string.Empty;
            IsBusy = false;
        }
    }


    private sealed class SavedLogin
    {
        public string Username { get; set; } = string.Empty;
        public string Password { get; set; } = string.Empty;
        public bool AutoLogin { get; set; }
    }

    private void LoadSavedCredentials()
    {
        try
        {
            if (!File.Exists(SavedLoginPath)) return;
            var encrypted = Convert.FromBase64String(File.ReadAllText(SavedLoginPath));
            var plainBytes = ProtectedData.Unprotect(encrypted, optionalEntropy: null, scope: DataProtectionScope.CurrentUser);
            var json = Encoding.UTF8.GetString(plainBytes);
            var saved = JsonSerializer.Deserialize<SavedLogin>(json);
            if (saved == null || string.IsNullOrWhiteSpace(saved.Username) || string.IsNullOrEmpty(saved.Password))
                return;

            Username = saved.Username;
            Password = saved.Password;
            RememberCredentials = true;
            AutoLoginEnabled = saved.AutoLogin;
        }
        catch (Exception ex)
        {
            // DPAPI credentials are local to the Windows user/profile that created
            // them. A copied or otherwise undecryptable file must not block a fresh save.
            Serilog.Log.Warning(ex, "Could not load saved login credentials; removing the unusable local credential file.");
            RememberCredentials = false;
            DeleteSavedCredentials();
        }
    }

    partial void OnRememberCredentialsChanged(bool value)
    {
        if (!value)
        {
            AutoLoginEnabled = false;
            if (!_suppressCredentialDelete)
                DeleteSavedCredentials();
        }
    }

    partial void OnAutoLoginEnabledChanged(bool value)
    {
        if (value && !RememberCredentials)
            AutoLoginEnabled = false;
    }

    private void DeleteSavedCredentials()
    {
        try
        {
            if (File.Exists(SavedLoginPath)) File.Delete(SavedLoginPath);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Could not delete saved login credentials.");
        }
    }

    public void PrepareForLogout()
    {
        // Logout returns to a clean login form, but it must not erase the previously
        // saved startup account. Auto-login is still honored on the next application start.
        AutoLoginOnOpen = false;
        _suppressCredentialDelete = true;
        try
        {
            RememberCredentials = false;
            AutoLoginEnabled = false;
        }
        finally
        {
            _suppressCredentialDelete = false;
        }
        Username = string.Empty;
        Password = string.Empty;
        ErrorMessage = string.Empty;
        IsBusy = false;
    }

    private void SaveCredentials(UserSession session)
    {
        if (!RememberCredentials)
        {
            Serilog.Log.Information("Saved login credentials were not updated because 'Remember username and password' is not enabled.");
            return;
        }

        if (session.IsOfflineSession)
        {
            Serilog.Log.Information("Saved login credentials were not updated because this is an offline session.");
            return;
        }

        if (!session.CanSaveCredentials)
        {
            Serilog.Log.Information("Saved login credentials were not updated because this account is not permitted to save credentials.");
            return;
        }

        var temporaryPath = SavedLoginPath + ".tmp";
        try
        {
            var json = JsonSerializer.Serialize(new SavedLogin
            {
                Username = Username.Trim(),
                Password = Password,
                AutoLogin = AutoLoginEnabled
            });
            var plainBytes = Encoding.UTF8.GetBytes(json);
            var encrypted = Convert.ToBase64String(ProtectedData.Protect(
                plainBytes, optionalEntropy: null, scope: DataProtectionScope.CurrentUser));

            File.WriteAllText(temporaryPath, encrypted);
            File.Move(temporaryPath, SavedLoginPath, overwrite: true);
            Serilog.Log.Information("Saved login credentials successfully for the current Windows user. Auto-login enabled: {AutoLoginEnabled}.", AutoLoginEnabled);
        }
        catch (Exception ex)
        {
            // Authentication has already succeeded; inability to remember the
            // credentials must not turn a successful login into a failed one.
            Serilog.Log.Warning(ex, "Could not save login credentials to {SavedLoginPath}.", SavedLoginPath);
            try
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
            catch (Exception cleanupException)
            {
                Serilog.Log.Warning(cleanupException, "Could not remove temporary saved-login file.");
            }
        }
    }

    [RelayCommand]
    private async Task CheckErganiStatusAsync()
    {
        IsCheckingErgani = true;
        ErganiStatusIcon  = "⏳";
        ErganiStatusText  = Loc["Vm.Ergani API: Checking…"];
        ErganiStatusColor = "#888888";

        try
        {
            // The company record is the only source of the Ergani API URL.
            // Do not silently fall back to a trial endpoint when it is not configured.
            var cs = _connectionState;
            string baseUrl = string.Empty;

            if (cs.ConfigExists())
            {
                // Try to find any active company's URL from the DB
                try
                {
                    await using var db = new ErganiManager.Data.AppDbContext(cs.GetDbOptions());
                    var company = await db.Companies
                        .Where(c => c.IsActive && !string.IsNullOrEmpty(c.ErganiBaseUrl))
                        .FirstOrDefaultAsync();
                    if (company != null) baseUrl = company.ErganiBaseUrl;
                }
                catch { /* DB may not be ready yet */ }
            }

            // Ping with empty credentials — just checking reachability
            var creds = new ErganiCredentials
            {
                Username = string.Empty,
                Password = string.Empty,
                BaseUrl  = baseUrl
            };

            var status = await _erganiHealth.CheckAsync(creds);

            (ErganiStatusIcon, ErganiStatusText, ErganiStatusColor) = status switch
            {
                ErganiServiceStatus.Online  => ("🟢", Loc["Vm.Ergani API: Online"],  "#4CAF50"),
                ErganiServiceStatus.Offline => ("🔴", Loc["Vm.Ergani API: Offline"], "#EF5350"),
                _                           => ("⚪", Loc["Vm.Ergani API: Unknown"], "#888888")
            };
        }
        catch (Exception ex)
        {
            ErganiStatusIcon  = "❌";
            ErganiStatusText  = string.Format(Loc["Vm.Ergani API: Error — {0}"], ex.Message);
            ErganiStatusColor = "#EF5350";
        }
        finally
        {
            IsCheckingErgani = false;
        }
    }
}
