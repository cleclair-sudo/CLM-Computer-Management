using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.ServiceProcess;
using Clm.Rr.Agent;
using Microsoft.Win32;

namespace Clm.Rr.Agent.Installer;

internal static class GuestLogonSetup
{
    private const string ProviderId = "{7D59C953-4023-4FA9-85B7-638ECC610854}";
    private const string DisplayName = "CLM Library Guest";
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "CLM-RR Agent");

    public static SecurityIdentifier Check()
    {
        if (!Environment.Is64BitOperatingSystem)
        {
            throw new InvalidOperationException("The patron sign-in component requires 64-bit Windows.");
        }

        using var winlogon = Registry.LocalMachine.OpenSubKey(
            @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon");
        if (string.Equals(winlogon?.GetValue("AutoAdminLogon")?.ToString(), "1", StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Turn off automatic Windows sign-in before installing patron sign-in.");
        }

        var guest = GuestAccount.Find();
        if (GuestSessions.Find().Length != 0)
        {
            throw new InvalidOperationException("Sign out LIBRARY GUEST before configuring patron sign-in.");
        }

        return guest;
    }

    public static void Install(SecurityIdentifier guest, string? currentPassword)
    {
        if (!guest.Equals(Check()))
        {
            throw new InvalidOperationException("The guest account changed during setup.");
        }

        var path = InstallProvider();
        if (GuestCredentialStore.IsConfigured)
        {
            GuestCredentialStore.Load();
        }
        else
        {
            if (currentPassword is null)
            {
                throw new InvalidOperationException("The current guest password is required.");
            }

            SetManagedPassword(guest, currentPassword);
        }

        GuestCredentialStore.MarkConfigured();
        try
        {
            using var service = new ServiceController("CLMRRAgent");
            service.Refresh();
            if (service.Status == ServiceControllerStatus.Running)
            {
                service.Stop();
                service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
            }
            else if (service.Status != ServiceControllerStatus.Stopped)
            {
                throw new InvalidOperationException("Wait for the agent service to finish changing state.");
            }

            service.Start();
            service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception
            or System.ServiceProcess.TimeoutException)
        {
            throw new InvalidOperationException(
                "The guest password and sign-in component may have been configured, but the agent service "
                + $"could not be started: {ex.Message} Use a separate Windows administrator account for recovery.", ex);
        }

        try
        {
            RegisterProvider(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or InvalidOperationException or System.Security.SecurityException)
        {
            throw new InvalidOperationException(
                "The guest password may have been changed, but the sign-in provider could not be registered. "
                + $"Use a separate Windows administrator account for recovery: {ex.Message}", ex);
        }
    }

    private static string InstallProvider()
    {
        using var resource = typeof(GuestLogonSetup).Assembly.GetManifestResourceStream("Clm.Rr.WindowsLogon.dll")
            ?? throw new InvalidOperationException("The Windows sign-in component is missing from this installer.");
        using var memory = new MemoryStream();
        resource.CopyTo(memory);
        var bytes = memory.ToArray();
        var digest = Convert.ToHexString(SHA256.HashData(bytes));
        var path = Path.Combine(Folder, $"Clm.Rr.WindowsLogon-{digest}.dll");
        if (File.Exists(path))
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0
                || !SHA256.HashData(File.ReadAllBytes(path)).AsSpan().SequenceEqual(SHA256.HashData(bytes)))
            {
                throw new InvalidOperationException("An unexpected Windows sign-in component is already present.");
            }
        }
        else
        {
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            file.Write(bytes);
            file.Flush(flushToDisk: true);
        }

        AgentInstaller.SecureExecutable(path);
        return path;
    }

    private static void RegisterProvider(string path)
    {
        var classPath = $@"SOFTWARE\Classes\CLSID\{ProviderId}\InprocServer32";
        var providerPath = $@"SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\{ProviderId}";
        using (var existing = Registry.LocalMachine.OpenSubKey(classPath))
        {
            var oldPath = existing?.GetValue(null) as string;
            if (oldPath is not null
                && (!string.Equals(Path.GetDirectoryName(oldPath), Folder, StringComparison.OrdinalIgnoreCase)
                    || !Path.GetFileName(oldPath).StartsWith("Clm.Rr.WindowsLogon-", StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("The existing Windows sign-in registration is unexpected.");
            }
        }

        using (var existing = Registry.LocalMachine.OpenSubKey(providerPath))
        {
            var name = existing?.GetValue(null) as string;
            if (existing is not null && !string.Equals(name, DisplayName, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The existing Windows sign-in provider is unexpected.");
            }
        }

        using var classKey = Registry.LocalMachine.CreateSubKey(classPath)
            ?? throw new InvalidOperationException("Could not register the Windows sign-in component.");
        classKey.SetValue(null, path, RegistryValueKind.String);
        classKey.SetValue("ThreadingModel", "Apartment", RegistryValueKind.String);
        using var providerKey = Registry.LocalMachine.CreateSubKey(providerPath)
            ?? throw new InvalidOperationException("Could not register the library sign-in provider.");
        providerKey.SetValue(null, DisplayName, RegistryValueKind.String);
    }

    private static void SetManagedPassword(SecurityIdentifier guest, string currentPassword)
    {
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) + "aA1!";
        GuestCredentialStore.Create(new GuestCredential(guest.Value, password));
        var oldPointer = IntPtr.Zero;
        var newPointer = IntPtr.Zero;
        var changed = false;
        try
        {
            oldPointer = Marshal.StringToHGlobalUni(currentPassword);
            newPointer = Marshal.StringToHGlobalUni(password);
            var result = NetUserChangePassword(Environment.MachineName, "LIBRARY GUEST", oldPointer, newPointer);
            if (result != 0)
            {
                throw new Win32Exception(result, "Could not change the guest password. Check the current password and Windows password policy.");
            }

            changed = true;
        }
        finally
        {
            if (oldPointer != IntPtr.Zero)
            {
                Marshal.ZeroFreeGlobalAllocUnicode(oldPointer);
            }

            if (newPointer != IntPtr.Zero)
            {
                Marshal.ZeroFreeGlobalAllocUnicode(newPointer);
            }

            if (!changed)
            {
                GuestCredentialStore.RemoveNewCredential();
            }
        }
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NetUserChangePassword(string domain, string username, IntPtr oldPassword,
        IntPtr newPassword);
}
