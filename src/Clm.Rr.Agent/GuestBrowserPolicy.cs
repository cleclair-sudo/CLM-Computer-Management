using Clm.Rr.Core;
using Clm.Rr.WindowsUi;
using Microsoft.Win32;

namespace Clm.Rr.Agent;

internal static class GuestBrowserPolicy
{
    private const string ChromePath = @"Software\Policies\Google\Chrome";
    private const string EdgePath = @"Software\Policies\Microsoft\Edge";
    private const string MarkerRoot = @"Software\Policies\CLM-RR\Browsers";

    private static readonly Setting[] Chrome =
    [
        new(ChromePath, "IncognitoModeAvailability", 2),
        new(ChromePath, "DefaultBrowserSettingEnabled", 0),
        new(ChromePath, "BrowserSignin", 0),
        new(ChromePath, "SyncDisabled", 1),
        new(ChromePath, "BackgroundModeEnabled", 0),
        new(ChromePath, "AllowDeletingBrowserHistory", 1),
        new(ChromePath + @"\ClearBrowsingDataOnExitList", "1", "browsing_history"),
        new(ChromePath + @"\ClearBrowsingDataOnExitList", "2", "download_history"),
        new(ChromePath + @"\ClearBrowsingDataOnExitList", "3", "cookies_and_other_site_data"),
        new(ChromePath + @"\ClearBrowsingDataOnExitList", "4", "cached_images_and_files"),
        new(ChromePath + @"\ClearBrowsingDataOnExitList", "5", "password_signin"),
        new(ChromePath + @"\ClearBrowsingDataOnExitList", "6", "autofill"),
        new(ChromePath + @"\ClearBrowsingDataOnExitList", "7", "hosted_app_data")
    ];

    private static readonly Setting[] Edge =
    [
        new(EdgePath, "InPrivateModeAvailability", 2),
        new(EdgePath, "HideFirstRunExperience", 1),
        new(EdgePath, "DefaultBrowserSettingEnabled", 0),
        new(EdgePath, "BrowserSignin", 0),
        new(EdgePath, "SyncDisabled", 1),
        new(EdgePath, "BackgroundModeEnabled", 0),
        new(EdgePath, "StartupBoostEnabled", 0),
        new(EdgePath, "ClearBrowsingDataOnExit", 1),
        new(EdgePath, "PasswordDeleteOnBrowserCloseEnabled", 0)
    ];

    public static void Apply(PatronBrowserSettings settings)
    {
        GuestUserPolicy.WithPolicy(root =>
        {
            var guest = GuestAccount.Find();
            using var user = Registry.Users.OpenSubKey(guest.Value, writable: true)
                ?? throw new InvalidOperationException("The guest registry is not loaded for browser policy.");

            Validate(root, "Chrome", Chrome, settings.Chrome);
            Validate(user, "Chrome", Chrome, settings.Chrome);
            Validate(root, "Edge", Edge, settings.Edge);
            Validate(user, "Edge", Edge, settings.Edge);
            if (settings.Chrome)
            {
                RefuseMachinePolicy("Chrome", Chrome);
            }
            if (settings.Edge)
            {
                RefuseMachinePolicy("Edge", Edge);
                RefuseCookieExceptions(root);
                RefuseCookieExceptions(user);
            }

            Update(root, "Chrome", Chrome, settings.Chrome);
            Update(user, "Chrome", Chrome, settings.Chrome);
            Update(root, "Edge", Edge, settings.Edge);
            Update(user, "Edge", Edge, settings.Edge);
            return true;
        });
    }

    private static void Validate(RegistryKey root, string browser, Setting[] settings, bool enabled)
    {
        using var marker = root.OpenSubKey($@"{MarkerRoot}\{browser}");
        var owned = marker?.GetValue("Managed");
        if (owned is not null && owned is not 1)
        {
            throw new InvalidOperationException($"The saved {browser} policy marker is invalid.");
        }

        if (owned is null && !enabled)
        {
            return;
        }

        foreach (var setting in settings)
        {
            using var key = root.OpenSubKey(setting.Path);
            var value = key?.GetValue(setting.Name);
            if ((owned is null && value is not null) || (owned is not null && !Equals(value, setting.Value)))
            {
                throw new InvalidOperationException(
                    $"A conflicting {browser} policy exists or was changed outside CLM. Ask staff to review it.");
            }
        }

        if (browser == "Chrome")
        {
            using var list = root.OpenSubKey(ChromePath + @"\ClearBrowsingDataOnExitList");
            if (list is not null && (list.GetSubKeyNames().Length != 0
                || list.GetValueNames().Any(name => !settings.Any(item =>
                    item.Path.EndsWith(@"\ClearBrowsingDataOnExitList", StringComparison.OrdinalIgnoreCase)
                    && item.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))))
            {
                throw new InvalidOperationException("Chrome's clear-on-exit policy contains conflicting entries.");
            }
        }
    }

    private static void RefuseMachinePolicy(string browser, Setting[] settings)
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            foreach (var setting in settings)
            {
                using var key = machine.OpenSubKey(setting.Path);
                if (key?.GetValue(setting.Name) is not null)
                {
                    throw new InvalidOperationException($"A computer-wide {browser} policy conflicts with CLM.");
                }
            }

            if (browser == "Chrome")
            {
                using var list = machine.OpenSubKey(ChromePath + @"\ClearBrowsingDataOnExitList");
                if (list is not null && (list.GetValueNames().Length != 0 || list.GetSubKeyNames().Length != 0))
                {
                    throw new InvalidOperationException("A computer-wide Chrome clear-on-exit policy conflicts with CLM.");
                }
            }
            else
            {
                RefuseCookieExceptions(machine);
            }
        }
    }

    private static void RefuseCookieExceptions(RegistryKey root)
    {
        using var list = root.OpenSubKey(EdgePath + @"\SaveCookiesOnExit");
        if (list is not null && (list.GetValueNames().Length != 0 || list.GetSubKeyNames().Length != 0))
        {
            throw new InvalidOperationException("An Edge policy preserves cookies on exit. Ask staff to review it.");
        }
    }

    private static void Update(RegistryKey root, string browser, Setting[] settings, bool enabled)
    {
        using var marker = root.OpenSubKey($@"{MarkerRoot}\{browser}");
        var owned = marker?.GetValue("Managed") is int value && value == 1;
        if (!enabled && !owned)
        {
            return;
        }

        foreach (var setting in settings)
        {
            using var key = enabled ? root.CreateSubKey(setting.Path) : root.OpenSubKey(setting.Path, writable: true);
            if (key is null)
            {
                throw new InvalidOperationException($"Could not update the {browser} policy.");
            }

            if (enabled)
            {
                var kind = setting.Value is int ? RegistryValueKind.DWord : RegistryValueKind.String;
                key.SetValue(setting.Name, setting.Value, kind);
            }
            else
            {
                key.DeleteValue(setting.Name);
            }
        }

        if (enabled)
        {
            using var key = root.CreateSubKey($@"{MarkerRoot}\{browser}")
                ?? throw new InvalidOperationException($"Could not mark the {browser} policy.");
            key.SetValue("Managed", 1, RegistryValueKind.DWord);
        }
        else
        {
            using var key = root.OpenSubKey($@"{MarkerRoot}\{browser}", writable: true)
                ?? throw new InvalidOperationException($"Could not remove the {browser} policy marker.");
            key.DeleteValue("Managed");
        }
    }

    private sealed record Setting(string Path, string Name, object Value);
}
