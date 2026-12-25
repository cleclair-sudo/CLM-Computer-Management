using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Clm.Rr.Core;

namespace Clm.Rr.Agent;

internal static class AppLockerPolicy
{
    private static readonly string DirectoryPath = Path.GetDirectoryName(AgentConfig.LogPath)!;
    private static readonly string JournalPath = Path.Combine(DirectoryPath, "applocker-journal.json");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Guid AllowId = new("7c2d94dc-20ec-4c62-82b9-7546b9b76334");

    private const string ReadScript = """
        Import-Module AppLocker
        $computer = Get-CimInstance Win32_ComputerSystem
        $join = & "$env:SystemRoot\System32\dsregcmd.exe" /status
        if ($LASTEXITCODE -ne 0) { throw 'Could not inspect Microsoft Entra join status.' }
        $enrolled = @(
            Get-ChildItem 'HKLM:\SOFTWARE\Microsoft\Enrollments' -ErrorAction SilentlyContinue |
                Where-Object {
                    $value = Get-ItemProperty $_.PSPath
                    $value.UPN -or $value.DiscoveryServiceFullURL
                }
        ).Count -gt 0
        @{
            Local = [string] (Get-AppLockerPolicy -Local -Xml)
            Effective = [string] (Get-AppLockerPolicy -Effective -Xml)
            DomainJoined = [bool] $computer.PartOfDomain
            CloudJoined = [bool] (($join -join "`n") -match 'AzureAdJoined\s*:\s*YES')
            Enrolled = [bool] $enrolled
        } | ConvertTo-Json -Compress
        """;

    private const string WriteScript = """
        Import-Module AppLocker
        Set-AppLockerPolicy -XmlPolicy $inputData.Path
        $result = & "$env:SystemRoot\System32\gpupdate.exe" /target:computer /wait:60 2>&1
        if ($LASTEXITCODE -ne 0) { throw "Could not refresh computer policy: $result" }
        @{ Ok = $true } | ConvertTo-Json -Compress
        """;

    private const string StartServiceScript = """
        $service = Get-CimInstance Win32_Service -Filter "Name='AppIDSvc'"
        if ($null -eq $service) { throw 'The Application Identity service is unavailable.' }
        if ($service.StartMode -ne 'Auto') {
            $result = & "$env:SystemRoot\System32\sc.exe" config appidsvc start= auto 2>&1
            if ($LASTEXITCODE -ne 0) { throw "Could not configure Application Identity: $result" }
        }
        if ((Get-Service AppIDSvc).Status -ne 'Running') {
            Start-Service AppIDSvc
            (Get-Service AppIDSvc).WaitForStatus('Running', [TimeSpan]::FromSeconds(30))
        }
        @{ Ok = $true } | ConvertTo-Json -Compress
        """;

