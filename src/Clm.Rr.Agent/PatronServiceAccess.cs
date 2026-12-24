using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Clm.Rr.Agent;

internal static class PatronServiceAccess
{
    private const int DaclInformation = 0x4;
    private const int ReadControl = 0x20000;
    private const int WriteDac = 0x40000;
    private const int ProcessQueryLimitedInformation = 0x1000;
    private const int TokenQuery = 0x8;

    public static void AllowGuestVerification(SecurityIdentifier guest)
    {
        var process = GetCurrentProcess();
        if (!OpenProcessToken(process, ReadControl | WriteDac, out var token))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not configure agent token access.");
        }

        using (token)
        {
            GrantQuery(token.DangerousGetHandle(), guest, TokenQuery);
            GrantQuery(process, guest, ProcessQueryLimitedInformation);
        }
    }

    private static void GrantQuery(IntPtr handle, SecurityIdentifier guest, int access)
    {
        if (GetKernelObjectSecurity(handle, DaclInformation, null, 0, out var size))
        {
            throw new InvalidOperationException("The agent security descriptor returned an unexpected size.");
        }

        var error = Marshal.GetLastWin32Error();
        if (error != 122 || size <= 0)
        {
            throw new Win32Exception(error, "Could not read agent security settings.");
        }

        var bytes = new byte[size];
        if (!GetKernelObjectSecurity(handle, DaclInformation, bytes, bytes.Length, out _))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not read agent security settings.");
        }

        var raw = new RawSecurityDescriptor(bytes, 0);
        if (raw.DiscretionaryAcl is null)
        {
            throw new InvalidOperationException("The agent security descriptor has no access restrictions.");
        }

        var security = new CommonSecurityDescriptor(false, false, raw);
        var acl = security.DiscretionaryAcl
            ?? throw new InvalidOperationException("The agent security descriptor has no access restrictions.");
        acl.AddAccess(AccessControlType.Allow, guest, access,
            InheritanceFlags.None, PropagationFlags.None);
        var updated = new byte[security.BinaryLength];
        security.GetBinaryForm(updated, 0);
        if (!SetKernelObjectSecurity(handle, DaclInformation, updated))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not update agent security settings.");
        }
    }

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("advapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr process, int access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetKernelObjectSecurity(IntPtr handle, int information,
        [Out] byte[]? descriptor, int length, out int needed);

    [DllImport("advapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetKernelObjectSecurity(IntPtr handle, int information, byte[] descriptor);
}
