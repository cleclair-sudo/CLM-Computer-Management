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
        Run(profile, Registry.CurrentUser, current.SessionId, Targets, MachineSafety.Check, false, false,
            false, false, false);
    }

    public static void RunForSession(string sid, int session, string[] directories, bool chrome, bool edge,
        bool firefox, bool reader, bool libreOffice)
    {
        using var user = Registry.Users.OpenSubKey(sid)
            ?? throw new InvalidOperationException("The guest Windows registry is not loaded.");
        var profile = GuestProfile.GetPath(sid);
        var targets = directories.Select(path => path.Split('\\')).ToArray();
        Run(profile, user, session, targets, checkSafety: null, chrome, edge, firefox, reader, libreOffice);
    }

    private static void Run(string profile, RegistryKey user, int session, string[][] targets, Action? checkSafety,
        bool chrome, bool edge, bool firefox, bool reader, bool libreOffice)
    {
        checkSafety?.Invoke();
        GuestProfile.CheckFolders(profile, user);
        if (chrome)
        {
            WaitForBrowserExit("chrome", session);
        }
        if (edge)
        {
            WaitForBrowserExit("msedge", session);
        }
        var extraApps = new List<string>();
        if (firefox)
        {
            extraApps.Add("firefox");
        }
        if (reader)
        {
            extraApps.AddRange(["AcroRd32", "Acrobat"]);
        }
        if (libreOffice)
        {
            extraApps.AddRange(["soffice", "soffice.bin"]);
        }
        foreach (var name in extraApps)
        {
            WaitForBrowserExit(name, session);
        }
        StopApps(session, chrome, edge);
        using var root = HandleCleaner.OpenProfile(profile);
        foreach (var target in targets)
        {
            ProcessTarget(root, target, delete: false);
        }
        if (firefox)
        {
            FirefoxPasswordCleanup.Run(root, delete: false);
        }

        GuestProfile.CheckFolders(profile, user);
        foreach (var target in targets)
        {
            checkSafety?.Invoke();
            ProcessTarget(root, target, delete: true);
        }
        if (firefox)
        {
            DeleteFirefoxPasswords(root, session);
        }

        GuestProfile.CheckFolders(profile, user);
        EnsureAppsStopped(session);
        foreach (var name in extraApps)
        {
            EnsureAppStopped(name, session);
        }
    }

    public static void ClearFirefoxPasswords(string profile, int session)
    {
        EnsureAppStopped("firefox", session);
        using var root = HandleCleaner.OpenProfile(profile);
        FirefoxPasswordCleanup.Run(root, delete: false);
        DeleteFirefoxPasswords(root, session);
    }

    private static void DeleteFirefoxPasswords(SafeFileHandle root, int session)
    {
        EnsureAppStopped("firefox", session);
        FirefoxPasswordCleanup.Run(root, delete: true);
        EnsureAppStopped("firefox", session);
        FirefoxPasswordCleanup.Run(root, delete: false, requireEmpty: true);
    }

    private static void WaitForBrowserExit(string name, int session)
    {
        var timeout = Stopwatch.StartNew();
        while (true)
        {
            var running = false;
            var processes = Process.GetProcessesByName(name);
            try
            {
                foreach (var process in processes)
                {
                    if (process.SessionId != session || process.HasExited)
                    {
                        continue;
                    }

                    running = true;
                }
            }
            finally
            {
                foreach (var process in processes)
                {
                    process.Dispose();
                }
            }

            if (!running)
            {
                return;
            }
            if (timeout.Elapsed >= TimeSpan.FromSeconds(30))
            {
                throw new InvalidOperationException($"{name} could not close normally. Ask staff to close it and retry.");
            }

            Thread.Sleep(250);
        }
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

    private static void StopApps(int session, bool chrome, bool edge)
    {
        foreach (var name in AppNames)
        {
            if ((chrome && name == "chrome") || (edge && name == "msedge"))
            {
                continue;
            }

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
            EnsureAppStopped(name, session);
        }
    }

    private static void EnsureAppStopped(string name, int session)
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
