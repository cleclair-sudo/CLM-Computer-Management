using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Clm.Rr.Core;

namespace Clm.Rr.Agent;

internal static class AppIdentityCollector
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private const string Script = """
        $ErrorActionPreference = 'Stop'
        $WarningPreference = 'Stop'
        [Console]::InputEncoding = New-Object System.Text.UTF8Encoding($false)
        [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
        Import-Module AppLocker
        $paths = @(ConvertFrom-Json ([Console]::In.ReadToEnd()))
        $items = @(
            foreach ($path in $paths) {
                try {
                    $file = Get-AppLockerFileInformation -Path $path
                    [xml] $policy = New-AppLockerPolicy -FileInformation @($file) -RuleType Publisher,Hash -User 'S-1-1-0' -Xml
                    $rules = @($policy.AppLockerPolicy.RuleCollection.ChildNodes)
                    if ($rules.Count -ne 1) {
                        throw 'Windows did not return exactly one rule.'
                    }

                    $condition = $rules[0].Conditions.FilePublisherCondition
                    if ($null -ne $condition) {
                        $identity = @{
                            Kind = 'publisher'
                            Publisher = [string] $condition.PublisherName
                            Product = [string] $condition.ProductName
                            Binary = [string] $condition.BinaryName
                        }
                    } else {
                        $hash = $rules[0].Conditions.FileHashCondition.FileHash
                        if ($null -eq $hash -or $hash.Type -ne 'SHA256') {
                            throw 'Windows did not return a supported file identity.'
                        }
                        $identity = @{
                            Kind = 'hash'
                            Hash = [string] $hash.Data
                            SourceName = [string] $hash.SourceFileName
                            SourceLength = [long] $hash.SourceFileLength
                        }
                    }

                    @{ Path = $path; Identity = $identity; Error = $null }
                } catch {
                    @{ Path = $path; Identity = $null; Error = $_.Exception.Message }
                }
            }
        )
        ConvertTo-Json -InputObject $items -Depth 5 -Compress
        """;

    public static async Task<InventoryApp[]> CollectAsync(InventoryApp[] apps, CancellationToken cancellationToken)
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
        start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(Script)));

        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("Could not start Windows PowerShell for app identities.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var outputTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var errorTask = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.StandardInput.WriteAsync(JsonSerializer.Serialize(apps.Select(app => app.Path), Json));
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
            var output = await outputTask;
            var error = await errorTask;
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"Windows could not read app identities: {error.Trim()}");
            }

            var reports = JsonSerializer.Deserialize<IdentityReport[]>(output, Json)
                ?? throw new InvalidDataException("Windows returned an empty app identity report.");
            var expected = apps.Select(app => app.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (reports.Length != apps.Length || reports.Any(report => !expected.Contains(report.Path))
                || reports.Select(report => report.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != apps.Length)
            {
                throw new InvalidDataException("Windows returned an incomplete app identity report.");
            }

            var identities = new Dictionary<string, AppIdentity>(StringComparer.OrdinalIgnoreCase);
            foreach (var report in reports)
            {
                if (report.Identity is null || !AppInventoryRules.IsValidIdentity(report.Identity))
                {
                    AgentWorker.Log($"App identity unavailable for {report.Path}: {report.Error ?? "invalid identity"}");
                    continue;
                }

                if (!identities.TryAdd(report.Path, report.Identity))
                {
                    throw new InvalidDataException("Windows returned a duplicate app identity.");
                }
            }

            return apps.Select(app => identities.TryGetValue(app.Path, out var identity)
                ? app with { Identity = identity } : app).ToArray();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException("Reading app identities timed out.");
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

    private sealed record IdentityReport(string Path, AppIdentity? Identity, string? Error);
}
