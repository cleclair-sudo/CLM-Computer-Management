using Clm.Rr.Agent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Security.Principal;

if (args.Length == 2 && args[0].Equals("recover-guest-profile", StringComparison.OrdinalIgnoreCase)
    && args[1] == "--confirm")
{
    try
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
        {
            throw new UnauthorizedAccessException("Guest profile recovery requires Windows administrator approval.");
        }

        GuestProfileCleanup.ResetPendingProfile();
        Console.WriteLine("The guest profile was reset.");
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
        or System.ComponentModel.Win32Exception or System.Security.SecurityException
        or System.Text.Json.JsonException or ArgumentException)
    {
        Console.Error.WriteLine($"Guest profile recovery failed: {ex.Message}");
        Environment.ExitCode = 1;
    }
    return;
}

if (args.Length == 1 && args[0].Equals("inspect-cleanup", StringComparison.OrdinalIgnoreCase))
{
    try
    {
        if (!SameProfileInspection.Inspect())
        {
            Environment.ExitCode = 1;
        }
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
        or System.ComponentModel.Win32Exception or System.Security.SecurityException or ArgumentException)
    {
        Console.Error.WriteLine($"Cleanup inspection could not finish: {ex.Message}");
        Environment.ExitCode = 1;
    }

    return;
}

if (args.Length == 1 && args[0].Equals("cleanup", StringComparison.OrdinalIgnoreCase))
{
    try
    {
        GuestProfileCleanup.Complete(recoverActiveGuest: false);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
        or System.ComponentModel.Win32Exception or System.Security.SecurityException
        or System.Text.Json.JsonException or ArgumentException)
    {
        AgentWorker.Log($"Guest profile cleanup is waiting: {ex.Message}");
        Environment.ExitCode = 1;
    }

    return;
}

if (args.Length == 1 && args[0].Equals("setup", StringComparison.OrdinalIgnoreCase))
{
    Console.Write("Dashboard HTTPS URL (for example https://192.168.1.10): ");
    var url = Console.ReadLine() ?? "";
    Console.Write("Workstation ID: ");
    var idText = Console.ReadLine();
    Console.Write("Agent key: ");
    var key = ReadSecret();

    if (!Guid.TryParse(idText, out var id))
    {
        throw new ArgumentException("Invalid workstation ID.");
    }

    AgentConfig.Save(new AgentConfig(url, id, key));
    Console.WriteLine("Agent configuration saved.");
    return;
}

if (args.Length != 0)
{
    throw new ArgumentException("Run without arguments, or use 'setup', 'cleanup', or 'inspect-cleanup'.");
}

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(options => options.ServiceName = "CLM-RR Agent");
builder.Services.AddHostedService<AgentWorker>();
builder.Services.AddHostedService<AppInventoryReporter>();
builder.Services.AddHostedService<LockdownWorker>();
builder.Services.AddHostedService<PatronCoordinator>();
await builder.Build().RunAsync();

static string ReadSecret()
{
    var chars = new List<char>();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter)
        {
            Console.WriteLine();
            return new string(chars.ToArray());
        }

        if (key.Key == ConsoleKey.Backspace && chars.Count > 0)
        {
            chars.RemoveAt(chars.Count - 1);
            Console.Write("\b \b");
        }
        else if (Uri.IsHexDigit(key.KeyChar) && chars.Count < 64)
        {
            chars.Add(key.KeyChar);
            Console.Write('*');
        }
    }
}
