using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using ErganiManager.Licensing;
using ErganiManager.LocalCache;

namespace ErganiManager.UI.Services;

public interface ILicenseService
{
    LicenseResult Result { get; }
    LicensePayload? Current { get; }
    bool Enforced { get; }
    bool IsOk { get; }
    string MachineCodeText { get; }
    void Load();
    LicenseResult Activate(string? key);
    bool IsModuleLicensed(string? module);
    bool IsMenuLicensed(string menuKey);
}

/// <summary>
/// Reads, checks and stores the license of this PC. Registered as a singleton so
/// startup, activation and the UI all observe the same in-memory license state.
/// </summary>
public sealed class LicenseManager : ILicenseService
{
    private static string KeyFile => Path.Combine(AppPaths.GetAppDataFolder(), "license.key");
    private static string ClockFile => Path.Combine(AppPaths.GetAppDataFolder(), "license.clock");

    public LicenseResult Result { get; private set; } = new(LicenseCheck.Missing, null);
    public LicensePayload? Current { get; private set; }
    public bool Enforced => LicenseKeys.IsConfigured;
    public bool IsOk => !Enforced || Result.IsValid;
    public string MachineCodeText => MachineCode.Get();

    public void Load()
    {
        if (!Enforced)
        {
            Current = null;
            Result = new LicenseResult(LicenseCheck.Valid, null);
            return;
        }

        string? key = null;
        try { if (File.Exists(KeyFile)) key = File.ReadAllText(KeyFile); } catch { }

        Result = Evaluate(key, checkClock: true);
        Current = Result.IsValid ? Result.Payload : null;
        if (Result.IsValid) RecordToday(reset: false);
    }

    public LicenseResult Activate(string? key)
    {
        var result = Evaluate(key, checkClock: false);
        if (!result.IsValid) return result;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(KeyFile)!);
            File.WriteAllText(KeyFile, LicenseCodec.Clean(key));
        }
        catch
        {
            // The license remains active for this run; activation can be retried next time.
        }

        Result = result;
        Current = result.Payload;
        RecordToday(reset: true);
        return result;
    }

    public bool IsModuleLicensed(string? module)
    {
        if (!Enforced || module == null) return true;
        var license = Current;
        if (license == null) return false;
        return license.Modules.Contains(LicenseModules.All) ||
               license.Modules.Contains(module, StringComparer.OrdinalIgnoreCase);
    }

    public bool IsMenuLicensed(string menuKey) =>
        IsModuleLicensed(LicenseModules.ModuleOfMenu(menuKey));

    private static LicenseResult Evaluate(string? key, bool checkClock)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var result = LicenseCodec.Evaluate(key, LicenseKeys.PublicKeyBase64, MachineCode.Get(), today);
        if (checkClock && result.IsValid && result.Payload?.ExpiresDate != null && ClockWentBack(today))
            return new LicenseResult(LicenseCheck.ClockTampered, result.Payload);
        return result;
    }

    private static bool ClockWentBack(DateOnly today)
    {
        var last = ReadLastDay();
        return last != null && today < last.Value.AddDays(-1);
    }

    private static DateOnly? ReadLastDay()
    {
        try
        {
            if (!File.Exists(ClockFile)) return null;
            var parts = File.ReadAllText(ClockFile).Trim().Split('|');
            if (parts.Length != 2 || !DateOnly.TryParseExact(parts[0], "yyyy-MM-dd", null,
                    System.Globalization.DateTimeStyles.None, out var day))
                return null;
            return Sign(parts[0]) == parts[1] ? day : null;
        }
        catch { return null; }
    }

    private static void RecordToday(bool reset)
    {
        try
        {
            var today = DateOnly.FromDateTime(DateTime.Now);
            var last = reset ? null : ReadLastDay();
            if (last != null && last.Value >= today) return;
            var text = today.ToString("yyyy-MM-dd");
            File.WriteAllText(ClockFile, text + "|" + Sign(text));
        }
        catch { }
    }

    private static string Sign(string text)
    {
        var key = Encoding.UTF8.GetBytes(MachineCode.Normalize(MachineCode.Get()));
        return Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(text)))[..16];
    }
}
