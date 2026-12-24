using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Clm.Rr.Agent.Installer;

internal static class PatronStartup
{
    private const string TaskName = "CLMRR Patron Preview";
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "CLM-RR Agent");

    public static void Install(SecurityIdentifier guest)
    {
        var executable = Path.Combine(Folder, "Clm.Rr.Patron.exe");
        if (!Directory.Exists(Folder) || (File.GetAttributes(Folder) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException("The agent installation directory is unavailable or is a symbolic link.");
        }

        var existingTask = QueryTask();
        var replaceTask = false;
        if (existingTask is not null)
        {
            replaceTask = !ValidateTask(existingTask, guest, executable);
        }
        using var source = typeof(PatronStartup).Assembly.GetManifestResourceStream("Clm.Rr.Patron.exe")
            ?? throw new InvalidOperationException("The patron screen is missing from this installer.");
        var xmlPath = Path.Combine(Folder, $".patron-task-{Guid.NewGuid():N}.xml");
        var temp = Path.Combine(Folder, $".patron-update-{Guid.NewGuid():N}.exe");
        var backup = Path.Combine(Folder, $".patron-backup-{Guid.NewGuid():N}.exe");
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                source.CopyTo(output);
            }

            AgentInstaller.StopInstalledProcesses(executable);
            if (File.Exists(executable))
            {
                if ((File.GetAttributes(executable) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidOperationException("The patron executable cannot be a symbolic link.");
                }

                AgentInstaller.SecureExecutable(executable);
                File.Replace(temp, executable, backup);
            }
            else
            {
                File.Move(temp, executable);
            }

            AgentInstaller.SecureExecutable(executable);
            if (existingTask is null || replaceTask)
            {
                var task = BuildTask(guest.Value, executable);
                using (var output = new FileStream(xmlPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = XmlWriter.Create(output, new XmlWriterSettings
                {
                    Encoding = Encoding.Unicode,
                    Indent = true
                }))
                {
                    task.Save(writer);
                }

                RegisterTask(xmlPath, replaceTask);
            }

            if (File.Exists(backup))
            {
                File.Delete(backup);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or InvalidOperationException or Win32Exception)
        {
            throw new InvalidOperationException(
                $"The agent connection was saved, but patron session setup did not finish: {ex.Message} The patron executable may already have been copied.", ex);
        }
        finally
        {
            if (File.Exists(xmlPath))
            {
                File.Delete(xmlPath);
            }

            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    private static XDocument BuildTask(string sid, string executable)
    {
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        return new XDocument(
            new XElement(ns + "Task", new XAttribute("version", "1.2"),
                new XElement(ns + "RegistrationInfo",
                    new XElement(ns + "Description", "Starts the CLM patron session controls for the guest account.")),
                new XElement(ns + "Triggers",
                    new XElement(ns + "LogonTrigger",
                        new XElement(ns + "Enabled", true),
                        new XElement(ns + "UserId", sid))),
                new XElement(ns + "Principals",
                    new XElement(ns + "Principal", new XAttribute("id", "Guest"),
                        new XElement(ns + "UserId", sid),
                        new XElement(ns + "LogonType", "InteractiveToken"),
                        new XElement(ns + "RunLevel", "LeastPrivilege"))),
                new XElement(ns + "Settings",
                    new XElement(ns + "MultipleInstancesPolicy", "Parallel"),
                    new XElement(ns + "RestartOnFailure",
                        new XElement(ns + "Interval", "PT1M"),
                        new XElement(ns + "Count", 10)),
                    new XElement(ns + "DisallowStartIfOnBatteries", false),
                    new XElement(ns + "StopIfGoingOnBatteries", false),
                    new XElement(ns + "ExecutionTimeLimit", "PT0S"),
                    new XElement(ns + "Enabled", true)),
                new XElement(ns + "Actions", new XAttribute("Context", "Guest"),
                    new XElement(ns + "Exec", new XElement(ns + "Command", executable)))));
    }

    private static XDocument? QueryTask()
    {
        var (code, output, _) = RunScheduler("/Query", "/TN", TaskName, "/XML");
        if (code != 0)
        {
            return null;
        }

        try
        {
            return XDocument.Parse(output);
        }
        catch (System.Xml.XmlException ex)
        {
            throw new InvalidOperationException("The existing patron startup task is invalid.", ex);
        }
    }

    private static bool ValidateTask(XDocument task, SecurityIdentifier guest, string executable)
    {
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var triggers = task.Root?.Element(ns + "Triggers")?.Elements().ToArray() ?? [];
        var principals = task.Root?.Element(ns + "Principals")?.Elements().ToArray() ?? [];
        var actions = task.Root?.Element(ns + "Actions")?.Elements().ToArray() ?? [];
        var runLevel = principals.Length == 1 ? (string?)principals[0].Element(ns + "RunLevel") : null;
        if (triggers.Length != 1 || triggers[0].Name != ns + "LogonTrigger"
            || principals.Length != 1 || actions.Length != 1 || actions[0].Name != ns + "Exec"
            || (string?)task.Root?.Element(ns + "RegistrationInfo")?.Element(ns + "Description")
                != "Starts the CLM patron session controls for the guest account."
            || string.Equals((string?)triggers[0].Element(ns + "Enabled"), "false", StringComparison.OrdinalIgnoreCase)
            || string.Equals((string?)task.Root?.Element(ns + "Settings")?.Element(ns + "Enabled"),
                "false", StringComparison.OrdinalIgnoreCase)
            || (string?)principals[0].Element(ns + "LogonType") != "InteractiveToken"
            || (runLevel is not null && runLevel != "LeastPrivilege")
            || (string?)task.Root?.Element(ns + "Actions")?.Attribute("Context")
                != (string?)principals[0].Attribute("id")
            || !string.Equals((string?)actions[0].Element(ns + "Command"), executable, StringComparison.OrdinalIgnoreCase)
            || actions[0].Element(ns + "Arguments") is not null)
        {
            throw new InvalidOperationException("The existing patron startup task is unexpected and was not changed.");
        }

        var triggerUser = (string?)triggers[0].Element(ns + "UserId");
        var principalUser = (string?)principals[0].Element(ns + "UserId");
        var triggerSid = ResolveSid(triggerUser);
        var principalSid = ResolveSid(principalUser);
        var restart = task.Root?.Element(ns + "Settings")?.Element(ns + "RestartOnFailure");
        return triggerSid is not null && principalSid is not null
            && triggerSid.Equals(principalSid) && guest.Equals(triggerSid)
            && (string?)restart?.Element(ns + "Interval") == "PT1M"
            && (string?)restart?.Element(ns + "Count") == "10";
    }

    private static SecurityIdentifier? ResolveSid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            var sid = value.StartsWith("S-", StringComparison.OrdinalIgnoreCase)
                ? new SecurityIdentifier(value)
                : (SecurityIdentifier)new NTAccount(value).Translate(typeof(SecurityIdentifier));
            return sid;
        }
        catch (Exception ex) when (ex is ArgumentException or IdentityNotMappedException)
        {
            return null;
        }
    }

    private static void RegisterTask(string xmlPath, bool replace)
    {
        var args = new List<string> { "/Create", "/TN", TaskName, "/XML", xmlPath };
        if (replace)
        {
            args.Add("/F");
        }

        var (code, output, error) = RunScheduler(args.ToArray());
        if (code != 0)
        {
            throw new InvalidOperationException($"{output.Trim()} {error.Trim()}".Trim());
        }
    }

    private static (int Code, string Output, string Error) RunScheduler(params string[] args)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in args)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("Could not start Windows Task Scheduler.");
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, error);
    }

}
