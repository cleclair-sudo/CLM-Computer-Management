using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace Clm.Rr.Agent;

internal static class GuestAccount
{
    public static SecurityIdentifier Find()
    {
        SecurityIdentifier sid;
        try
        {
            sid = (SecurityIdentifier)new NTAccount(Environment.MachineName, "LIBRARY GUEST")
                .Translate(typeof(SecurityIdentifier));
        }
        catch (IdentityNotMappedException ex)
        {
            throw new InvalidOperationException("Create a separate local LIBRARY GUEST account first.", ex);
        }

        var result = NetUserGetLocalGroups(null, "LIBRARY GUEST", 0, 1, out var buffer,
            uint.MaxValue, out var count, out _);
        try
        {
            if (result != 0)
            {
                throw new Win32Exception(result, "Could not inspect the guest account.");
            }

            var admin = (NTAccount)new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null)
                .Translate(typeof(NTAccount));
            var name = admin.Value.Split('\\').Last();
            for (var index = 0; index < count; index++)
            {
                var group = Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, index * IntPtr.Size));
                if (string.Equals(group, name, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("The guest account cannot be a Windows administrator.");
                }
            }
        }
        finally
        {
            if (buffer != IntPtr.Zero)
            {
                NetApiBufferFree(buffer);
            }
        }

        return sid;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NetUserGetLocalGroups(string? server, string username, int level, int flags,
        out IntPtr buffer, uint preferredLength, out int entriesRead, out int totalEntries);

    [DllImport("netapi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NetApiBufferFree(IntPtr buffer);
}
