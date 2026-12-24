using System.Security.Principal;

namespace Clm.Rr.Patron;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        if (!IsGuestAccount())
        {
            MessageBox.Show("The patron screen can only run in the separate, non-administrator LIBRARY GUEST account.",
                "Public computer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        Application.Run(new PatronForm());
    }

    private static bool IsGuestAccount()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var guest = new NTAccount(Environment.MachineName, "LIBRARY GUEST")
                .Translate(typeof(SecurityIdentifier));
            if (!guest.Equals(identity.User) || identity.Groups is null)
            {
                return false;
            }

            return !identity.Groups.OfType<SecurityIdentifier>()
                .Any(group => group.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid));
        }
        catch (IdentityNotMappedException)
        {
            return false;
        }
    }
}
