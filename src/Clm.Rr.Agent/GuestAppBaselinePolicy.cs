using Clm.Rr.Core;
using Clm.Rr.WindowsUi;
using Microsoft.Win32;
using System.Diagnostics;

namespace Clm.Rr.Agent;

internal static class GuestAppBaselinePolicy
{
    private const string Firefox = @"Software\Policies\Mozilla\Firefox";
    private const string Office = @"Software\Policies\Microsoft\Office\16.0";
    private const string LibreOffice = @"Software\Policies\LibreOffice\org.openoffice.Office.Common\History\PickListSize";
    private const string Marker = @"Software\Policies\CLM-RR\AppBaseline";
    private static readonly string[] ReaderPaths =
    [
        @"Software\Adobe\Adobe Acrobat\DC\AVGeneral",
        @"Software\Adobe\Acrobat Reader\DC\AVGeneral"
    ];

    public static void Apply(PatronAppBaselineSettings baseline, int session)
    {
        if (baseline.Firefox)
        {
            EnsureFirefoxClosed(session);
        }
        var settings = Settings(baseline);
        GuestUserPolicy.WithPolicy(root =>
        {
            var guest = GuestAccount.Find();
            using var user = Registry.Users.OpenSubKey(guest.Value, writable: true)
                ?? throw new InvalidOperationException("The guest registry is not loaded for application baselines.");

            if (baseline.Firefox)
            {
                RefuseFirefoxOverrides(root);
                RefuseFirefoxOverrides(user);
            }

            foreach (var setting in settings)
            {
                Validate(root, setting);
                Validate(user, setting);
                if (setting.Value is not null)
                {
                    RefuseMachinePolicy(setting);
                }
            }
            ValidateReader(user);

            foreach (var setting in settings)
            {
                Update(root, setting);
                Update(user, setting);
            }
            UpdateReader(user, baseline.ReaderRecent);
            return true;
        });
    }

    private static void EnsureFirefoxClosed(int session)
    {
        var processes = Process.GetProcessesByName("firefox");
        try
        {
            if (processes.Any(process => process.SessionId == session && !process.HasExited))
            {
                throw new InvalidOperationException("Close Firefox before applying the guest baseline.");
            }
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }

    private static Setting[] Settings(PatronAppBaselineSettings b)
    {
        object? FirefoxValue(object value) => b.Firefox ? value : null;
        object? Limit(int? value) => value.HasValue ? value.Value : null;

        return
        [
            new("FirefoxPrivate", Firefox, "PrivateBrowsingModeAvailability", FirefoxValue(2)),
            new("FirefoxDefault", Firefox, "DontCheckDefaultBrowser", FirefoxValue(1)),
            new("FirefoxFirstRun", Firefox, "OverrideFirstRunPage", FirefoxValue("")),
            new("FirefoxAccounts", Firefox, "DisableAccounts", FirefoxValue(1)),
            new("FirefoxPasswords", Firefox, "OfferToSaveLogins", FirefoxValue(0)),
            new("FirefoxPasswordManager", Firefox, "PasswordManagerEnabled", FirefoxValue(0)),
            new("FirefoxHistory", Firefox + @"\SanitizeOnShutdown", "History", FirefoxValue(b.FirefoxHistory ? 1 : 0)),
            new("FirefoxCookies", Firefox + @"\SanitizeOnShutdown", "Cookies", FirefoxValue(b.FirefoxCookies ? 1 : 0)),
            new("FirefoxSessions", Firefox + @"\SanitizeOnShutdown", "Sessions", FirefoxValue(b.FirefoxCookies ? 1 : 0)),
            new("FirefoxCache", Firefox + @"\SanitizeOnShutdown", "Cache", FirefoxValue(b.FirefoxCache ? 1 : 0)),
            new("FirefoxForms", Firefox + @"\SanitizeOnShutdown", "FormData", FirefoxValue(b.FirefoxFormData ? 1 : 0)),
            new("FirefoxLocked", Firefox + @"\SanitizeOnShutdown", "Locked", FirefoxValue(1)),
            new("OfficeStart", Office + @"\Common\General", "DisableBootToOfficeStart", b.OfficeSkipStart ? 1 : null),
            new("WordRecent", Office + @"\Word\File MRU", "Max Display", Limit(b.WordRecent)),
            new("ExcelRecent", Office + @"\Excel\File MRU", "Max Display", Limit(b.ExcelRecent)),
            new("PowerPointRecent", Office + @"\PowerPoint\File MRU", "Max Display", Limit(b.PowerPointRecent)),
            new("LibreRecentValue", LibreOffice, "Value", b.LibreOfficeRecent?.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new("LibreRecentFinal", LibreOffice, "Final", b.LibreOfficeRecent.HasValue ? 1 : null)
        ];
    }

    private static void Validate(RegistryKey root, Setting setting)
    {
        using var marker = root.OpenSubKey($@"{Marker}\{setting.Id}");
        var applied = marker?.GetValue("Applied");
        using var key = root.OpenSubKey(setting.Path);
        var current = key?.GetValue(setting.Name);
        if ((applied is null && setting.Value is not null && current is not null)
            || (applied is not null && !Equals(applied, current)))
        {
            throw new InvalidOperationException($"The {setting.Id} setting conflicts with another policy or was changed outside CLM.");
        }
    }

    private static void Update(RegistryKey root, Setting setting)
    {
        using var marker = root.OpenSubKey($@"{Marker}\{setting.Id}");
        var applied = marker?.GetValue("Applied");
        if (setting.Value is null)
        {
            if (applied is null)
            {
                return;
            }

            using var key = root.OpenSubKey(setting.Path, writable: true)
                ?? throw new InvalidOperationException($"The {setting.Id} policy is missing.");
            key.DeleteValue(setting.Name);
            using var owned = root.OpenSubKey($@"{Marker}\{setting.Id}", writable: true)
                ?? throw new InvalidOperationException($"The {setting.Id} marker is missing.");
            owned.DeleteValue("Applied");
            return;
        }

        using var target = root.CreateSubKey(setting.Path)
            ?? throw new InvalidOperationException($"Could not set {setting.Id}.");
        using var owner = root.CreateSubKey($@"{Marker}\{setting.Id}")
            ?? throw new InvalidOperationException($"Could not mark {setting.Id}.");
        var kind = setting.Value is int ? RegistryValueKind.DWord : RegistryValueKind.String;
        target.SetValue(setting.Name, setting.Value, kind);
        owner.SetValue("Applied", setting.Value, kind);
    }

    private static void RefuseMachinePolicy(Setting setting)
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var key = machine.OpenSubKey(setting.Path);
            if (key?.GetValue(setting.Name) is not null)
            {
                throw new InvalidOperationException($"A computer-wide policy conflicts with {setting.Id}.");
            }
            if (setting.Id == "FirefoxPrivate")
            {
                RefuseFirefoxOverrides(machine);
                using var sanitize = machine.OpenSubKey(Firefox + @"\SanitizeOnShutdown");
                if (HasEntries(sanitize))
                {
                    throw new InvalidOperationException("A computer-wide Firefox cleanup policy conflicts with CLM.");
                }
            }
        }
    }

