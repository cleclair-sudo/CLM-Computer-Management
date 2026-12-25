using System.ServiceProcess;
using Clm.Rr.Agent;
using Clm.Rr.WindowsUi;

namespace Clm.Rr.Agent.Tray;

internal sealed class ControlForm : Form
{
    private readonly TextBox url = new() { Dock = DockStyle.Fill };
    private readonly TextBox workstation = new() { Dock = DockStyle.Fill };
    private readonly TextBox key = new() { Dock = DockStyle.Fill, UseSystemPasswordChar = true };
    private readonly Label status = new() { AutoSize = true };
    private readonly Label cleanupStatus = new() { AutoSize = true, MaximumSize = new Size(470, 0) };
    private readonly Label taskManagerStatus = new() { AutoSize = true, MaximumSize = new Size(470, 0) };
    private readonly Label lockdownStatus = new() { AutoSize = true, MaximumSize = new Size(470, 0) };
    private readonly TextBox printQueue = new() { Dock = DockStyle.Fill };
    private readonly ComboBox printer = new() { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
    public ControlForm()
    {
        var original = AgentConfig.Load();
        Text = "CLM agent controls";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(650, 610);
        MinimumSize = new Size(580, 500);
        url.Text = original.ServerUrl;
        workstation.Text = original.WorkstationId.ToString();

        var tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(14, 8) };
        var overviewPage = new TabPage("Overview");
        var connectionPage = new TabPage("Connection");
        var lockdownPage = new TabPage("Lockdown");
        var printPage = new TabPage("Printing");
        tabs.TabPages.AddRange([overviewPage, connectionPage, lockdownPage, printPage]);
        var printing = CreatePage(printPage);
        AddHeading(printing, "Patron printing");
        printing.Controls.Add(new Label
        {
            Text = "Experimental: installs a local capture queue, restricts other printer queues for LIBRARY GUEST, and blocks direct guest traffic to the destination IP. Use a standalone workstation and a fixed-IP network printer. This has not been runtime-validated.",
            AutoSize = true,
            MaximumSize = new Size(520, 0)
        });
        var pendingJobs = new ComboBox { Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
        AddField(printing, "Unconfirmed print reservations", pendingJobs);
        var recoveryButtons = new FlowLayoutPanel { AutoSize = true };
        var refreshJobs = new Button { Text = "Refresh jobs", AutoSize = true, Tag = "secondary" };
        var completeJob = new Button { Text = "Confirm printed", AutoSize = true };
        var cancelJob = new Button { Text = "Release hold", AutoSize = true, Tag = "secondary" };
        refreshJobs.Click += (_, _) =>
        {
            try
            {
                pendingJobs.Items.Clear();
                foreach (var id in PrintRecovery.Unconfirmed()) pendingJobs.Items.Add(id);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
            {
                MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        };
        async Task ResolvePrintAsync(bool submitted)
        {
            if (pendingJobs.SelectedItem is not Guid id)
            {
                MessageBox.Show(this, "Choose an unconfirmed print job.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            var question = submitted
                ? "Confirm that this job printed? This commits its reserved print charge."
                : "Confirm that this job did not print and cannot still print from the destination queue? This releases its balance hold.";
            if (MessageBox.Show(this, question, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            completeJob.Enabled = cancelJob.Enabled = false;
            try
            {
                using var client = new PatronDashboardClient(AgentConfig.Load());
                await PrintRecovery.ResolveAsync(id, submitted, client, CancellationToken.None);
                pendingJobs.Items.Remove(id);
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidOperationException
                or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { completeJob.Enabled = cancelJob.Enabled = true; }
        }
        completeJob.Click += async (_, _) => await ResolvePrintAsync(true);
        cancelJob.Click += async (_, _) => await ResolvePrintAsync(false);
        recoveryButtons.Controls.AddRange([refreshJobs, completeJob, cancelJob]);
        printing.Controls.Add(recoveryButtons);
        printQueue.Text = original.PrintQueueName ?? "CLM Print";
        foreach (string name in System.Drawing.Printing.PrinterSettings.InstalledPrinters)
        {
            if (name != original.PrintQueueName) printer.Items.Add(name);
        }
        printer.SelectedItem = original.PrinterName;
        AddField(printing, "Queue name shown to patrons", printQueue);
        AddField(printing, "Destination printer installed on this computer", printer);
        var savePrinting = new Button { Text = "Configure printing", AutoSize = true };
        savePrinting.Click += async (_, _) =>
        {
            if (printer.SelectedItem is not string name)
            {
                MessageBox.Show(this, "Choose an installed destination printer.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            savePrinting.Enabled = false;
            try
            {
                await PrintSetup.SaveAsync(printQueue.Text, name);
                using var service = new ServiceController("CLMRRAgent");
                service.Refresh();
                if (service.Status == ServiceControllerStatus.Running)
                {
                    service.Stop();
                    service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
                    service.Start();
                    service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
                }
                MessageBox.Show(this, "Printing configured. Patrons must select the CLM queue in their apps. Sign out and back in before using it.",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                or ArgumentException or System.ComponentModel.Win32Exception
                or System.ServiceProcess.TimeoutException or System.Text.Json.JsonException
                or System.Security.Cryptography.CryptographicException)
            {
                MessageBox.Show(this, $"Printing setup did not finish; some Windows settings may have changed. {ex.Message}",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { savePrinting.Enabled = true; }
        };
        printing.Controls.Add(savePrinting);
        printing.Controls.Add(new Label
        {
            Text = "The dashboard sets the price per page. Initially use one copy and one page per sheet; additional copies must be separate jobs. Only legacy XPS capture is supported.",
            AutoSize = true,
            MaximumSize = new Size(520, 0)
        });

        var overview = CreatePage(overviewPage);
        AddHeading(overview, "Workstation status");
        overview.Controls.Add(new Label
        {
            Text = "Sessions and profile cleanup are experimental. Files saved outside the guest profile may remain.",
            AutoSize = true,
            MaximumSize = new Size(520, 0)
        });
        overview.Controls.Add(status);
        overview.Controls.Add(cleanupStatus);
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
        var start = new Button { Text = "Start agent", AutoSize = true };
        var stop = new Button { Text = "Stop agent", AutoSize = true, Tag = "secondary" };
        var refresh = new Button { Text = "Refresh status", AutoSize = true, Tag = "secondary" };
        start.Click += (_, _) => ChangeService(start: true);
        stop.Click += (_, _) => ChangeService(start: false);
        refresh.Click += (_, _) => RefreshStatus();
        buttons.Controls.AddRange([start, stop, refresh]);
        overview.Controls.Add(buttons);
        overview.Controls.Add(new Label
        {
            Text = "Stopping the agent is temporary; Windows starts it again after a restart. Closing the tray does not stop it.",
            AutoSize = true,
            MaximumSize = new Size(520, 0)
        });

        var connection = CreatePage(connectionPage);
        AddHeading(connection, "Dashboard connection");
        connection.Controls.Add(new Label
        {
            Text = "Use the HTTPS address and workstation credentials from the dashboard.",
            AutoSize = true,
            MaximumSize = new Size(520, 0)
        });
        AddField(connection, "Dashboard HTTPS URL", url);
        AddField(connection, "Workstation ID", workstation);
        AddField(connection, "New agent key (leave blank to keep current key)", key);
        var save = new Button { Text = "Save connection", AutoSize = true, Anchor = AnchorStyles.Left };
        save.Click += SaveConnection;
        connection.Controls.Add(save);

        var lockdown = CreatePage(lockdownPage);
        AddHeading(lockdown, "Guest protections");
        lockdown.Controls.Add(taskManagerStatus);
        lockdown.Controls.Add(lockdownStatus);
        var policyButtons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
        var enablePolicy = new Button { Text = "Turn lockdown on", AutoSize = true };
        var disablePolicy = new Button { Text = "Turn lockdown off", AutoSize = true, Tag = "secondary" };
        var refreshPolicy = new Button { Text = "Refresh status", AutoSize = true, Tag = "secondary" };
        enablePolicy.Click += (_, _) => ChangeLockdown(true);
        disablePolicy.Click += (_, _) => ChangeLockdown(false);
        refreshPolicy.Click += (_, _) => RefreshStatus();
        policyButtons.Controls.AddRange([enablePolicy, disablePolicy, refreshPolicy]);
        lockdown.Controls.Add(policyButtons);
        lockdown.Controls.Add(new Label
        {
            Text = "Lockdown controls the app blocklist and Task Manager policy. It does not secure the sign-in screen. Sign out and back in for Task Manager policy changes.",
            AutoSize = true,
            MaximumSize = new Size(520, 0)
        });
        Controls.Add(tabs);
        Controls.Add(AgentTheme.Header("Workstation controls", "Connection, status, and guest protections"));
        AgentTheme.Apply(this);
        RefreshStatus();
    }

    private static TableLayoutPanel CreatePage(TabPage page)
    {
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 1,
            Padding = new Padding(20)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        scroll.Controls.Add(layout);
        page.Controls.Add(scroll);
        return layout;
    }

    private static void AddHeading(TableLayoutPanel layout, string text)
    {
        layout.Controls.Add(new Label
        {
            Text = text,
            AutoSize = true,
            Font = new Font("Segoe UI", 12F, FontStyle.Bold),
            Margin = new Padding(3, 0, 3, 12)
        });
    }

    private static void AddField(TableLayoutPanel layout, string label, Control field)
    {
        layout.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 8, 3, 0) });
        layout.Controls.Add(field);
    }

    private void SaveConnection(object? sender, EventArgs e)
    {
        if (!Guid.TryParse(workstation.Text.Trim(), out var id))
        {
            MessageBox.Show(this, "Enter a valid workstation ID.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        try
        {
            var current = AgentConfig.Load();
            var updatedKey = string.IsNullOrWhiteSpace(key.Text) ? current.Key : key.Text.Trim();
            var config = current with { ServerUrl = url.Text.Trim(), WorkstationId = id, Key = updatedKey };
            AgentConfig.Validate(config);
            AgentConfig.Save(config);
            key.Clear();
            using var service = new ServiceController("CLMRRAgent");
            service.Refresh();
            if (service.Status == ServiceControllerStatus.Running)
            {
                try
                {
                    service.Stop();
                    service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
                    service.Start();
                    service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ServiceProcess.TimeoutException
                    or System.ComponentModel.Win32Exception)
                {
                    throw new InvalidOperationException(
                        $"Connection saved, but the service could not be restarted: {ex.Message}", ex);
                }
            }

            RefreshStatus();
            MessageBox.Show(this, "Connection saved.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException
            or InvalidOperationException or System.ComponentModel.Win32Exception
            or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException)
        {
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void ChangeService(bool start)
    {
        try
        {
            using var service = new ServiceController("CLMRRAgent");
            service.Refresh();
            var target = start ? ServiceControllerStatus.Running : ServiceControllerStatus.Stopped;
            if (service.Status != target)
            {
                if (start)
                {
                    service.Start();
                }
                else
                {
                    service.Stop();
                }

                service.WaitForStatus(target, TimeSpan.FromSeconds(30));
            }

            RefreshStatus();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ServiceProcess.TimeoutException
            or System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void RefreshStatus()
    {
        try
        {
            using var service = new ServiceController("CLMRRAgent");
            status.Text = $"Windows service: {service.Status} (not dashboard connection status)";
        }
        catch (InvalidOperationException ex)
        {
            status.Text = $"Could not read service status: {ex.Message}";
        }

        try
        {
            var attributes = File.GetAttributes(AgentConfig.CleanupStatePath);
            cleanupStatus.Text = (attributes & FileAttributes.ReparsePoint) != 0
                ? "Guest cleanup state is invalid. Ask an administrator to inspect it."
                : "Guest profile cleanup is pending or a guest session is active. Check the agent log if it persists.";
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            cleanupStatus.Text = "Guest profile cleanup: no pending operation.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            cleanupStatus.Text = $"Could not read guest cleanup status: {ex.Message}";
        }

        try
        {
            taskManagerStatus.Text = GuestTaskManagerPolicy.Read() switch
            {
                TaskManagerPolicyState.Enabled => "CLM guest Task Manager policy: configured to block",
                TaskManagerPolicyState.Disabled => "CLM guest Task Manager policy: off",
                TaskManagerPolicyState.Conflict => "Task Manager is controlled by another local guest policy.",
                _ => "CLM guest Task Manager policy: not configured"
            };
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception or System.Security.SecurityException
            or System.Runtime.InteropServices.COMException or InvalidCastException)
        {
            taskManagerStatus.Text = $"Could not read the guest Task Manager policy: {ex.Message}";
        }

        try
        {
            var lockdown = LockdownState.Read();
            lockdownStatus.Text = $"Lockdown: {lockdown.State}. {lockdown.Detail}";
            if (lockdown.Configured)
            {
                lockdownStatus.Text += $" Last updated: {lockdown.UpdatedAt.ToLocalTime():g}.";
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException
            or System.Text.Json.JsonException or System.Security.SecurityException)
        {
            lockdownStatus.Text = $"Could not read lockdown status: {ex.Message}";
        }
    }

    private void ChangeLockdown(bool enabled)
    {
        try
        {
            if (enabled && MessageBox.Show(this,
                "CLM is for dedicated standalone workstations. When apps are blocked, it changes Windows AppLocker policy and sets the Application Identity service to start automatically. Windows may not allow restoring its previous startup mode with sc.exe. Continue?",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            {
                return;
            }

            LockdownState.Request(enabled);
            RefreshStatus();
            MessageBox.Show(this,
                "The request was saved. The running agent must apply it; use Refresh status to check the result.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception or System.Security.SecurityException
            or System.Runtime.InteropServices.COMException or InvalidCastException)
        {
            RefreshStatus();
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
