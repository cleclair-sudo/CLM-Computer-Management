using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security;
using System.Text.Json;
using System.Xml;
using Clm.Rr.Core;
using Clm.Rr.WindowsUi;
using Microsoft.Extensions.Hosting;

namespace Clm.Rr.Agent;

internal sealed class LockdownWorker : BackgroundService
{
    private static readonly string CachePath = Path.Combine(Path.GetDirectoryName(AgentConfig.LogPath)!, "blocklist-cache.json");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private string? lastError;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var dashboard = new PatronDashboardClient(AgentConfig.Load());
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        do
        {
            LockdownStatus? state = null;
            try
            {
                state = LockdownState.Read();
                if (!state.Configured)
                {
                    continue;
                }

                var offline = false;
                BlockedApp[] apps = [];
                if (state.Requested)
                {
                    try
                    {
                        var settings = await dashboard.GetAppBlocklistAsync(stoppingToken);
                        apps = settings.Apps;
                        SaveCache(settings);
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                        or InvalidDataException or JsonException)
                    {
                        if (stoppingToken.IsCancellationRequested)
                        {
                            break;
                        }

                        if (!File.Exists(CachePath))
                        {
                            throw new InvalidOperationException(
                                $"The dashboard blocklist is unavailable and no saved list exists: {ex.Message}", ex);
                        }

                        apps = ReadCache().Apps;
                        offline = true;
                        LogError($"The dashboard blocklist is unavailable; using the last saved list: {ex.Message}");
                    }
                }

                await AppLockerPolicy.ApplyAsync(apps, stoppingToken);
                GuestTaskManagerPolicy.SetEnabled(state.Requested);
                var detail = state.Requested
                    ? $"Windows policies configured for {apps.Length} selected app(s). Sign out and back in for Task Manager changes."
                    : "CLM app rules removed and the guest Task Manager policy turned off. Sign out and back in.";
                if (offline)
                {
                    detail += " Using the last saved app list; the dashboard is unavailable.";
                }
                else
                {
                    lastError = null;
                }

                LockdownState.Report(state.Requested, state.Requested ? "configured on" : "configured off", detail);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                or Win32Exception or SecurityException or JsonException or COMException or XmlException
                or ArgumentException or HttpRequestException)
            {
                LogError($"Lockdown could not be applied: {ex.Message}");
                if (state is not null && state.Configured)
                {
                    try
                    {
                        LockdownState.Report(state.Requested, "error", ex.Message);
                    }
                    catch (Exception reportError) when (reportError is IOException or UnauthorizedAccessException
                        or InvalidOperationException or SecurityException or JsonException)
                    {
                        LogError($"Could not write lockdown status: {reportError.Message}");
                    }
                }
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private void LogError(string message)
    {
        if (message != lastError)
        {
            AgentWorker.Log(message);
            lastError = message;
        }
    }

    private static void SaveCache(AppBlocklistSettings settings)
    {
        var directory = Path.GetDirectoryName(CachePath)!;
        var temp = Path.Combine(directory, $".blocklist-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(settings, Json));
            File.Move(temp, CachePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    private static AppBlocklistSettings ReadCache()
    {
        var settings = JsonSerializer.Deserialize<AppBlocklistSettings>(File.ReadAllText(CachePath), Json)
            ?? throw new InvalidDataException("The saved app blocklist is empty.");
        if (!AppInventoryRules.IsValidBlocklist(settings.Apps))
        {
            throw new InvalidDataException("The saved app blocklist is invalid.");
        }

        return settings;
    }
}
