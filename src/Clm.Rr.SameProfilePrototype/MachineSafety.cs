using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Clm.Rr.SameProfilePrototype;

internal static class MachineSafety
{
    public static void Check()
    {
        RefuseInstalledAgent();
        RefuseAgentExecutable();
        CheckSync(Registry.CurrentUser);
    }

    private static void RefuseInstalledAgent()
    {
        var manager = OpenSCManager(null, null, 1);
        if (manager == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not check the CLM agent service.");
        }

        try
        {
            var service = OpenService(manager, "CLMRRAgent", 4);
            if (service != IntPtr.Zero)
            {
                CloseServiceHandle(service);
                throw new InvalidOperationException(
                    "This standalone prototype cannot run while the CLM agent is installed. "
                    + "Its existing cleanup task may delete the whole guest profile. Use a separate test installation.");
            }

            var error = Marshal.GetLastWin32Error();
            if (error != 1060)
            {
                throw new Win32Exception(error, "Could not check whether the CLM agent is installed.");
            }
        }
        finally
        {
            CloseServiceHandle(manager);
        }
    }

    private static void RefuseAgentExecutable()
    {
        var executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "CLM-RR Agent", "Clm.Rr.Agent.exe");
        try
        {
            File.GetAttributes(executable);
        }
        catch (FileNotFoundException)
        {
            return;
        }
        catch (DirectoryNotFoundException)
        {
            return;
        }

        throw new InvalidOperationException(
            "An installed CLM agent executable was found. Its cleanup task may delete the guest profile. "
            + "Use a separate test installation.");
    }

    public static void CheckSync(RegistryKey user)
    {
        using var root = user.OpenSubKey(@"Software\Microsoft\OneDrive");
        using var accounts = root?.OpenSubKey("Accounts");
        if (root?.GetValue("UserFolder") is string { Length: > 0 }
            || accounts?.GetSubKeyNames().Length > 0)
        {
            throw new InvalidOperationException(
                "A OneDrive sync account is configured. This prototype will not delete files while sync may propagate changes.");
        }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr OpenSCManager(string? machine, string? database, uint access);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr OpenService(IntPtr manager, string name, uint access);

    [DllImport("advapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr handle);
}
