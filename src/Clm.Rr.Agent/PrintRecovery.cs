using System.Text.Json;
using Clm.Rr.Core;

namespace Clm.Rr.Agent;

internal static class PrintRecovery
{
    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.CommonApplicationData), "CLM-RR-Agent", "print");

    public static string RequestPath(Guid id) => Path.Combine(Folder, $"{id}.request");

    public static void SaveRequest(PrintBillingRequest request)
    {
        var path = RequestPath(request.JobId);
        var temporary = path + ".tmp";
        using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(output, request);
            output.Flush(true);
        }
        File.Move(temporary, path, true);
    }

    public static Guid[] Unconfirmed()
    {
        if (!Directory.Exists(Folder)) return [];
        return Directory.EnumerateFiles(Folder, "*.request")
            .Select(path => Guid.Parse(Path.GetFileNameWithoutExtension(path))).ToArray();
    }

    public static async Task ResolveAsync(Guid id, bool submitted, PatronDashboardClient dashboard, CancellationToken token)
    {
        using var input = File.OpenRead(RequestPath(id));
        var request = JsonSerializer.Deserialize<PrintBillingRequest>(input)
            ?? throw new InvalidDataException("The print recovery record is empty.");
        if (request.JobId != id) throw new InvalidDataException("The print recovery record is invalid.");
        await dashboard.PrintAsync(request, submitted ? "complete" : "cancel", token);
        var state = Path.Combine(Folder, $"{id}.state");
        using (var output = new FileStream(state, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(output, submitted ? "completed" : "cancelled");
            output.Flush(true);
        }
        input.Close();
        File.Delete(RequestPath(id));
    }

    public static async Task CompleteSubmittedAsync(PatronDashboardClient dashboard, CancellationToken token)
    {
        foreach (var id in Unconfirmed())
        {
            var path = Path.Combine(Folder, $"{id}.state");
            if (!File.Exists(path)) continue;
            string? state;
            using (var input = File.OpenRead(path))
                state = JsonSerializer.Deserialize<string>(input);
            if (state == "submitted")
                await ResolveAsync(id, true, dashboard, token);
        }
    }
}
