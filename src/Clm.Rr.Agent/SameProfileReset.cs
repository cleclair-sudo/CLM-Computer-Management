using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Clm.Rr.Core;
using Clm.Rr.SameProfilePrototype;
using Microsoft.Win32.SafeHandles;

namespace Clm.Rr.Agent;

internal static class SameProfileReset
{
    public static void Run(int session, SecurityIdentifier guest, string expectedProfile, string[] directories,
        PatronBrowserSettings browsers, PatronAppBaselineSettings baseline)
    {
        PatronCleanup.Validate(directories);
        RunAsGuest(session, guest, expectedProfile, profile =>
            PrototypeReset.RunForSession(guest.Value, session, directories, browsers.Chrome, browsers.Edge,
                baseline.Firefox, baseline.ReaderRecent is not null, baseline.LibreOfficeRecent is not null));
    }

    public static void ClearFirefoxPasswords(int session, SecurityIdentifier guest)
    {
        RunAsGuest(session, guest, null, profile => PrototypeReset.ClearFirefoxPasswords(profile, session));
    }

    private static void RunAsGuest(int session, SecurityIdentifier guest, string? expectedProfile, Action<string> action)
    {
        if (!GuestSessions.Find().SequenceEqual([session]))
        {
            throw new InvalidOperationException("The guest session changed before cleanup.");
        }

        if (!WTSQueryUserToken((uint)session, out var token))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not obtain the guest session token.");
        }

        using (token)
        {
            using var identity = new WindowsIdentity(token.DangerousGetHandle());
            if (identity.User is null || !guest.Equals(identity.User)
                || new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            {
                throw new InvalidOperationException("The cleanup session is not the non-administrator guest.");
            }

            WindowsIdentity.RunImpersonated(token, () =>
            {
                var profile = GuestProfile.GetPath(guest.Value);
                if (expectedProfile is not null
                    && !string.Equals(profile, expectedProfile, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("The guest profile changed before cleanup.");
                }

                action(profile);
            });
        }

        if (!GuestSessions.Find().SequenceEqual([session]))
        {
            throw new InvalidOperationException("The guest session changed during cleanup.");
        }
    }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQueryUserToken(uint sessionId, out SafeAccessTokenHandle token);
}
