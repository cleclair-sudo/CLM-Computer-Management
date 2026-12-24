using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Clm.Rr.Agent;

internal static class GuestSessions
{
    public static int[] Find()
    {
        if (!WTSEnumerateSessions(IntPtr.Zero, 0, 1, out var buffer, out var count))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not enumerate Windows sessions.");
        }

        try
        {
            var matches = new List<int>();
            var size = Marshal.SizeOf<SessionInfo>();
            for (var index = 0; index < count; index++)
            {
                var session = Marshal.PtrToStructure<SessionInfo>(IntPtr.Add(buffer, index * size));
                var user = Query(session.Id, 5);
                var domain = Query(session.Id, 7);
                if (string.Equals(user, "LIBRARY GUEST", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(domain, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
                {
                    matches.Add(session.Id);
                }
            }

            return matches.ToArray();
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }

    public static void LogOff(int sessionId)
    {
        if (!Find().Contains(sessionId))
        {
            return;
        }

        if (!WTSLogoffSession(IntPtr.Zero, sessionId, false))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not sign out the guest session.");
        }
    }

    private static string Query(int sessionId, int type)
    {
        if (!WTSQuerySessionInformation(IntPtr.Zero, sessionId, type, out var buffer, out _))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not inspect a Windows session.");
        }

        try
        {
            return Marshal.PtrToStringUni(buffer) ?? "";
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SessionInfo
    {
        public int Id;
        public IntPtr StationName;
        public int State;
    }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSEnumerateSessions(IntPtr server, int reserved, int version,
        out IntPtr sessions, out int count);

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQuerySessionInformation(IntPtr server, int sessionId, int infoClass,
        out IntPtr buffer, out int bytes);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSLogoffSession(IntPtr server, int sessionId,
        [MarshalAs(UnmanagedType.Bool)] bool wait);

    [DllImport("wtsapi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void WTSFreeMemory(IntPtr memory);
}
