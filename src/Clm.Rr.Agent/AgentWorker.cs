using System.Net.Http.Headers;
using Microsoft.Extensions.Hosting;

namespace Clm.Rr.Agent;

public sealed class AgentWorker : BackgroundService
{
    private static readonly object LogGate = new();
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RunAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            try
            {
                Log($"The agent stopped unexpectedly: {ex}");
                if (GuestCredentialStore.IsConfigured)
                {
                    PatronCoordinator.SignOutGuests();
                }
            }
            finally
            {
                Environment.Exit(1);
            }
        }
    }

    private static async Task RunAsync(CancellationToken stoppingToken)
    {
        var config = AgentConfig.Load();
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", config.Key);
        client.DefaultRequestHeaders.Add("X-Workstation-Id", config.WorkstationId.ToString());
        var endpoint = new Uri(new Uri(config.ServerUrl), "/api/workstations/heartbeat");

        Log("Agent started. This version reports connectivity only.");
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(20));
        do
        {
            try
            {
                using var response = await client.PostAsync(endpoint, null, stoppingToken);
                if (!response.IsSuccessStatusCode)
                {
                    Log($"Dashboard rejected the agent heartbeat: HTTP {(int)response.StatusCode}.");
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (HttpRequestException ex)
            {
                Log($"Dashboard connection failed: {ex.Message}");
            }
            catch (TaskCanceledException)
            {
                Log("Dashboard connection timed out.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal static void Log(string message)
    {
        lock (LogGate)
        {
            var path = AgentConfig.LogPath;
            if (File.Exists(path) && new FileInfo(path).Length >= 2 * 1024 * 1024)
            {
                File.Move(path, path + ".1", overwrite: true);
            }

            var line = $"{DateTimeOffset.UtcNow:O} {message}{Environment.NewLine}";
            File.AppendAllText(path, line);
            Console.Write(line);
        }
    }
}
