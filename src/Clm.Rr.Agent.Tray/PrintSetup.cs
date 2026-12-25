using System.Security.Cryptography;
using Clm.Rr.Agent;

namespace Clm.Rr.Agent.Tray;

internal static class PrintSetup
{
    public static async Task SaveAsync(string queueName, string printerName)
    {
        var config = AgentConfig.Load() with { PrintQueueName = queueName.Trim(), PrinterName = printerName };
        AgentConfig.Validate(config);
        if (GuestSessions.Find().Length != 0)
            throw new InvalidOperationException("Sign out LIBRARY GUEST before changing printer configuration.");
        if (!Environment.Is64BitProcess)
        {
            throw new InvalidOperationException("Print capture requires the 64-bit agent controls.");
        }
        var directory = Path.Combine(Environment.GetFolderPath(
            Environment.SpecialFolder.CommonApplicationData), "CLM-RR-Agent", "print");
        foreach (var path in new[] { directory, Path.Combine(directory, "incoming") })
        {
            var folder = Directory.CreateDirectory(path);
            if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidOperationException("The print data directory cannot be a symbolic link.");
        }
        using var source = typeof(PrintSetup).Assembly.GetManifestResourceStream("Clm.Rr.PrintCapture.dll")
            ?? throw new InvalidOperationException("The print capture component is missing.");
        using var bytes = new MemoryStream();
        await source.CopyToAsync(bytes);
        var dll = Path.Combine(Environment.SystemDirectory, "Clm.Rr.PrintCapture.dll");
        if (File.Exists(dll))
        {
            var current = SHA256.HashData(await File.ReadAllBytesAsync(dll));
            if (!current.AsSpan().SequenceEqual(SHA256.HashData(bytes.ToArray())))
                throw new InvalidOperationException("A different capture DLL is installed. An administrator must update it while the Print Spooler is stopped.");
        }
        else
        {
            using var destination = new FileStream(dll, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            bytes.Position = 0;
            await bytes.CopyToAsync(destination);
            destination.Flush(true);
        }
        await WindowsPolicyCommand.RunAsync<bool>(Script, new
        {
            queue = config.PrintQueueName,
            printer = config.PrinterName,
            guest = GuestAccount.Find().Value
        }, CancellationToken.None);
        AgentConfig.Save(config);
    }

    private const string Script = """
        if ((Get-CimInstance Win32_ComputerSystem).PartOfDomain) {
            throw 'Print capture is for standalone workstations; review managed printer policies with your administrator.'
        }
        $destination = Get-Printer -Full | Where-Object { $_.Name -eq $inputData.printer }
        if ($null -eq $destination) { throw 'The configured destination printer was not found.' }
        $port = Get-PrinterPort -Name $destination.PortName
        $address = $null
        if (![System.Net.IPAddress]::TryParse($port.PrinterHostAddress, [ref]$address)) {
            throw 'Install the destination as a Standard TCP/IP printer with a fixed IP address, not WSD or a shared queue.'
        }
        $drivers = @(Get-PrinterDriver | Where-Object {
            $_.Name -eq 'Microsoft XPS Document Writer v4' -or $_.Name -eq 'Microsoft XPS Document Writer'
        })
        if ($drivers.Count -eq 0) {
            throw 'Enable the Microsoft XPS Document Writer Windows optional feature, then retry.'
        }
        $policyPath = 'HKLM:\Software\Policies\Microsoft\Windows NT\Printers'
        $policy = Get-ItemProperty -Path $policyPath -ErrorAction SilentlyContinue
        if ($null -ne $policy.MXDWUseLegacyOutputFormatMSXPS -and $policy.MXDWUseLegacyOutputFormatMSXPS -ne 1) {
            throw 'An existing policy selects OpenXPS. Ask an administrator to resolve it before enabling CLM printing.'
        }
        New-Item -Path $policyPath -Force | Out-Null
        New-ItemProperty -Path $policyPath -Name MXDWUseLegacyOutputFormatMSXPS -Value 1 -PropertyType DWord -Force | Out-Null
        $monitorPath = 'HKLM:\SYSTEM\CurrentControlSet\Control\Print\Monitors\CLM Print Capture'
        if (Test-Path $monitorPath) {
            if ((Get-ItemProperty $monitorPath).Driver -ne 'Clm.Rr.PrintCapture.dll') {
                throw 'The CLM capture monitor name is already in use.'
            }
        } else {
            Add-Type -TypeDefinition @'
        using System;
        using System.Runtime.InteropServices;
        public static class ClmPrintMonitor {
            [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
            public struct Info { public string Name; public string Environment; public string Dll; }
            [DllImport("winspool.drv", CharSet=CharSet.Unicode, SetLastError=true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool AddMonitor(string server, uint level, ref Info info);
        }
        '@
            $info = New-Object ClmPrintMonitor+Info
            $info.Name = 'CLM Print Capture'
            $info.Environment = 'Windows x64'
            $info.Dll = 'Clm.Rr.PrintCapture.dll'
            if (![ClmPrintMonitor]::AddMonitor($null, 2, [ref]$info)) {
                throw (New-Object System.ComponentModel.Win32Exception)
            }
        }
        $queue = @(Get-Printer | Where-Object { $_.Name -eq $inputData.queue })
        if ($queue.Count) {
            if ($queue[0].PortName -ne 'CLMRR_CAPTURE:') { throw 'That queue name belongs to another printer.' }
        } else {
            Add-Printer -Name $inputData.queue -DriverName $drivers[0].Name -PortName 'CLMRR_CAPTURE:'
        }
        $sid = New-Object System.Security.Principal.SecurityIdentifier($inputData.guest)
        $captureAcl = "O:SYG:SYD:P(A;;LCSWSDRCWDWO;;;SY)(A;;LCSWSDRCWDWO;;;BA)(A;;SWRC;;;$($inputData.guest))"
        Set-Printer -Name $inputData.queue -PermissionSDDL $captureAcl -Shared $false -KeepPrintedJobs $false
        Set-Printer -Name $inputData.printer -KeepPrintedJobs $false
        foreach ($printer in @(Get-Printer -Full | Where-Object { $_.Name -ne $inputData.queue })) {
            $acl = New-Object System.Security.AccessControl.CommonSecurityDescriptor($false, $false, $printer.PermissionSDDL)
            $acl.DiscretionaryAcl.AddAccess(
                [System.Security.AccessControl.AccessControlType]::Deny, $sid, 8,
                [System.Security.AccessControl.InheritanceFlags]::None,
                [System.Security.AccessControl.PropagationFlags]::None)
            Set-Printer -Name $printer.Name -PermissionSDDL $acl.GetSddlForm([System.Security.AccessControl.AccessControlSections]::All)
        }
        $ruleName = 'CLMRR_Print_Direct'
        $existing = @(Get-NetFirewallRule -Name $ruleName -ErrorAction SilentlyContinue)
        if ($existing.Count -and $existing[0].Description -ne 'CLM local print enforcement') {
            throw 'The CLM print firewall rule name is already in use.'
        }
        if ($existing.Count) { Remove-NetFirewallRule -Name $ruleName }
        New-NetFirewallRule -Name $ruleName -DisplayName 'CLM guest direct printer access' `
            -Description 'CLM local print enforcement' -Direction Outbound -Action Block `
            -Profile Any -RemoteAddress $address.ToString() -LocalUser "D:(A;;CC;;;$($inputData.guest))" | Out-Null
        [Console]::Write('true')
        """;
}
