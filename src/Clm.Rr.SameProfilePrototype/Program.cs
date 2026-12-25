using System.Security.Principal;
using Clm.Rr.Agent;

namespace Clm.Rr.SameProfilePrototype;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var guest = GuestAccount.Find();
            if (identity.User is null || !guest.Equals(identity.User)
                || new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
            {
                throw new InvalidOperationException(
                    "Run this prototype only while signed in to the non-administrator LIBRARY GUEST account.");
            }

            MachineSafety.Check();
            Application.Run(new ResetForm());
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception or System.Security.SecurityException)
        {
            MessageBox.Show(ex.Message, "CLM reset prototype", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
