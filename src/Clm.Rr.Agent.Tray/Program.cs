using System.Diagnostics;
using System.Security.Principal;

namespace Clm.Rr.Agent.Tray;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        try
        {
            if (args.Length == 1 && args[0] == "--install")
            {
                RequireAdmin();
                return TraySetup.Install() ? 0 : 2;
            }

            if (args.Length == 1 && args[0] == "--manage")
            {
                RequireAdmin();
                if (PasswordForm.Authenticate())
                {
                    Application.Run(new ControlForm());
                }

                return 0;
            }

            if (args.Length > 1 || (args.Length == 1 && args[0] != "--tray"))
            {
                throw new ArgumentException("Unknown option.");
            }

            if (!TraySetup.IsInstalled())
            {
                var answer = MessageBox.Show(
                    "Install the staff tray controls? Windows will request administrator approval.",
                    "CLM agent controls", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer == DialogResult.Yes)
                {
                    StartElevated("--install");
                }

                return 0;
            }

            Application.Run(new TrayContext());
            return 0;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException
            or UnauthorizedAccessException or System.ComponentModel.Win32Exception
            or System.Security.SecurityException or System.Security.Cryptography.CryptographicException
            or System.Text.Json.JsonException)
        {
            MessageBox.Show(ex.Message, "CLM agent controls", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    internal static void StartElevated(string argument)
    {
        var executable = Environment.ProcessPath
            ?? throw new InvalidOperationException("Could not locate the tray application.");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = true,
            Verb = "runas"
        };
        start.ArgumentList.Add(argument);
        Process.Start(start);
    }

    private static void RequireAdmin()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
        {
            throw new InvalidOperationException("Windows administrator approval is required.");
        }
    }
}
