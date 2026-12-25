using System.Security.Principal;
using Microsoft.Win32;

namespace Clm.Rr.Agent;

internal static class SameProfileInspection
{
    private const string ShellFolders = @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";
    private const string ClipboardPolicy = @"SOFTWARE\Policies\Microsoft\Windows\System";

    private static readonly (string Name, string Value, string Folder)[] UserFolders =
    [
        ("Desktop", "Desktop", "Desktop"),
        ("Documents", "Personal", "Documents"),
        ("Downloads", "{374DE290-123F-4565-9164-39C4925E467B}", "Downloads"),
        ("Pictures", "My Pictures", "Pictures"),
        ("Music", "My Music", "Music"),
        ("Videos", "My Video", "Videos")
    ];

    private static readonly (string Name, string Path)[] AppFolders =
    [
        ("Chrome data", @"AppData\Local\Google\Chrome\User Data"),
        ("Edge data", @"AppData\Local\Microsoft\Edge\User Data"),
        ("Temporary files", @"AppData\Local\Temp"),
        ("Recent items", @"AppData\Roaming\Microsoft\Windows\Recent"),
        ("Office unsaved files", @"AppData\Local\Microsoft\Office\UnsavedFiles")
    ];

    public static bool Inspect()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
        {
            throw new InvalidOperationException("Run the cleanup inspection as a Windows administrator.");
        }

        var guest = GuestAccount.Find();
        var profile = GuestProfileCleanup.ValidatedProfilePath(guest.Value);
        var sessions = GuestSessions.Find();

        Console.WriteLine("Same-profile cleanup inspection (read-only)");
        Console.WriteLine("This does not delete data, inspect folder contents, or prove that cleanup is safe.");
        Console.WriteLine($"Guest Windows sessions: {sessions.Length}");

        using var shell = Registry.Users.OpenSubKey($@"{guest.Value}\{ShellFolders}");
        if (shell is null)
        {
            Console.WriteLine("Guest folder settings: unavailable. Sign in to LIBRARY GUEST before inspecting them.");
        }
        else
        {
            Console.WriteLine("Guest folder settings:");
            foreach (var folder in UserFolders)
            {
                var expected = Path.Combine(profile, folder.Folder);
                var value = shell.GetValue(folder.Value, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                var setting = FolderSetting(value, profile, expected);
                Console.WriteLine($"  {folder.Name}: {setting}; {PathStatus(expected)}");
            }
        }

        Console.WriteLine("Known application locations:");
        foreach (var folder in AppFolders)
        {
            Console.WriteLine($"  {folder.Name}: {PathStatus(Path.Combine(profile, folder.Path))}");
        }

        using var policy = Registry.LocalMachine.OpenSubKey(ClipboardPolicy);
        Console.WriteLine($"Clipboard history policy: {PolicyStatus(policy, "AllowClipboardHistory")}");
        Console.WriteLine($"Cross-device clipboard policy: {PolicyStatus(policy, "AllowCrossDeviceClipboard")}");
        Console.WriteLine("Policy values may be overridden or unsupported. Pinned clipboard history may remain.");
        Console.WriteLine("Nested links, concurrent changes, application state, and cloud data are not checked.");
        Console.WriteLine("Same-profile cleanup is not implemented.");

        return shell is not null;
    }

    private static string FolderSetting(object? value, string profile, string expected)
    {
        if (value is not string path || string.IsNullOrWhiteSpace(path))
        {
            return "setting unavailable";
        }

        path = path.Replace("%USERPROFILE%", profile, StringComparison.OrdinalIgnoreCase);
        if (path.Contains('%') || !Path.IsPathFullyQualified(path))
        {
            return "setting cannot be resolved";
        }

        var actual = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)
            ? "default location"
            : "redirected or customized; requires review";
    }

    private static string PathStatus(string path)
    {
        var current = Path.GetFullPath(path);
        while (true)
        {
            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(current);
            }
            catch (FileNotFoundException)
            {
                return "location or parent is missing";
            }
            catch (DirectoryNotFoundException)
            {
                return "location or parent is missing";
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                return "link or reparse point detected; requires review";
            }

            if ((attributes & FileAttributes.Directory) == 0)
            {
                return "location or parent is not a directory";
            }

            var parent = Path.GetDirectoryName(current);
            if (parent is null)
            {
                return "no link found in location or parents";
            }

            current = parent;
        }
    }

    private static string PolicyStatus(RegistryKey? key, string name)
    {
        return key?.GetValue(name) switch
        {
            int value when value == 0 => "configured off",
            int value when value == 1 => "configured on",
            null => "not configured",
            _ => "unexpected value; requires review"
        };
    }
}
