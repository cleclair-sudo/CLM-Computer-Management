using System.ServiceProcess;
using Clm.Rr.Agent;

namespace Clm.Rr.Agent.Tray;

internal sealed class ControlForm : Form
{
    private readonly TextBox url = new() { Dock = DockStyle.Fill };
    private readonly TextBox workstation = new() { Dock = DockStyle.Fill };
    private readonly TextBox key = new() { Dock = DockStyle.Fill, UseSystemPasswordChar = true };
    private readonly Label status = new() { AutoSize = true };
    private readonly AgentConfig original;

    public ControlForm()
    {
        original = AgentConfig.Load();
        Text = "CLM agent controls";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(540, 430);
        MinimumSize = new Size(520, 400);
        url.Text = original.ServerUrl;
        workstation.Text = original.WorkstationId.ToString();

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(18),
            ColumnCount = 1,
            AutoSize = true
        };
        layout.Controls.Add(new Label
        {
            Text = "This agent reports connectivity only. Patron sessions and cleanup are not available.",
            AutoSize = true,
            MaximumSize = new Size(470, 0)
        });
        AddField(layout, "Dashboard HTTPS URL", url);
        AddField(layout, "Workstation ID", workstation);
        AddField(layout, "New agent key (leave blank to keep current key)", key);

        var save = new Button { Text = "Save connection", AutoSize = true };
        save.Click += SaveConnection;
        layout.Controls.Add(save);
        layout.Controls.Add(status);

        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        var start = new Button { Text = "Start agent", AutoSize = true };
        var stop = new Button { Text = "Stop agent", AutoSize = true };
        var refresh = new Button { Text = "Refresh status", AutoSize = true };
        start.Click += (_, _) => ChangeService(start: true);
        stop.Click += (_, _) => ChangeService(start: false);
        refresh.Click += (_, _) => RefreshStatus();
        buttons.Controls.AddRange([start, stop, refresh]);
        layout.Controls.Add(buttons);
        layout.Controls.Add(new Label
        {
            Text = "Stopping the agent is temporary; Windows starts it again after a restart. Closing the tray does not stop it.",
            AutoSize = true,
            MaximumSize = new Size(470, 0)
        });
        Controls.Add(layout);
        RefreshStatus();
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
            var config = new AgentConfig(url.Text.Trim(), id, updatedKey);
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
    }
}
