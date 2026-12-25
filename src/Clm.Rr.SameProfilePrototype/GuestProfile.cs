using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace Clm.Rr.SameProfilePrototype;

internal static class GuestProfile
{
    private const string ProfileList = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList";
    private const string ShellFolders = @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";
    private static readonly (string Value, string Folder)[] Folders =
    [
        ("Desktop", "Desktop"),
        ("Personal", "Documents"),
        ("{374DE290-123F-4565-9164-39C4925E467B}", "Downloads"),
        ("My Pictures", "Pictures"),
        ("My Music", "Music"),
        ("My Video", "Videos")
    ];

    public static string GetPath()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User?.Value
            ?? throw new InvalidOperationException("The current Windows user could not be identified.");
        return GetPath(sid);
    }

    public static string GetPath(string sid)
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"{ProfileList}\{sid}")
            ?? throw new InvalidOperationException("The guest profile registration is unavailable.");
        if (key.GetValue("ProfileImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string value)
        {
            throw new InvalidOperationException("The guest profile location is unavailable.");
        }

        var profile = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Environment.ExpandEnvironmentVariables(value)));
        var profiles = ProfilesDirectory();
        var name = Path.GetFileName(profile);
        if (!string.Equals(Path.GetDirectoryName(profile), profiles, StringComparison.OrdinalIgnoreCase)
            || (!name.Equals("LIBRARY GUEST", StringComparison.OrdinalIgnoreCase)
                && !name.StartsWith("LIBRARY GUEST.", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("The guest profile is not in the expected Windows profiles directory.");
        }

        var drive = Path.GetPathRoot(profile)
            ?? throw new InvalidOperationException("The guest profile drive is unavailable.");
        var info = new DriveInfo(drive);
        if (info.DriveType != DriveType.Fixed || !info.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The prototype requires a local NTFS guest profile.");
        }

        using var list = Registry.LocalMachine.OpenSubKey(ProfileList)
            ?? throw new InvalidOperationException("The Windows profile list is unavailable.");
        if (list.OpenSubKey(sid + ".bak") is RegistryKey backup)
        {
            backup.Dispose();
            throw new InvalidOperationException("A backup guest profile exists. Administrator review is required.");
        }

        foreach (var other in list.GetSubKeyNames())
        {
            if (other.Equals(sid, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            using var entry = list.OpenSubKey(other);
            if (entry?.GetValue("ProfileImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string otherPath
                && Path.IsPathFullyQualified(Environment.ExpandEnvironmentVariables(otherPath))
                && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(Environment.ExpandEnvironmentVariables(otherPath))),
                    profile, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Another Windows profile uses the guest profile directory.");
            }
        }

        return profile;
    }

    public static void CheckFolders(string profile)
    {
        CheckFolders(profile, Registry.CurrentUser);
    }

    public static void CheckFolders(string profile, RegistryKey user)
    {
        using var shell = user.OpenSubKey(ShellFolders)
            ?? throw new InvalidOperationException("Guest folder settings are unavailable.");
        foreach (var folder in Folders)
        {
            if (shell.GetValue(folder.Value, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string value)
            {
                throw new InvalidOperationException($"The {folder.Folder} location cannot be verified.");
            }

            var path = value.Replace("%USERPROFILE%", profile, StringComparison.OrdinalIgnoreCase);
            if (path.Contains('%') || !Path.IsPathFullyQualified(path)
                || !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)),
                    Path.Combine(profile, folder.Folder), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"{folder.Folder} is redirected or customized. The prototype will not delete it.");
            }
        }
    }

    private static string ProfilesDirectory()
    {
        uint size = 0;
        if (GetProfilesDirectory(null, ref size) || Marshal.GetLastWin32Error() != 122 || size == 0)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not locate the Windows profiles directory.");
        }

        var path = new StringBuilder(checked((int)size));
        if (!GetProfilesDirectory(path, ref size))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not locate the Windows profiles directory.");
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.ToString()));
    }

    [DllImport("userenv.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProfilesDirectory(StringBuilder? path, ref uint size);
}
