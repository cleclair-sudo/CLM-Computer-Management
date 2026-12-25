using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Clm.Rr.Core;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Clm.Rr.Agent;

internal static class GuestProfileCleanup
{
    private const string AccountName = "LIBRARY GUEST";
    private const uint AccountDisabled = 0x0002;
    private const string ProfileList = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList";
    private static string StatePath => AgentConfig.CleanupStatePath;

    public static void Begin(int sessionId, string[] directories, PatronBrowserSettings browsers,
        PatronAppBaselineSettings appBaseline)
    {
        PatronCleanup.Validate(directories);
        PatronCleanup.ValidateBrowserProfiles(directories, browsers);
        PatronCleanup.ValidateAppBaseline(directories, appBaseline);
        WithLock(() =>
        {
            if (Exists(StatePath))
            {
                throw new InvalidOperationException("A previous guest profile cleanup is still pending.");
            }

            var guest = GuestAccount.Find();
            if ((GetAccountFlags() & AccountDisabled) != 0)
            {
                throw new InvalidOperationException("The guest account is disabled. Ask an administrator to check it.");
            }

            var sessions = GuestSessions.Find();
            if (sessions.Length != 1 || sessions[0] != sessionId)
            {
                throw new InvalidOperationException("There must be exactly one guest Windows session.");
            }

            var profile = ValidatedProfilePath(guest.Value);

            var state = new CleanupState(guest.Value, profile, Mode: "same-profile",
                Directories: (string[])directories.Clone(), Browsers: browsers, AppBaseline: appBaseline);
            using (var stream = new FileStream(StatePath, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(stream, state);
                stream.Flush(flushToDisk: true);
            }

            SetAccountDisabled(guest, true);
            sessions = GuestSessions.Find();
            if (sessions.Length != 1 || sessions[0] != sessionId)
            {
                throw new InvalidOperationException(
                    "The guest Windows session changed while cleanup was being prepared.");
            }
        });
    }

    public static bool Complete(bool recoverActiveGuest)
    {
        var complete = false;
        WithLock(() =>
        {
            if (!Exists(StatePath))
            {
                var account = GuestAccount.Find();
                if (GuestSessions.Find().Length == 0 && ReadProfilePath(account.Value) is null)
                {
                    EnsureFreshProfile(account);
                    AgentWorker.Log("Created the missing LIBRARY GUEST profile.");
                }

                complete = true;
                return;
            }

            var state = ReadState();
            var guest = GuestAccount.Find();
            if (!string.Equals(state.Sid, guest.Value, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("The guest account changed while profile cleanup was pending.");
            }

            SetAccountDisabled(guest, true);
            if (state.ResetRequested)
            {
                throw new InvalidOperationException(
                    "A guest profile recovery was interrupted. Run setup again to retry the approved reset.");
            }

            if (state.Mode == "same-profile")
            {
                complete = CompleteSameProfile(state, guest, recoverActiveGuest);
                return;
            }

            if (state.Mode is not null || !state.ProfileDeleted)
            {
                throw new InvalidOperationException(
                    "A previous profile-deletion reset is pending. Administrator review is required; the profile was not deleted.");
            }

            var sessions = GuestSessions.Find();
            if (sessions.Length != 0)
            {
                if (recoverActiveGuest)
                {
                    throw new InvalidOperationException(
                        "A previous profile recovery requires the guest to sign out. Administrator review is required.");
                }

                return;
            }

            using (var loaded = Registry.Users.OpenSubKey(guest.Value))
            {
                if (loaded is not null)
                {
                    AgentWorker.Log("Guest profile cleanup is waiting for Windows to unload the guest profile.");
                    return;
                }
            }

            EnsureNoBackupProfile(guest.Value);
            var registered = ReadProfilePath(guest.Value);
            ValidateProfile(guest.Value, state.ProfilePath, requireDirectory: false);
            if (!state.ProfileDeleted)
            {
                var deletion = Stopwatch.StartNew();
                if (registered is null)
                {
                    if (Exists(state.ProfilePath))
                    {
                        throw new InvalidOperationException(
                            "The guest profile registration is missing but its directory remains. Administrator review is required.");
                    }
                }
                else
                {
                    if (!string.Equals(registered, state.ProfilePath, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException("The guest profile location changed during the session.");
                    }

                    if (!DeleteProfile(guest.Value, null, null))
                    {
                        throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not delete the guest profile.");
                    }
                }

                if (ReadProfilePath(guest.Value) is not null || Exists(state.ProfilePath))
                {
                    throw new InvalidOperationException("Windows did not completely remove the guest profile.");
                }

                state = state with { ProfileDeleted = true };
                SaveState(state);
                AgentWorker.Log($"The old guest profile was removed in {deletion.Elapsed.TotalSeconds:F1} seconds. Creating a fresh LIBRARY GUEST profile.");
            }

            var creation = Stopwatch.StartNew();
            EnsureFreshProfile(guest);
            AgentWorker.Log($"The fresh LIBRARY GUEST profile was verified in {creation.Elapsed.TotalSeconds:F1} seconds.");
            SetAccountDisabled(guest, false);
            try
            {
                File.Delete(StatePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                try
                {
                    SetAccountDisabled(guest, true);
                }
                catch (Exception disableEx) when (disableEx is Win32Exception or InvalidOperationException
                    or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    throw new InvalidOperationException(
                        "Cleanup finished, but its state could not be removed and the guest account may be enabled.",
                        new AggregateException(ex, disableEx));
                }

                throw new InvalidOperationException("Cleanup finished, but its state could not be removed.", ex);
            }

            AgentWorker.Log("Guest profile reset completed. LIBRARY GUEST is enabled for Windows sign-in.");
            complete = true;
        });
        return complete;
    }

    public static void ResetPendingProfile()
    {
        WithLock(() =>
        {
            if (!Exists(StatePath))
            {
                throw new InvalidOperationException("There is no pending guest cleanup to recover.");
            }

            var state = ReadState();
            var guest = GuestAccount.Find();
            if (!string.Equals(state.Sid, guest.Value, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("The pending cleanup belongs to a different guest account.");
            }

            if (state.Mode is not (null or "same-profile")
                || (state.Mode == "same-profile" && state.ProfileDeleted && !state.ResetRequested))
            {
                throw new InvalidOperationException("The pending cleanup state is invalid.");
            }

            SetAccountDisabled(guest, true);
            if (GuestSessions.Find().Length != 0)
            {
                throw new InvalidOperationException("Sign out LIBRARY GUEST before resetting its profile.");
            }

            using (var loaded = Registry.Users.OpenSubKey(guest.Value))
            {
                if (loaded is not null)
                {
                    throw new InvalidOperationException("Windows is still using the guest profile. Try again after it unloads.");
                }
            }

            EnsureNoBackupProfile(guest.Value);
            if (!state.ResetRequested)
            {
                // Keep an interrupted profile reset from being mistaken for completed cleanup.
                state = state with { ResetRequested = true, Cleaned = false };
                SaveState(state);
            }

            if (!state.ProfileDeleted)
            {
                DeletePendingProfile(state, guest);
                state = state with { ProfileDeleted = true };
                SaveState(state);
            }

            EnsureFreshProfile(guest);
            AgentWorker.Log("An administrator recreated the guest profile after a failed cleanup; completing recovery.");
            SetAccountDisabled(guest, false);
            try
            {
                File.Delete(StatePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                try
                {
                    SetAccountDisabled(guest, true);
                }
                catch (Exception disableEx) when (disableEx is Win32Exception or InvalidOperationException
                    or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    throw new InvalidOperationException(
                        "The recovery state could not be removed and the guest account may be enabled.",
                        new AggregateException(ex, disableEx));
                }

                throw new InvalidOperationException("The guest profile was recreated, but recovery state could not be removed.", ex);
            }
        });
    }

    private static void DeletePendingProfile(CleanupState state, SecurityIdentifier guest)
    {
        ValidateProfile(guest.Value, state.ProfilePath, requireDirectory: false);
        var registered = ReadProfilePath(guest.Value);
        if (registered is null)
        {
            if (Exists(state.ProfilePath))
            {
                throw new InvalidOperationException("The guest profile registration is missing but its directory remains.");
            }
            return;
        }

        if (!string.Equals(registered, state.ProfilePath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The guest profile location changed during cleanup.");
        }

        if (!DeleteProfile(guest.Value, null, null))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not delete the guest profile.");
        }

        if (ReadProfilePath(guest.Value) is not null || Exists(state.ProfilePath))
        {
            throw new InvalidOperationException("Windows did not completely remove the guest profile.");
        }
    }

    private static bool CompleteSameProfile(CleanupState state, SecurityIdentifier guest, bool recoverActiveGuest)
    {
        var sessions = GuestSessions.Find();
        if (sessions.Length != 0)
        {
            if (!recoverActiveGuest)
            {
                return false;
            }

            if (sessions.Length != 1)
            {
                throw new InvalidOperationException("Multiple guest sessions are open. Administrator review is required.");
            }

            if (state.Cleaned)
            {
                state = state with { Cleaned = false };
                SaveState(state);
            }

            PatronCleanup.Validate(state.Directories);
            var browsers = state.Browsers ?? new PatronBrowserSettings(false, false);
            var baseline = state.AppBaseline ?? new PatronAppBaselineSettings();
            PatronCleanup.ValidateBrowserProfiles(state.Directories!, browsers);
            PatronCleanup.ValidateAppBaseline(state.Directories!, baseline);
            SameProfileReset.Run(sessions[0], guest, state.ProfilePath, state.Directories!, browsers, baseline);
            if (baseline.Configured)
            {
                GuestAppBaselinePolicy.Apply(baseline, sessions[0]);
            }
            state = state with { Cleaned = true };
            SaveState(state);
            AgentWorker.Log("Selected same-profile cleanup locations were processed.");
            FinishSameProfile(state, guest);
            return true;
        }

        if (!state.Cleaned)
        {
            throw new InvalidOperationException(
                "The guest signed out before same-profile cleanup completed. Administrator review is required.");
        }

        using (var loaded = Registry.Users.OpenSubKey(guest.Value))
        {
            if (loaded is not null)
            {
                return false;
            }
        }

        FinishSameProfile(state, guest);
        return true;
    }

    private static void FinishSameProfile(CleanupState state, SecurityIdentifier guest)
    {
        var profile = ValidatedProfilePath(guest.Value);
        if (!string.Equals(profile, state.ProfilePath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The guest profile changed during cleanup.");
        }

        AgentWorker.Log("Same-profile cleanup finished; completing recovery.");
        SetAccountDisabled(guest, false);
        try
        {
            File.Delete(StatePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            SetAccountDisabled(guest, true);
            throw new InvalidOperationException("Cleanup finished, but its state could not be removed.", ex);
        }
    }

    private static void EnsureFreshProfile(SecurityIdentifier guest)
    {
        var registered = ReadProfilePath(guest.Value);
        if (registered is null)
        {
            // Profile creation uses the profile service's MAX_PATH-sized RPC buffer.
            var path = new StringBuilder(260);
            var result = CreateProfile(guest.Value, AccountName, path, (uint)path.Capacity);
            if (result != 0)
            {
                var error = Marshal.GetExceptionForHR(result);
                throw new InvalidOperationException(
                    $"Could not create a fresh LIBRARY GUEST profile (Windows error 0x{result:X8}): {error?.Message}",
                    error);
            }

            registered = ReadProfilePath(guest.Value)
                ?? throw new InvalidOperationException("Windows created the guest profile without registering it.");
            if (!string.Equals(registered, Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.ToString())),
                StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("The new guest profile registration does not match its directory.");
            }
        }

        EnsureNoBackupProfile(guest.Value);
        ValidateProfile(guest.Value, registered, requireDirectory: true);
        var hive = Path.Combine(registered, "NTUSER.DAT");
        if (!Exists(hive) || (File.GetAttributes(hive) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
        {
            throw new InvalidOperationException("The new guest profile does not contain a valid Windows user registry.");
        }
    }

    private static void SaveState(CleanupState state)
    {
        var temp = $"{StatePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(stream, state);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, StatePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    private static CleanupState ReadState()
    {
        if ((File.GetAttributes(StatePath) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException("The guest cleanup state cannot be a symbolic link.");
        }

        using var stream = new FileStream(StatePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var state = JsonSerializer.Deserialize<CleanupState>(stream);
        if (state is null || string.IsNullOrWhiteSpace(state.Sid) || string.IsNullOrWhiteSpace(state.ProfilePath))
        {
            throw new InvalidOperationException("The guest cleanup state is invalid. Administrator review is required.");
        }

        return state;
    }

    internal static string ValidatedProfilePath(string sid)
    {
        var profile = ReadProfilePath(sid)
            ?? throw new InvalidOperationException("The guest Windows profile could not be found.");
        ValidateProfile(sid, profile, requireDirectory: true);
        EnsureNoBackupProfile(sid);
        return profile;
    }

    private static string? ReadProfilePath(string sid)
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"{ProfileList}\{sid}");
        if (key is null)
        {
            return null;
        }

        if (key.GetValue("ProfileImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string path)
        {
            throw new InvalidOperationException("The guest profile path is missing or invalid.");
        }

        path = Environment.ExpandEnvironmentVariables(path);
        if (!Path.IsPathFullyQualified(path))
        {
            throw new InvalidOperationException("The guest profile path is not absolute.");
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private static void ValidateProfile(string sid, string path, bool requireDirectory)
    {
        var profiles = GetProfilesRoot();
        if (!string.Equals(Path.GetDirectoryName(path), profiles, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The guest profile is not directly inside the Windows profiles directory.");
        }

        var name = Path.GetFileName(path);
        if (!name.Equals(AccountName, StringComparison.OrdinalIgnoreCase)
            && !name.StartsWith(AccountName + ".", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The guest profile directory does not have the expected name.");
        }

        var exists = Exists(path);
        if (requireDirectory && !exists)
        {
            throw new InvalidOperationException("The guest profile directory is missing.");
        }

        var current = exists ? path : profiles;
        while (current is not null)
        {
            var attributes = File.GetAttributes(current);
            if ((attributes & FileAttributes.ReparsePoint) != 0
                || (attributes & FileAttributes.Directory) == 0)
            {
                throw new InvalidOperationException("The guest profile path contains a symbolic link or is not a directory.");
            }

            current = Directory.GetParent(current)?.FullName;
        }

        using var list = Registry.LocalMachine.OpenSubKey(ProfileList)
            ?? throw new InvalidOperationException("The Windows profile list is unavailable.");
        var identity = exists ? GetDirectoryIdentity(path) : (DirectoryIdentity?)null;
        foreach (var other in list.GetSubKeyNames())
        {
            if (string.Equals(other, sid, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var otherPath = ReadProfilePath(other);
            if (string.Equals(otherPath, path, StringComparison.OrdinalIgnoreCase)
                || (identity is not null && otherPath is not null && Exists(otherPath)
                    && identity.Value == GetDirectoryIdentity(otherPath)))
            {
                throw new InvalidOperationException("Another Windows profile uses the guest profile directory.");
            }
        }
    }

    private static DirectoryIdentity GetDirectoryIdentity(string path)
    {
        using var handle = CreateFile(path, 0, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var information))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not verify a Windows profile directory.");
        }

        return new DirectoryIdentity(information.VolumeSerialNumber, information.FileIndexHigh, information.FileIndexLow);
    }

    private static string GetProfilesRoot()
    {
        uint length = 0;
        if (GetProfilesDirectory(null, ref length) || Marshal.GetLastWin32Error() != 122 || length == 0)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not locate the Windows profiles directory.");
        }

        var path = new StringBuilder(checked((int)length));
        if (!GetProfilesDirectory(path, ref length))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not locate the Windows profiles directory.");
        }

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.ToString()));
        var drive = Path.GetPathRoot(root);
        if (drive is null || new DriveInfo(drive).DriveType != DriveType.Fixed)
        {
            throw new InvalidOperationException("The Windows profiles directory must be on a fixed local drive.");
        }

        return root;
    }

    private static void EnsureNoBackupProfile(string sid)
    {
        using var backup = Registry.LocalMachine.OpenSubKey($@"{ProfileList}\{sid}.bak");
        if (backup is not null)
        {
            throw new InvalidOperationException("A backup guest profile exists. Administrator review is required.");
        }
    }

    private static bool Exists(string path)
    {
        try
        {
            File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    private static uint GetAccountFlags()
    {
        var result = NetUserGetInfo(null, AccountName, 1, out var buffer);
        try
        {
            if (result != 0)
            {
                throw new Win32Exception(result, "Could not inspect the guest account.");
            }

            return Marshal.PtrToStructure<UserInfo>(buffer).Flags;
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                NetApiBufferFree(buffer);
            }
        }
    }

    private static void SetAccountDisabled(SecurityIdentifier guest, bool disabled)
    {
        if (!guest.Equals(GuestAccount.Find()))
        {
            throw new InvalidOperationException("The guest account changed during cleanup.");
        }

        var flags = GetAccountFlags();
        var updated = disabled ? flags | AccountDisabled : flags & ~AccountDisabled;
        if (updated != flags)
        {
            var result = NetUserSetInfo(null, AccountName, 1008, ref updated, out _);
            if (result != 0)
            {
                throw new Win32Exception(result, "Could not change the guest account's sign-in state.");
            }
        }

        if (((GetAccountFlags() & AccountDisabled) != 0) != disabled)
        {
            throw new InvalidOperationException("Windows did not update the guest account's sign-in state.");
        }
    }

    private static void WithLock(Action action)
    {
        using var mutex = new Mutex(false, @"Global\CLMRRGuestProfileCleanup");
        var acquired = false;
        try
        {
            try
            {
                acquired = mutex.WaitOne(0);
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
                AgentWorker.Log("A previous guest profile cleanup operation was interrupted. Resuming recovery.");
            }

            if (!acquired)
            {
                throw new InvalidOperationException("Another guest profile cleanup operation is running.");
            }

            action();
        }
        finally
        {
            if (acquired)
            {
                mutex.ReleaseMutex();
            }
        }
    }

    private sealed record CleanupState(string Sid, string ProfilePath, bool ProfileDeleted = false,
        string? Mode = null, bool Cleaned = false, string[]? Directories = null, bool ResetRequested = false,
        PatronBrowserSettings? Browsers = null, PatronAppBaselineSettings? AppBaseline = null);
    private readonly record struct DirectoryIdentity(uint Volume, uint IndexHigh, uint IndexLow);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes;
        public uint CreationTimeLow;
        public uint CreationTimeHigh;
        public uint LastAccessTimeLow;
        public uint LastAccessTimeHigh;
        public uint LastWriteTimeLow;
        public uint LastWriteTimeHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UserInfo
    {
        public IntPtr Name;
        public IntPtr Password;
        public uint PasswordAge;
        public uint Privilege;
        public IntPtr HomeDirectory;
        public IntPtr Comment;
        public uint Flags;
        public IntPtr ScriptPath;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NetUserGetInfo(string? server, string username, int level, out IntPtr buffer);

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NetUserSetInfo(string? server, string username, int level, ref uint flags, out uint parameterError);

    [DllImport("netapi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NetApiBufferFree(IntPtr buffer);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);

    [DllImport("userenv.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteProfile(string sid, string? profilePath, string? computerName);

    [DllImport("userenv.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CreateProfile(string sid, string username, StringBuilder profilePath, uint size);

    [DllImport("userenv.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProfilesDirectory(StringBuilder? path, ref uint size);
}
