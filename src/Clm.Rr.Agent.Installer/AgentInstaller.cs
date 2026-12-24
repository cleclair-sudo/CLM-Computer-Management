using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using Clm.Rr.Agent;
using Microsoft.Win32;

namespace Clm.Rr.Agent.Installer;

internal static class AgentInstaller
{
    private const string ServiceName = "CLMRRAgent";

    public static bool Install(AgentConfig config)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "CLM-RR Agent");
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "CLM-RR-Agent");
        var executable = Path.Combine(folder, "Clm.Rr.Agent.exe");
        var services = ServiceController.GetServices();
        bool exists;
        try
        {
            exists = services.Any(service =>
                string.Equals(service.ServiceName, ServiceName, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            foreach (var service in services)
            {
                service.Dispose();
            }
        }

        if (exists)
        {
            Reconfigure(config, folder, data, executable);
            return true;
        }

        if (Directory.Exists(folder) || File.Exists(folder) || Directory.Exists(data) || File.Exists(data))
        {
            throw new InvalidOperationException("An agent installation or configuration already exists. This installer will not overwrite it.");
        }

        using var source = typeof(AgentInstaller).Assembly.GetManifestResourceStream("Clm.Rr.Agent.exe")
            ?? throw new InvalidOperationException("The agent executable is missing from this installer.");
        try
        {
            SecureFolder(folder);
            using (var destination = new FileStream(executable, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                source.CopyTo(destination);
            }

            SecureExecutable(executable);
            AgentConfig.Save(config);
            RunSc("create", ServiceName, "binPath=", $"\"{executable}\"",
                "start=", "auto", "DisplayName=", "CLM-RR Agent");
            ConfigureRecovery();
            RunSc("start", ServiceName);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException
            or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            throw new InvalidOperationException(
                $"Installation did not finish: {ex.Message} Files, configuration, or a service may have been created. Check them before retrying.", ex);
        }

        return false;
    }

    private static void Reconfigure(AgentConfig config, string folder, string data, string executable)
    {
        if (!Directory.Exists(folder) || !Directory.Exists(data) || !File.Exists(executable)
            || !File.Exists(Path.Combine(data, "agent.dat")))
        {
            throw new InvalidOperationException("The existing agent installation is incomplete. Check it before retrying.");
        }

        if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0
            || (File.GetAttributes(data) & FileAttributes.ReparsePoint) != 0
            || (File.GetAttributes(executable) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException("Agent files and folders cannot be symbolic links.");
        }

        using var serviceKey = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{ServiceName}");
        var imagePath = (serviceKey?.GetValue("ImagePath") as string)?.Trim();
        var serviceAccount = serviceKey?.GetValue("ObjectName") as string;
        if (!string.Equals(imagePath, executable, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(imagePath, $"\"{executable}\"", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The existing service does not use the expected agent executable.");
        }

        if (!string.Equals(serviceAccount, "LocalSystem", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The existing agent service does not run as LocalSystem.");
        }

        SecureFolder(folder);
        SecureExecutable(executable);
        ConfigureRecovery();
        using var service = new ServiceController(ServiceName);
        service.Refresh();
        var wasRunning = service.Status == ServiceControllerStatus.Running;
        if (!wasRunning && service.Status != ServiceControllerStatus.Stopped)
        {
            throw new InvalidOperationException("Wait for the agent service to finish changing state, then retry.");
        }

        var temp = Path.Combine(folder, $".agent-update-{Guid.NewGuid():N}.exe");
        var backup = Path.Combine(folder, $".agent-backup-{Guid.NewGuid():N}.exe");
        var replaced = false;
        var updated = false;
        try
        {
            using (var source = typeof(AgentInstaller).Assembly.GetManifestResourceStream("Clm.Rr.Agent.exe")
                ?? throw new InvalidOperationException("The agent executable is missing from this installer."))
            using (var destination = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                source.CopyTo(destination);
            }

            if (wasRunning)
            {
                service.Stop();
                service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
            }

            StopInstalledProcesses(executable);
            File.Replace(temp, executable, backup);
            replaced = true;
            SecureExecutable(executable);
            AgentConfig.Save(config);
            if (wasRunning)
            {
                StartService(service);
            }

            updated = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.Security.Cryptography.CryptographicException or System.ComponentModel.Win32Exception
            or System.ServiceProcess.TimeoutException)
        {
            string? rollbackError = null;
            try
            {
                service.Refresh();
                if (replaced)
                {
                    if (service.Status == ServiceControllerStatus.Running)
                    {
                        service.Stop();
                        service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
                    }

                    File.Replace(backup, executable, null);
                }

                service.Refresh();
                if (wasRunning && service.Status == ServiceControllerStatus.Stopped)
                {
                    StartService(service);
                }
            }
            catch (Exception rollbackEx) when (rollbackEx is IOException or UnauthorizedAccessException
                or InvalidOperationException or System.ServiceProcess.TimeoutException
                or System.ComponentModel.Win32Exception)
            {
                rollbackError = $" Recovery also failed: {rollbackEx.Message} Backup: {backup}.";
            }

            throw new InvalidOperationException($"Agent update failed: {ex.Message}{rollbackError}", ex);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }

            if (updated && File.Exists(backup))
            {
                File.Delete(backup);
            }
        }
    }

    private static void StartService(ServiceController service)
    {
        service.Start();
        service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
    }

    public static void EnsureServiceRunning()
    {
        using var service = new ServiceController(ServiceName);
        service.Refresh();
        if (service.Status == ServiceControllerStatus.Running)
        {
            return;
        }

        if (service.Status != ServiceControllerStatus.Stopped)
        {
            throw new InvalidOperationException("Wait for the agent service to finish changing state, then retry.");
        }

        StartService(service);
    }

    internal static void SecureExecutable(string path)
    {
        var security = new FileSecurity();
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            FileSystemRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        new FileInfo(path).SetAccessControl(security);
    }

    private static void SecureFolder(string path)
    {
        var folder = Directory.CreateDirectory(path);
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        var inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            FileSystemRights.ReadAndExecute, inheritance, PropagationFlags.None, AccessControlType.Allow));
        folder.SetAccessControl(security);
    }

    public static void EnsureTrayInstalled()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "CLM-RR Agent");
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "CLM-RR-Agent");
        var tray = Path.Combine(folder, "Clm.Rr.Agent.Tray.exe");
        var password = Path.Combine(data, "staff-password.dat");
        using var run = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run");
        var entry = run?.GetValue("CLM Agent Controls") as string;
        var expected = $"\"{tray}\" --tray";
        if (File.Exists(tray) && File.Exists(password) && string.Equals(entry, expected, StringComparison.OrdinalIgnoreCase))
        {
            UpdateTray(tray);
            return;
        }

        if (File.Exists(tray) || File.Exists(password) || entry is not null)
        {
            throw new InvalidOperationException(
                "The agent connection was saved, but staff tray setup is incomplete or unexpected. Check the existing tray installation before retrying.");
        }

        using var source = typeof(AgentInstaller).Assembly.GetManifestResourceStream("Clm.Rr.Agent.Tray.exe")
            ?? throw new InvalidOperationException("The staff tray executable is missing from this installer.");
        var temp = Path.Combine(folder, $".tray-setup-{Guid.NewGuid():N}.exe");
        try
        {
            using (var destination = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                source.CopyTo(destination);
            }

            var start = new ProcessStartInfo(temp) { UseShellExecute = false };
            start.ArgumentList.Add("--install");
            using var process = Process.Start(start)
                ?? throw new InvalidOperationException("Could not start staff tray setup.");
            process.WaitForExit();
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    "The agent connection was saved, but staff tray setup was cancelled or failed. Check any error shown before retrying.");
            }
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

        private static void UpdateTray(string executable)
        {
            if ((File.GetAttributes(executable) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException("The staff tray executable cannot be a symbolic link.");
            }

            using var source = typeof(AgentInstaller).Assembly.GetManifestResourceStream("Clm.Rr.Agent.Tray.exe")
                ?? throw new InvalidOperationException("The staff tray executable is missing from this installer.");
            var folder = Path.GetDirectoryName(executable)!;
            var temp = Path.Combine(folder, $".tray-update-{Guid.NewGuid():N}.exe");
            var backup = Path.Combine(folder, $".tray-backup-{Guid.NewGuid():N}.exe");
            var replaced = false;
            try
            {
                using (var destination = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    source.CopyTo(destination);
                }

                StopInstalledProcesses(executable);
                File.Replace(temp, executable, backup);
                replaced = true;
                SecureExecutable(executable);
                File.Delete(backup);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                if (replaced && File.Exists(backup))
                {
                    try
                    {
                        File.Replace(backup, executable, null);
                    }
                    catch (Exception rollbackEx) when (rollbackEx is IOException or UnauthorizedAccessException)
                    {
                        throw new InvalidOperationException(
                            $"Staff tray update failed: {ex.Message} Recovery also failed: {rollbackEx.Message} Backup: {backup}.", ex);
                    }
                }

                throw new InvalidOperationException($"Staff tray update failed: {ex.Message}", ex);
            }
            finally
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
        }

        internal static void StopInstalledProcesses(string executable)
        {
            var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable));
            try
            {
                foreach (var process in processes)
                {
                    try
                    {
                        var path = process.MainModule?.FileName
                            ?? throw new InvalidOperationException($"Could not identify process {process.Id}.");
                        if (!string.Equals(path, executable, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        process.Kill();
                        if (!process.WaitForExit(30000))
                        {
                            throw new InvalidOperationException($"Process {process.Id} did not stop.");
                        }
                    }
                    catch (InvalidOperationException) when (process.HasExited)
                    {
                    }
                }
            }
            finally
            {
                foreach (var process in processes)
                {
                    process.Dispose();
                }
            }
        }

        public static void RemoveOldComponents()
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "CLM-RR Agent");
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException("The agent installation directory cannot be a symbolic link.");
            }

            const string pattern = @"^\.(?:(?:agent|patron|tray)-(?:update|backup)|tray-setup)-[0-9a-f]{32}\.exe$|^\.patron-task-[0-9a-f]{32}\.xml$";
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                if (!Regex.IsMatch(Path.GetFileName(file), pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                {
                    continue;
                }

                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidOperationException($"An old setup file is a symbolic link: {file}");
                }

                File.Delete(file);
            }
        }

    private static void RunSc(params string[] args)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("Could not start the Windows service manager.");
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"{output.Trim()} {error.Trim()}".Trim());
        }

    }

    private static void ConfigureRecovery()
    {
        RunSc("failure", ServiceName, "reset=", "60", "actions=", "restart/5000/restart/5000/restart/5000");
    }
}