    public static async Task ApplyAsync(BlockedApp[] apps, CancellationToken cancellationToken)
    {
        if (apps.Length == 0 && !File.Exists(JournalPath))
        {
            return;
        }

        var read = await ReadAsync(cancellationToken);
        var journal = ReadJournal();
        if (journal is not null)
        {
            journal = Recover(journal, read.Local);
        }

        if (apps.Length > 0 && (read.DomainJoined || read.CloudJoined || read.Enrolled))
        {
            if (journal is not null && !SamePolicy(read.Local, journal.Original))
            {
                await RestoreAsync(journal, cancellationToken);
            }

            throw new InvalidOperationException("CLM app blocking supports dedicated standalone workstations only.");
        }

        if (journal is null)
        {
            EnsureNoRules(read.Local);
            EnsureNoRules(read.Effective);
            if (apps.Length == 0)
            {
                return;
            }

            journal = new PolicyJournal(read.Local, read.Local, null);
            WriteJournal(journal);
        }
        else
        {
            if (apps.Length != 0)
            {
                if (!SamePolicy(read.Effective, journal.Current))
                {
                    if (!SamePolicy(read.Local, journal.Original))
                    {
                        await RestoreAsync(journal, cancellationToken);
                    }

                    throw new InvalidOperationException("Another effective AppLocker policy was detected. CLM app rules were removed where possible; review the workstation.");
                }
            }
        }

        var target = apps.Length == 0 ? journal.Original : CreatePolicy(journal.Original, apps);
        if (apps.Length != 0)
        {
            await WindowsPolicyCommand.RunAsync<CommandResult>(StartServiceScript, null, cancellationToken);
        }

        if (SamePolicy(read.Local, target))
        {
            return;
        }

        var latest = await ReadAsync(cancellationToken);
        if (!SamePolicy(latest.Local, journal.Current)
            || (apps.Length != 0 && (!SamePolicy(latest.Effective, journal.Current)
                || latest.DomainJoined || latest.CloudJoined || latest.Enrolled)))
        {
            throw new InvalidOperationException("Windows policy changed during the operation. CLM did not overwrite it.");
        }

        journal = journal with { Pending = target };
        WriteJournal(journal);
        await SetPolicyAsync(target, cancellationToken);
        var updated = await ReadAsync(cancellationToken);
        if (!SamePolicy(updated.Local, target))
        {
            throw new InvalidOperationException("Windows did not apply the expected local AppLocker policy. Manual review is required.");
        }

        journal = journal with { Current = updated.Local, Pending = null };
        WriteJournal(journal);
        if (apps.Length != 0)
        {
            EnsureExpectedEffective(updated.Effective, journal.Current);
        }
    }

    private static async Task RestoreAsync(PolicyJournal journal, CancellationToken cancellationToken)
    {
        var latest = await ReadAsync(cancellationToken);
        if (!SamePolicy(latest.Local, journal.Current))
        {
            throw new InvalidOperationException("The local AppLocker policy changed outside CLM. Remove CLM's rules manually after reviewing the conflict.");
        }

        journal = journal with { Pending = journal.Original };
        WriteJournal(journal);
        await SetPolicyAsync(journal.Original, cancellationToken);
        var restored = await ReadAsync(cancellationToken);
        if (!SamePolicy(restored.Local, journal.Original))
        {
            throw new InvalidOperationException("CLM could not confirm removal of its AppLocker rules.");
        }

        WriteJournal(journal with { Current = restored.Local, Pending = null });
    }

    private static async Task<PolicyRead> ReadAsync(CancellationToken cancellationToken)
    {
        return await WindowsPolicyCommand.RunAsync<PolicyRead>(ReadScript, null, cancellationToken);
    }

