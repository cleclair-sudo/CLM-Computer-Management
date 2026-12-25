using System.Security;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Clm.Rr.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Win32;

namespace Clm.Rr.Agent;

internal sealed class AppInventoryReporter : BackgroundService
{
    private const string AppPaths = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var dashboard = new PatronDashboardClient(AgentConfig.Load());
        while (!stoppingToken.IsCancellationRequested)
        {
            var sent = false;
            try
            {
                var apps = Collect(out var skipped);
                try
                {
                    apps = await AppIdentityCollector.CollectAsync(apps, stoppingToken);
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException
                    or System.ComponentModel.Win32Exception or System.Text.Json.JsonException)
                {
                    AgentWorker.Log($"App identities could not be collected: {ex.Message}");
                }

                await dashboard.ReportInventoryAsync(apps, stoppingToken);
                AgentWorker.Log($"Reported {apps.Length} desktop apps; skipped {skipped} invalid or unavailable entries.");
                sent = true;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException
                or UnauthorizedAccessException or SecurityException or ArgumentException or TaskCanceledException)
            {
                AgentWorker.Log($"App inventory report failed: {ex.Message}");
            }

            await Task.Delay(sent ? TimeSpan.FromMinutes(15) : TimeSpan.FromMinutes(2), stoppingToken);
        }
    }

    private static InventoryApp[] Collect(out int skipped)
    {
        var apps = new Dictionary<string, InventoryApp>(StringComparer.OrdinalIgnoreCase);
        skipped = 0;
        var foundSource = false;
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var paths = machine.OpenSubKey(AppPaths);
            if (paths is null)
            {
                continue;
            }

            foundSource = true;
            foreach (var name in paths.GetSubKeyNames())
            {
                if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                using var entry = paths.OpenSubKey(name);
                var raw = entry?.GetValue(null, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                if (!TryReadApp(name, raw, out var app))
                {
                    skipped++;
                    continue;
                }

                apps.TryAdd(app.Path, app);
                if (apps.Count > AppInventoryRules.MaxApps)
                {
                    throw new InvalidOperationException("The workstation has too many registered app paths to report.");
                }
            }
        }

        if (!foundSource)
        {
            throw new InvalidOperationException("The machine app registration list is unavailable.");
        }

        AddShortcuts(apps, ref skipped);
        return apps.Values.OrderBy(app => app.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(app => app.Path, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static void AddShortcuts(Dictionary<string, InventoryApp> apps, ref int skipped)
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
        };
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(root) || !IsLocalDirectory(root))
            {
                skipped++;
                continue;
            }

            foreach (var shortcut in Directory.EnumerateFiles(root, "*.lnk", options))
            {
                try
                {
                    var target = ReadShortcut(shortcut);
                    if (!TryReadApp(Path.GetFileName(shortcut), target, out var app))
                    {
                        skipped++;
                        continue;
                    }

                    apps.TryAdd(app.Path, app);
                    if (apps.Count > AppInventoryRules.MaxApps)
                    {
                        throw new InvalidOperationException("The workstation has too many registered apps to report.");
                    }
                }
                catch (Exception ex) when (ex is COMException or InvalidCastException or IOException
                    or UnauthorizedAccessException or SecurityException)
                {
                    skipped++;
                }
            }
        }
    }

    private static string ReadShortcut(string path)
    {
        var link = (IShellLink)new ShellLink();
        try
        {
            ((IPersistFile)link).Load(path, 0);
            var target = new StringBuilder(32768);
            Marshal.ThrowExceptionForHR(link.GetPath(target, target.Capacity, IntPtr.Zero, 4));
            return target.ToString();
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
        }
    }

    private static bool TryReadApp(string name, string? raw, out InventoryApp app)
    {
        app = null!;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var path = Environment.ExpandEnvironmentVariables(raw.Trim());
        if (path.Length >= 2 && path[0] == '"' && path[^1] == '"')
        {
            path = path[1..^1];
        }

        if (!AppInventoryRules.IsValidPath(path))
        {
            return false;
        }

        try
        {
            var directory = Path.GetDirectoryName(path);
            if (directory is null || !IsLocalDirectory(directory))
            {
                return false;
            }

            var attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            {
                return false;
            }

        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
        {
            return false;
        }

        var candidate = new InventoryApp(Path.GetFileNameWithoutExtension(name), path);
        if (!AppInventoryRules.IsValid(candidate))
        {
            return false;
        }

        app = candidate;
        return true;
    }

    private static bool IsLocalDirectory(string path)
    {
        try
        {
            var root = Path.GetPathRoot(path);
            if (root is null || new DriveInfo(root).DriveType != DriveType.Fixed)
            {
                return false;
            }

            var ancestors = new Stack<string>();
            string? current = path;
            while (current is not null)
            {
                ancestors.Push(current);
                current = Directory.GetParent(current)?.FullName;
            }

            foreach (var directory in ancestors)
            {
                var attributes = File.GetAttributes(directory);
                if ((attributes & FileAttributes.ReparsePoint) != 0
                    || (attributes & FileAttributes.Directory) == 0)
                {
                    return false;
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
        {
            return false;
        }
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLink
    {
        [PreserveSig]
        int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int length, IntPtr findData, uint flags);
    }
}
