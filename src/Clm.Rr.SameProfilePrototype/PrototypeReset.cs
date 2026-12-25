using System.Diagnostics;
using Microsoft.Win32.SafeHandles;
using Microsoft.Win32;

namespace Clm.Rr.SameProfilePrototype;

internal static class PrototypeReset
{
    private static readonly string[] AppNames =
    [
        "chrome", "msedge", "WINWORD", "EXCEL", "POWERPNT", "MSACCESS", "MSPUB", "ONENOTE"
    ];

    private static readonly string[][] Targets =
    [
        ["Desktop"],
        ["Documents"],
        ["Downloads"],
        ["Pictures"],
        ["Music"],
        ["Videos"],
        ["AppData", "Local", "Google", "Chrome", "User Data"],
        ["AppData", "Local", "Microsoft", "Edge", "User Data"],
        ["AppData", "Local", "Microsoft", "Office", "UnsavedFiles"],
        ["AppData", "Roaming", "Microsoft", "Windows", "Recent"]
    ];

    public static void Run()
    {
        MachineSafety.Check();
        var profile = GuestProfile.GetPath();
        using var current = Process.GetCurrentProcess();
        Run(profile, Registry.CurrentUser, current.SessionId, Targets, MachineSafety.Check);
    }

    public static void RunForSession(string sid, int session, string[] directories)
    {
        using var user = Registry.Users.OpenSubKey(sid)
            ?? throw new InvalidOperationException("The guest Windows registry is not loaded.");
        var profile = GuestProfile.GetPath(sid);
        var targets = directories.Select(path => path.Split('\\')).ToArray();
        Run(profile, user, session, targets, () => MachineSafety.CheckSync(user));
    }

    private static void Run(string profile, RegistryKey user, int session, string[][] targets, Action checkSafety)
    {
        checkSafety();
        GuestProfile.CheckFolders(profile, user);
        StopApps(session);
        using var root = HandleCleaner.OpenProfile(profile);
        foreach (var target in targets)
        {
            ProcessTarget(root, target, delete: false);
        }

        GuestProfile.CheckFolders(profile, user);
        foreach (var target in targets)
        {
            checkSafety();
            ProcessTarget(root, target, delete: true);
        }

        GuestProfile.CheckFolders(profile, user);
        EnsureAppsStopped(session);
    }

    private static void ProcessTarget(SafeFileHandle root, string[] target, bool delete)
    {
        try
        {
            if (delete)
            {
                HandleCleaner.Empty(root, target);
            }
            else
            {
                HandleCleaner.Inspect(root, target);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.ComponentModel.Win32Exception or System.Security.SecurityException or ArgumentException
            or OverflowException)
        {
            var action = delete ? "Cleaning" : "Inspecting";
            throw new InvalidOperationException($"{action} {string.Join("\\", target)} failed: {ex.Message}", ex);
        }
    }

    private static void StopApps(int session)
    {
        foreach (var name in AppNames)
        {
            var processes = Process.GetProcessesByName(name);
            try
            {
                foreach (var process in processes)
                {
                    if (process.SessionId != session || process.HasExited)
                    {
                        continue;
                    }

                    process.Kill();
                    if (!process.WaitForExit(10000))
                    {
                        throw new InvalidOperationException($"Could not close {name}.");
                    }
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

        EnsureAppsStopped(session);
    }

    private static void EnsureAppsStopped(int session)
    {
        foreach (var name in AppNames)
        {
            var processes = Process.GetProcessesByName(name);
            try
            {
                if (processes.Any(process => process.SessionId == session && !process.HasExited))
                {
                    throw new InvalidOperationException($"{name} is still running or restarted. Close it and retry.");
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
    }
}
