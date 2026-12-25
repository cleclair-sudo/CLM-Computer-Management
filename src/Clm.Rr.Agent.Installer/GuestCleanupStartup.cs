using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Clm.Rr.Agent.Installer;

internal static class GuestCleanupStartup
{
    private const string TaskName = "CLMRR Guest Profile Cleanup";
    private const string Description = "Retries pending CLM guest profile cleanup.";
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "CLM-RR Agent");

    public static CleanupTaskPause Pause(bool pendingCleanup)
    {
        var type = Type.GetTypeFromProgID("Schedule.Service")
            ?? throw new InvalidOperationException("Windows Task Scheduler is unavailable.");
        dynamic scheduler = Activator.CreateInstance(type)
            ?? throw new InvalidOperationException("Could not open Windows Task Scheduler.");
        scheduler.Connect();
        dynamic folder = scheduler.GetFolder("\\");
        dynamic task;
        try
        {
            task = folder.GetTask(TaskName);
        }
        catch (COMException ex) when (ex.HResult == unchecked((int)0x80070002))
        {
            return new CleanupTaskPause(null, false, pendingCleanup);
        }

        ValidateTask((string)task.Xml, Path.Combine(Folder, "Clm.Rr.Agent.exe"), allowPausedTask: true);
        bool enabled = task.Enabled;
        if (enabled)
        {
            task.Enabled = false;
        }

        try
        {
            try
            {
                task.Stop(0);
            }
            catch (COMException ex) when (ex.HResult == unchecked((int)0x8004130B))
            {
            }

            var deadline = DateTime.UtcNow.AddSeconds(30);
            while ((int)task.GetInstances(0).Count != 0)
            {
                if (DateTime.UtcNow >= deadline)
                {
                    throw new InvalidOperationException("The guest cleanup task did not stop.");
                }

                Thread.Sleep(250);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            if (enabled)
            {
                task.Enabled = true;
            }
            throw;
        }

        return new CleanupTaskPause(task, enabled, pendingCleanup);
    }

    internal sealed class CleanupTaskPause(object? task, bool wasEnabled, bool pendingCleanup) : IDisposable
    {
        private bool completed;
        private bool enableAfterSuccess;

        public bool TaskPresent => task is not null;
        public bool WasEnabled => wasEnabled;

        public void Complete(bool enableTask = false)
        {
            enableAfterSuccess = enableTask;
            completed = true;
        }

        public void Dispose()
        {
            if (task is not null && (wasEnabled || (completed && enableAfterSuccess))
                && (completed || (!pendingCleanup && !File.Exists(AgentConfig.CleanupStatePath))))
            {
                ((dynamic)task).Enabled = true;
            }
        }
    }

    public static void Install(bool allowPausedTask = false)
    {
        var executable = Path.Combine(Folder, "Clm.Rr.Agent.exe");
        if (!Directory.Exists(Folder) || !File.Exists(executable)
            || (File.GetAttributes(Folder) & FileAttributes.ReparsePoint) != 0
            || (File.GetAttributes(executable) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException("The installed agent executable or directory is unavailable or is a symbolic link.");
        }

        var (queryCode, output, _) = RunScheduler("/Query", "/TN", TaskName, "/XML");
        if (queryCode == 0)
        {
            ValidateTask(output, executable, allowPausedTask);
            return;
        }

        var xmlPath = Path.Combine(Folder, $".cleanup-task-{Guid.NewGuid():N}.xml");
        try
        {
            using (var stream = new FileStream(xmlPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = Encoding.Unicode, Indent = true }))
            {
                BuildTask(executable).Save(writer);
            }

            var (code, result, error) = RunScheduler("/Create", "/TN", TaskName, "/XML", xmlPath);
            if (code != 0)
            {
                throw new InvalidOperationException($"Could not create the guest cleanup task: {result.Trim()} {error.Trim()}".Trim());
            }
        }
        finally
        {
            if (File.Exists(xmlPath))
            {
                File.Delete(xmlPath);
            }
        }
    }

    private static XDocument BuildTask(string executable)
    {
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var start = DateTime.Now.AddMinutes(1).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
        return new XDocument(
            new XElement(ns + "Task", new XAttribute("version", "1.2"),
                new XElement(ns + "RegistrationInfo", new XElement(ns + "Description", Description)),
                new XElement(ns + "Triggers",
                    new XElement(ns + "BootTrigger", new XElement(ns + "Enabled", true)),
                    new XElement(ns + "CalendarTrigger",
                        new XElement(ns + "Enabled", true),
                        new XElement(ns + "StartBoundary", start),
                        new XElement(ns + "Repetition",
                            new XElement(ns + "Interval", "PT1M"),
                            new XElement(ns + "Duration", "P1D"),
                            new XElement(ns + "StopAtDurationEnd", false)),
                        new XElement(ns + "ScheduleByDay", new XElement(ns + "DaysInterval", 1)))),
                new XElement(ns + "Principals",
                    new XElement(ns + "Principal", new XAttribute("id", "System"),
                        new XElement(ns + "UserId", "S-1-5-18"),
                        new XElement(ns + "RunLevel", "HighestAvailable"))),
                new XElement(ns + "Settings",
                    new XElement(ns + "MultipleInstancesPolicy", "IgnoreNew"),
                    new XElement(ns + "DisallowStartIfOnBatteries", false),
                    new XElement(ns + "StopIfGoingOnBatteries", false),
                    new XElement(ns + "StartWhenAvailable", true),
                    new XElement(ns + "ExecutionTimeLimit", "PT0S"),
                    new XElement(ns + "Enabled", true)),
                new XElement(ns + "Actions", new XAttribute("Context", "System"),
                    new XElement(ns + "Exec",
                        new XElement(ns + "Command", executable),
                        new XElement(ns + "Arguments", "cleanup")))));
    }

    private static void ValidateTask(string xml, string executable, bool allowPausedTask = false)
    {
        XDocument document;
        try
        {
            document = XDocument.Parse(xml);
        }
        catch (XmlException ex)
        {
            throw new InvalidOperationException("The existing guest cleanup task is invalid.", ex);
        }

        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var root = document.Root;
        var principals = root?.Element(ns + "Principals")?.Elements().ToArray() ?? [];
        var actions = root?.Element(ns + "Actions")?.Elements().ToArray() ?? [];
        var triggers = root?.Element(ns + "Triggers")?.Elements().ToArray() ?? [];
        var calendar = triggers.SingleOrDefault(item => item.Name == ns + "CalendarTrigger");
        var boot = triggers.SingleOrDefault(item => item.Name == ns + "BootTrigger");
        var repetition = calendar?.Element(ns + "Repetition");
        var settings = root?.Element(ns + "Settings");
        if ((string?)root?.Element(ns + "RegistrationInfo")?.Element(ns + "Description") != Description
            || principals.Length != 1 || actions.Length != 1 || triggers.Length != 2
            || calendar is null || boot is null || actions[0].Name != ns + "Exec"
            || !IsSystem((string?)principals[0].Element(ns + "UserId"))
            || principals[0].Element(ns + "LogonType") is not null
            || (string?)principals[0].Element(ns + "RunLevel") != "HighestAvailable"
            || (string?)root?.Element(ns + "Actions")?.Attribute("Context") != (string?)principals[0].Attribute("id")
            || !string.Equals((string?)actions[0].Element(ns + "Command"), executable, StringComparison.OrdinalIgnoreCase)
            || (string?)actions[0].Element(ns + "Arguments") != "cleanup"
            || (string?)repetition?.Element(ns + "Interval") != "PT1M"
            || (string?)repetition?.Element(ns + "Duration") != "P1D"
            || !DateTime.TryParse((string?)calendar.Element(ns + "StartBoundary"), out _)
            || (string?)calendar.Element(ns + "ScheduleByDay")?.Element(ns + "DaysInterval") != "1"
            || IsFalse(calendar.Element(ns + "Enabled")) || IsFalse(boot.Element(ns + "Enabled"))
            || (!allowPausedTask && IsFalse(settings?.Element(ns + "Enabled")))
            || (string?)settings?.Element(ns + "MultipleInstancesPolicy") != "IgnoreNew"
            || (string?)settings?.Element(ns + "ExecutionTimeLimit") != "PT0S"
            || !string.Equals((string?)settings?.Element(ns + "StartWhenAvailable"), "true", StringComparison.OrdinalIgnoreCase)
            || !IsFalse(settings?.Element(ns + "DisallowStartIfOnBatteries"))
            || !IsFalse(settings?.Element(ns + "StopIfGoingOnBatteries")))
        {
            throw new InvalidOperationException("The existing guest cleanup task is unexpected and was not changed.");
        }
    }

    private static bool IsFalse(XElement? element)
    {
        return string.Equals((string?)element, "false", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSystem(string? account)
    {
        if (string.IsNullOrWhiteSpace(account))
        {
            return false;
        }

        try
        {
            var sid = account.StartsWith("S-", StringComparison.OrdinalIgnoreCase)
                ? new SecurityIdentifier(account)
                : (SecurityIdentifier)new NTAccount(account).Translate(typeof(SecurityIdentifier));
            return sid.IsWellKnown(WellKnownSidType.LocalSystemSid);
        }
        catch (Exception ex) when (ex is ArgumentException or IdentityNotMappedException)
        {
            return false;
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
