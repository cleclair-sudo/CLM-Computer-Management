using System.Text.Json;
using Clm.Rr.Core;

namespace Clm.Rr.Agent;

internal sealed class PrintManager(AgentConfig config, PatronDashboardClient dashboard)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly string folder = Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.CommonApplicationData), "CLM-RR-Agent", "print");

    public async Task CleanupDocumentsAsync(CancellationToken token)
    {
        if (config.PrintQueueName is null) return;
        await gate.WaitAsync(token);
        try
        {
            await WindowsPolicyCommand.RunAsync<bool>("""
                $queue = Get-Printer -Name $inputData.queue
                if ($queue.PortName -ne 'CLMRR_CAPTURE:') { throw 'The capture queue changed; print cleanup was stopped.' }
                foreach ($job in @(Get-PrintJob -PrinterName $inputData.queue)) {
                    Remove-PrintJob -PrinterName $inputData.queue -ID $job.ID
                }
                [Console]::Write('true')
                """, new { queue = config.PrintQueueName }, token);
            foreach (var path in Directory.EnumerateFiles(Path.Combine(folder, "incoming")))
            {
                if (Path.GetExtension(path) is ".job" or ".tmp") File.Delete(path);
            }
            foreach (var path in Directory.EnumerateFiles(folder, "*.xps")) File.Delete(path);
        }
        finally { gate.Release(); }
    }

    public async Task<PendingPrint?> PendingAsync(Guid sessionId, DateTime startedUtc, CancellationToken token)
    {
        if (config.PrinterName is null) return null;
        await gate.WaitAsync(token);
        try
        {
            foreach (var path in Directory.EnumerateFiles(Path.Combine(folder, "incoming"), "*.job")
                .OrderBy(File.GetCreationTimeUtc))
            {
                var job = CapturedPrint.Read(path);
                var statePath = StatePath(job.Id);
                if (File.Exists(statePath))
                {
                    File.Delete(path);
                    continue;
                }
                var user = job.User.Split('\\').Last();
                if (job.SubmittedUtc < startedUtc || !user.Equals("LIBRARY GUEST", StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(path);
                    AgentWorker.Log("Discarded a print job not belonging to the active patron session.");
                    continue;
                }
                var layout = job.Layout();
                var quote = await dashboard.PrintAsync(new PrintBillingRequest(job.Id, sessionId, layout.Pages,
                    Duplex: layout.Duplex != "OneSided"), "quote", token);
                return new PendingPrint(job.Id, job.Document, config.PrinterName, quote);
            }
            return null;
        }
        finally { gate.Release(); }
    }

    public async Task ConfirmAsync(Guid sessionId, DateTime startedUtc, Guid id, int priceCents,
        bool countDuplexAsTwoPages, bool cancel, CancellationToken token)
    {
        if (config.PrinterName is null) throw new InvalidOperationException("Printing is not configured.");
        await gate.WaitAsync(token);
        try
        {
            var path = Path.Combine(folder, "incoming", $"{{{id}}}.job");
            if (File.Exists(StatePath(id)))
            {
                throw new InvalidOperationException("This print job was already handled. Ask staff if its submission is unconfirmed.");
            }
            var job = CapturedPrint.Read(path);
            if (job.Id != id || job.SubmittedUtc < startedUtc
                || !job.User.Split('\\').Last().Equals("LIBRARY GUEST", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("This print job does not belong to your session.");
            }
            if (cancel)
            {
                var requestPath = PrintRecovery.RequestPath(id);
                if (File.Exists(requestPath))
                {
                    using var input = File.OpenRead(requestPath);
                    var previous = JsonSerializer.Deserialize<PrintBillingRequest>(input)
                        ?? throw new InvalidDataException("The print reservation record is empty.");
                    await dashboard.PrintAsync(previous, "cancel", token);
                    input.Close();
                    File.Delete(requestPath);
                }
                WriteState(id, "cancelled");
                File.Delete(path);
                return;
            }

            var layout = job.Layout();
            var request = new PrintBillingRequest(id, sessionId, layout.Pages, priceCents,
                layout.Duplex != "OneSided", countDuplexAsTwoPages);
            var xps = Path.Combine(folder, $"{id}.xps");
            var reserved = false;
            try
            {
                using (var output = new FileStream(xps, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    output.Write(job.Xps);
                    output.Flush(true);
                }
                PrintRecovery.SaveRequest(request);
                PrintQuote held;
                try
                {
                    held = await dashboard.PrintAsync(request, "reserve", token);
                }
                catch (InvalidOperationException)
                {
                    File.Delete(PrintRecovery.RequestPath(id));
                    throw;
                }
                if (!held.Reserved || held.JobId != id || held.SourcePages != layout.Pages || held.PriceCents != priceCents
                    || held.CountDuplexAsTwoPages != countDuplexAsTwoPages)
                    throw new InvalidDataException("The dashboard did not confirm the print reservation.");
                reserved = true;
                // Persist before calling Windows: never automatically replay an uncertain submission.
                WriteState(id, "dispatching");
                await XpsPrinter.SubmitAsync(config.PrinterName, xps, layout.Duplex, token);
                WriteState(id, "submitted");
                await dashboard.PrintAsync(request, "complete", token);
                WriteState(id, "completed");
                File.Delete(PrintRecovery.RequestPath(id));
            }
            catch (Exception ex) when (ex is IOException or System.Runtime.InteropServices.COMException
                or OperationCanceledException or UnauthorizedAccessException or HttpRequestException)
            {
                if (!reserved) throw;
                AgentWorker.Log($"A reserved print job could not be confirmed: {id}. {ex.Message}");
                throw new InvalidOperationException(
                    "Printing could not be confirmed. Funds are held, not automatically charged. Ask staff to check the printer and reconcile this job; do not resubmit.", ex);
            }
            finally
            {
                if (File.Exists(xps)) File.Delete(xps);
                if (File.Exists(StatePath(id))) File.Delete(path);
            }
        }
        finally { gate.Release(); }
    }

    private string StatePath(Guid id) => Path.Combine(folder, $"{id}.state");

    private void WriteState(Guid id, string state)
    {
        var path = StatePath(id);
        var temporary = path + ".tmp";
        using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(output, state);
            output.Flush(true);
        }
        File.Move(temporary, path, true);
    }
}
