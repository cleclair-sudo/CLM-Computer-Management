using System.Security.Principal;

namespace Clm.Rr.Patron;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (!IsGuestAccount())
        {
            MessageBox.Show("The patron screen can only run in the separate, non-administrator LIBRARY GUEST account.",
                "Public computer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (args.Length == 0)
        {
            PatronSupervisor.Run();
        }
        else if (args.Length == 1 && args[0] == "--screen")
        {
            RunScreen();
        }
        else
        {
            MessageBox.Show("The patron screen received an invalid startup option.",
                "Public computer", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Environment.ExitCode = 1;
        }
    }

    private static void RunScreen()
    {
        using var screen = new Mutex(true, PatronSupervisor.ScreenMutex, out var ownsScreen);
        if (!ownsScreen)
        {
            Environment.ExitCode = PatronSupervisor.ScreenAlreadyRunning;
            return;
        }

        try
        {
            Application.Run(new PatronForm());
        }
        finally
        {
            screen.ReleaseMutex();
        }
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
