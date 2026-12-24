using Microsoft.Win32;

namespace Clm.Rr.Agent.Tray;

internal static class TraySetup
{
    private const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "CLM Agent Controls";
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "CLM-RR Agent");
    private static readonly string Data = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "CLM-RR-Agent");

    internal static string PasswordPath => Path.Combine(Data, "staff-password.dat");
    private static string Executable => Path.Combine(Folder, "Clm.Rr.Agent.Tray.exe");

    public static bool IsInstalled()
    {
        return string.Equals(Environment.ProcessPath, Executable, StringComparison.OrdinalIgnoreCase);
    }

    public static bool Install()
    {
        if (!Directory.Exists(Folder) || !Directory.Exists(Data)
            || !File.Exists(Path.Combine(Data, "agent.dat")))
        {
            throw new InvalidOperationException("Install and configure the workstation agent first.");
        }

        if ((File.GetAttributes(Folder) & FileAttributes.ReparsePoint) != 0
            || (File.GetAttributes(Data) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException("The agent folders cannot be symbolic links.");
        }

        if (File.Exists(Executable) || File.Exists(PasswordPath))
        {
            throw new InvalidOperationException("Staff controls or a staff password already exist. Setup will not overwrite them.");
        }

        using var run = Registry.LocalMachine.OpenSubKey(RunKey, writable: true)
            ?? throw new InvalidOperationException("Could not open Windows startup settings.");
        if (run.GetValue(RunName) is not null)
        {
            throw new InvalidOperationException("A CLM startup entry already exists. Setup will not overwrite it.");
        }

        var credentials = PasswordForm.CreateCredentials();
        if (credentials is null)
        {
            return false;
        }

        PasswordStore.Create(credentials);
        try
        {
            var source = Environment.ProcessPath
                ?? throw new InvalidOperationException("Could not locate the tray application.");
            File.Copy(source, Executable, overwrite: false);
            run.SetValue(RunName, $"\"{Executable}\" --tray", RegistryValueKind.String);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or InvalidOperationException or System.Security.SecurityException)
        {
            throw new InvalidOperationException(
                $"Setup did not finish: {ex.Message} A staff password or tray file may have been created; check them before retrying.", ex);
        }

        MessageBox.Show("Staff controls are installed. They will appear in the system tray after you next sign in. " +
            "You can also open Clm.Rr.Agent.Tray.exe from the CLM-RR Agent folder without administrator elevation.",
            "CLM agent controls", MessageBoxButtons.OK, MessageBoxIcon.Information);
        return true;
    }
}
