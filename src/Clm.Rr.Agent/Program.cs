using Clm.Rr.Agent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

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
    throw new ArgumentException("Run without arguments, or use 'setup' to configure the agent.");
}

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(options => options.ServiceName = "CLM-RR Agent");
builder.Services.AddHostedService<AgentWorker>();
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
