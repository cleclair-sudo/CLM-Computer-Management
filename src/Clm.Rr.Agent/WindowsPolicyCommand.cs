using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Clm.Rr.Agent;

internal static class WindowsPolicyCommand
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task<T> RunAsync<T>(string script, object? input, CancellationToken cancellationToken)
    {
        var executable = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-EncodedCommand");
        var header = """
            $ErrorActionPreference = 'Stop'
            [Console]::InputEncoding = New-Object System.Text.UTF8Encoding($false)
            [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
            $inputData = ConvertFrom-Json ([Console]::In.ReadToEnd())

            """;
        start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(header + script)));
        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("Could not start Windows PowerShell.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var error = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.StandardInput.WriteAsync(JsonSerializer.Serialize(input, Json));
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
            var message = await error;
            var result = await output;
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"Windows policy command failed: {message.Trim()}");
            }

            return JsonSerializer.Deserialize<T>(result, Json)
                ?? throw new InvalidDataException("Windows returned an empty policy response.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException("The Windows policy command timed out.");
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
    }
}
