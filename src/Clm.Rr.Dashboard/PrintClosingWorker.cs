namespace Clm.Rr.Dashboard;

internal sealed class PrintClosingWorker(DashboardStore store, ILogger<PrintClosingWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        do
        {
            try
            {
                store.ResetPrintBalancesAtClosing(DateTimeOffset.UtcNow);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                log.LogError(ex, "Could not reset print balances at library closing; the operation will be retried.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