    private static async Task SetPolicyAsync(string policy, CancellationToken cancellationToken)
    {
        var temp = Path.Combine(DirectoryPath, $".applocker-{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(temp, policy, new UTF8Encoding(false));
            await WindowsPolicyCommand.RunAsync<CommandResult>(WriteScript, new { Path = temp }, cancellationToken);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    private static string CreatePolicy(string original, BlockedApp[] apps)
    {
        var document = XDocument.Parse(original);
        var root = document.Root ?? throw new InvalidDataException("The local AppLocker policy is invalid.");
        var collection = root.Elements("RuleCollection").SingleOrDefault(item => (string?)item.Attribute("Type") == "Exe");
        if (collection is null)
        {
            collection = new XElement("RuleCollection", new XAttribute("Type", "Exe"));
            root.Add(collection);
        }

        collection.SetAttributeValue("EnforcementMode", "Enabled");
        collection.Add(new XElement("FilePathRule",
            new XAttribute("Id", AllowId), new XAttribute("Name", "CLM allow other executables"),
            new XAttribute("Description", "CLM standalone workstation blocklist"),
            new XAttribute("UserOrGroupSid", "S-1-1-0"), new XAttribute("Action", "Allow"),
            new XElement("Conditions", new XElement("FilePathCondition", new XAttribute("Path", "*")))));

        var guest = GuestAccount.Find().Value;
        foreach (var app in apps.DistinctBy(item => item.Identity))
        {
            var identity = app.Identity;
            var bytes = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(identity, Json));
            var id = new Guid(bytes.AsSpan(0, 16));
            XElement condition;
            string rule;
            if (identity.Kind == "publisher")
            {
                rule = "FilePublisherRule";
                condition = new XElement("FilePublisherCondition",
                    new XAttribute("PublisherName", identity.Publisher!),
                    new XAttribute("ProductName", identity.Product!),
                    new XAttribute("BinaryName", identity.Binary!),
                    new XElement("BinaryVersionRange", new XAttribute("LowSection", "0.0.0.0"),
                        new XAttribute("HighSection", "*")));
            }
            else
            {
                rule = "FileHashRule";
                condition = new XElement("FileHashCondition", new XElement("FileHash",
                    new XAttribute("Type", "SHA256"), new XAttribute("Data", identity.Hash!),
                    new XAttribute("SourceFileName", identity.SourceName!),
                    new XAttribute("SourceFileLength", identity.SourceLength!.Value)));
            }

            collection.Add(new XElement(rule, new XAttribute("Id", id),
                new XAttribute("Name", $"CLM block {Path.GetFileName(app.Path)}"),
                new XAttribute("Description", "CLM standalone workstation blocklist"),
                new XAttribute("UserOrGroupSid", guest), new XAttribute("Action", "Deny"),
                new XElement("Conditions", condition)));
        }

        return document.ToString(SaveOptions.DisableFormatting);
    }

    private static void EnsureNoRules(string xml)
    {
        var root = XDocument.Parse(xml).Root ?? throw new InvalidDataException("The AppLocker policy is invalid.");
        if (root.Elements("RuleCollection").Any(collection => collection.Elements().Any()))
        {
            throw new InvalidOperationException("Another AppLocker policy exists. CLM did not change it.");
        }
    }

    private static void EnsureExpectedEffective(string effective, string local)
    {
        if (!SamePolicy(effective, local))
        {
            throw new InvalidOperationException("The effective AppLocker policy differs from CLM's local policy. Review other policies before continuing.");
        }
    }

    private static bool SamePolicy(string left, string right)
    {
        static string Normalize(string xml)
        {
            static XElement NormalizeElement(XElement element)
            {
                var children = element.Elements().Where(child =>
                    child.Name != "RuleCollection" || child.Elements().Any()
                    || (string?)child.Attribute("EnforcementMode") != "NotConfigured");
                return new XElement(element.Name,
                    element.Attributes().OrderBy(item => item.Name.ToString())
                        .Select(item => new XAttribute(item.Name, item.Value)),
                    children.Select(NormalizeElement)
                        .OrderBy(item => item.Name.ToString()).ThenBy(item => (string?)item.Attribute("Id")));
            }

            var root = XDocument.Parse(xml).Root ?? throw new InvalidDataException("The AppLocker policy is invalid.");
            return NormalizeElement(root).ToString(SaveOptions.DisableFormatting);
        }

        return Normalize(left) == Normalize(right);
    }

    private static PolicyJournal Recover(PolicyJournal journal, string current)
    {
        if (SamePolicy(current, journal.Current))
        {
            return journal;
        }

        if (journal.Pending is not null && SamePolicy(current, journal.Pending))
        {
            journal = journal with { Current = current, Pending = null };
            WriteJournal(journal);
            return journal;
        }

        throw new InvalidOperationException("The local AppLocker policy changed outside CLM. It was not overwritten.");
    }

    private static PolicyJournal? ReadJournal()
    {
        if (!File.Exists(JournalPath))
        {
            return null;
        }

        return JsonSerializer.Deserialize<PolicyJournal>(File.ReadAllText(JournalPath), Json)
            ?? throw new InvalidDataException("The AppLocker recovery journal is empty.");
    }

    private static void WriteJournal(PolicyJournal journal)
    {
        var temp = Path.Combine(DirectoryPath, $".applocker-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(journal, Json));
            File.Move(temp, JournalPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    private sealed record PolicyJournal(string Original, string Current, string? Pending);
    private sealed record PolicyRead(string Local, string Effective, bool DomainJoined, bool CloudJoined, bool Enrolled);
    private sealed record CommandResult(bool Ok);
}