    private static void RefuseFirefoxOverrides(RegistryKey root)
    {
        using var firefox = root.OpenSubKey(Firefox);
        using var newer = root.OpenSubKey(Firefox + @"\ClearOnShutdown");
        using var exceptions = root.OpenSubKey(Firefox + @"\SanitizeOnShutdown\Exceptions");
        if (firefox?.GetValue("ClearOnShutdown") is not null
            || firefox?.GetValue("SanitizeOnShutdown") is not null
            || HasEntries(newer) || HasEntries(exceptions))
        {
            throw new InvalidOperationException("A Firefox cleanup policy conflicts with the selected baseline.");
        }
    }

    private static bool HasEntries(RegistryKey? key)
    {
        return key is not null && (key.GetValueNames().Length != 0 || key.GetSubKeyNames().Length != 0);
    }

    private static void ValidateReader(RegistryKey root)
    {
        for (var index = 0; index < ReaderPaths.Length; index++)
        {
            using var marker = root.OpenSubKey($@"{Marker}\Reader{index}");
            var saved = marker?.GetValue("HadOriginal");
            if (saved is not null && saved is not (0 or 1))
            {
                throw new InvalidOperationException("The Adobe Reader baseline marker is invalid.");
            }

            using var key = root.OpenSubKey(ReaderPaths[index]);
            var current = key?.GetValue("iMaxMRUCntToBeStored");
            if (current is not null and not int)
            {
                throw new InvalidOperationException("The Adobe Reader recent-file setting is invalid.");
            }
            if (saved is 1 && marker?.GetValue("Original") is not int)
            {
                throw new InvalidOperationException("The saved Adobe Reader setting is invalid.");
            }
        }
    }

    private static void UpdateReader(RegistryKey root, int? limit)
    {
        for (var index = 0; index < ReaderPaths.Length; index++)
        {
            var markerPath = $@"{Marker}\Reader{index}";
            using var marker = root.OpenSubKey(markerPath);
            var hadOriginal = marker?.GetValue("HadOriginal");
            if (limit is null && hadOriginal is null)
            {
                continue;
            }

            using var target = root.CreateSubKey(ReaderPaths[index])
                ?? throw new InvalidOperationException("Could not update Adobe Reader settings.");
            if (limit.HasValue)
            {
                if (hadOriginal is null)
                {
                    var original = target.GetValue("iMaxMRUCntToBeStored");
                    using var owner = root.CreateSubKey(markerPath)
                        ?? throw new InvalidOperationException("Could not save the Adobe Reader baseline.");
                    if (original is int existing)
                    {
                        owner.SetValue("Original", existing, RegistryValueKind.DWord);
                    }
                    owner.SetValue("HadOriginal", original is null ? 0 : 1, RegistryValueKind.DWord);
                }
                target.SetValue("iMaxMRUCntToBeStored", limit.Value, RegistryValueKind.DWord);
            }
            else
            {
                if (hadOriginal is 1)
                {
                    target.SetValue("iMaxMRUCntToBeStored", (int)marker!.GetValue("Original")!, RegistryValueKind.DWord);
                }
                else
                {
                    target.DeleteValue("iMaxMRUCntToBeStored", throwOnMissingValue: false);
                }

                using var owner = root.OpenSubKey(markerPath, writable: true)
                    ?? throw new InvalidOperationException("The Adobe Reader baseline marker is missing.");
                owner.DeleteValue("HadOriginal");
                owner.DeleteValue("Original", throwOnMissingValue: false);
            }
        }
    }

    private sealed record Setting(string Id, string Path, string Name, object? Value);
}
