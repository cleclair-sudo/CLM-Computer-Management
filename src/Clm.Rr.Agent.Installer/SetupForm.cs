using Clm.Rr.Agent;
using Clm.Rr.WindowsUi;
using System.Text.Json;

namespace Clm.Rr.Agent.Installer;

internal sealed class SetupForm : Form
{
    private readonly TextBox url = new() { Dock = DockStyle.Fill };
    private readonly TextBox workstation = new() { Dock = DockStyle.Fill };
    private readonly TextBox key = new() { Dock = DockStyle.Fill, UseSystemPasswordChar = true };
    private readonly Button install = new() { Text = "Install or update connection", AutoSize = true };
    private readonly CheckBox automaticSignIn = new()
    {
        Text = "I approve automatic guest sign-in and a setup-managed Windows password, and have a separate Windows administrator account for recovery.",
        AutoSize = true,
        MaximumSize = new Size(540, 0),
        Margin = new Padding(3, 12, 3, 8)
    };
    private readonly Label keyLabel;
    private string? savedUrl;
    private Guid savedWorkstation;

    public SetupForm()
    {
        Text = "CLM workstation agent setup";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = false;
        ClientSize = new Size(620, 560);
        MinimumSize = new Size(520, 440);

        var content = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Padding = new Padding(22),
            ColumnCount = 1,
            AutoSize = true
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.Controls.Add(new Label
        {
            Text = "Connect this workstation",
            AutoSize = true,
            Font = new Font("Segoe UI", 12F, FontStyle.Bold),
            Margin = new Padding(3, 0, 3, 8)
        });
        layout.Controls.Add(new Label
        {
            Text = "Setup manages the LIBRARY GUEST Windows password. The experimental reset deletes guest files and browser data while keeping the Windows profile. Keep a separate administrator account for recovery.",
            AutoSize = true,
            MaximumSize = new Size(540, 0)
        });
        AddField(layout, "Dashboard HTTPS URL", url);
        AddField(layout, "Workstation ID", workstation);
        keyLabel = AddField(layout, "Agent key", key);
        var trust = new Button
        {
            Text = "Install trusted authority...",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Tag = "secondary"
        };
        trust.Click += (_, _) => AuthorityTrustForm.ShowSetup(this);
        layout.Controls.Add(trust);
        layout.Controls.Add(new Label
        {
            Text = "Create the ID and key in Workstations > Agent setup. Updates can keep the existing key.",
            AutoSize = true,
            MaximumSize = new Size(540, 0)
        });
        layout.Controls.Add(automaticSignIn);
        var footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 68,
            Padding = new Padding(18, 8, 18, 8),
            FlowDirection = FlowDirection.RightToLeft
        };
        install.Click += InstallClick;
        footer.Controls.Add(install);
        content.Controls.Add(layout);
        Controls.Add(content);
        Controls.Add(footer);
        Controls.Add(AgentTheme.Header("Workstation setup", "Connect this computer to your library dashboard"));
        AgentTheme.Apply(this);
        AcceptButton = install;
        Shown += (_, _) => LoadExistingConfiguration();
    }

    private void LoadExistingConfiguration()
    {
        try
        {
            var config = AgentConfig.Load();
            savedUrl = config.ServerUrl;
            savedWorkstation = config.WorkstationId;
            url.Text = config.ServerUrl;
            workstation.Text = config.WorkstationId.ToString();
            keyLabel.Text = "New agent key (leave blank to keep the current key)";
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // A new installation has no saved configuration yet.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or System.Security.Cryptography.CryptographicException or System.Security.SecurityException or JsonException)
        {
            install.Enabled = false;
            MessageBox.Show(this, $"Could not load the saved agent configuration: {ex.Message}",
                "Setup unavailable", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static Label AddField(TableLayoutPanel layout, string label, Control field)
    {
        var heading = new Label { Text = label, AutoSize = true, Margin = new Padding(3, 8, 3, 0) };
        layout.Controls.Add(heading);
        layout.Controls.Add(field);
        return heading;
    }

    private void InstallClick(object? sender, EventArgs e)
    {
        if (!automaticSignIn.Checked)
        {
            MessageBox.Show(this, "Confirm automatic guest sign-in and administrator recovery before installing.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (!Guid.TryParse(workstation.Text.Trim(), out var id))
        {
            MessageBox.Show(this, "Enter a valid workstation ID.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var consent = MessageBox.Show(this,
            "Setup stops the existing CLM service and CLM processes. The experimental reset permanently deletes the contents of directories chosen in the dashboard. Defaults include the guest's Desktop, Documents, Downloads, Pictures, Music, Videos, Chrome and Edge data, recent items, and Office unsaved files. Synced deletions may also remove files online and on other devices. Other patron data may remain. Office sign-in may be retained or lost. Use only a disposable test computer. Continue?",
            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (consent != DialogResult.Yes)
        {
            return;
        }

        var pendingCleanup = false;
        var profileReset = false;
        try
        {
            install.Enabled = false;
            using var setupLock = new Mutex(false, @"Global\CLMRRAgentSetup");
            var acquired = false;
            bool updated;
            try
            {
                try
                {
                    acquired = setupLock.WaitOne(0);
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                    MessageBox.Show(this, "A previous setup did not finish. Check its results if this update fails.",
                        Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }

                if (!acquired)
                {
                    throw new InvalidOperationException("Another CLM agent setup is already running.");
                }

                var guest = GuestLogonSetup.Check();
                pendingCleanup = File.Exists(AgentConfig.CleanupStatePath);
                GuestLogonSetup.CheckPendingCleanup(guest);
                var resetProfile = false;
                if (pendingCleanup)
                {
                    var choice = MessageBox.Show(this,
                        "Error during last cleanup: reset the LIBRARY GUEST profile? This removes its local files, app data and sign-ins. Cloud-synced deletions may also affect online files. Back up important data and disconnect sync first. Setup will also enable the CLM cleanup task.",
                        "Reset guest profile?", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button2);
                    resetProfile = choice == DialogResult.Yes;
                }
                var agentKey = key.Text.Trim();
                if (agentKey.Length == 0 && savedUrl is not null)
                {
                    var current = AgentConfig.Load();
                    if (current.ServerUrl != savedUrl || current.WorkstationId != savedWorkstation)
                    {
                        throw new InvalidOperationException("The saved connection changed. Reopen setup before updating.");
                    }

                    agentKey = current.Key;
                }

                var config = savedUrl is null
                    ? new AgentConfig(url.Text.Trim(), id, agentKey)
                    : AgentConfig.Load() with { ServerUrl = url.Text.Trim(), WorkstationId = id, Key = agentKey };
                AgentConfig.Validate(config);
                using var pausedCleanup = GuestCleanupStartup.Pause(pendingCleanup);
                updated = AgentInstaller.Install(config, pendingCleanup, deferServiceStart: resetProfile);
                AgentInstaller.EnsureTrayInstalled();
                PatronStartup.Install(guest);
                try
                {
                    GuestCleanupStartup.Install(pausedCleanup.TaskPresent);
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException
                    or System.ComponentModel.Win32Exception or System.Security.SecurityException)
                {
                    throw new InvalidOperationException(
                        $"Agent files or settings may already have changed, but guest cleanup task setup failed: {ex.Message}", ex);
                }
                try
                {
                    GuestTaskManagerPolicy.EnsureDefault();
                    GuestPrivacySetup.Install();
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException
                    or System.ComponentModel.Win32Exception or System.Security.SecurityException
                    or System.Runtime.InteropServices.COMException or InvalidCastException)
                {
                    throw new InvalidOperationException(
                        $"Agent files or settings may already have changed, but guest Windows policy setup failed: {ex.Message}", ex);
                }
                if (resetProfile)
                {
                    AgentInstaller.RecoverGuestProfile();
                    profileReset = true;
                }
                GuestLogonSetup.Install(guest);
                AgentInstaller.EnsureServiceRunning();
                try
                {
                    AgentInstaller.RemoveOldComponents();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                {
                    throw new InvalidOperationException($"Setup completed, but old component cleanup failed: {ex.Message}", ex);
                }
                pausedCleanup.Complete(enableTask: resetProfile);
                if (pausedCleanup.TaskPresent && !pausedCleanup.WasEnabled && !resetProfile)
                {
                    MessageBox.Show(this,
                        "The CLM guest cleanup task was already disabled and remains disabled. An administrator should review it.",
                        Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                if (File.Exists(AgentConfig.CleanupStatePath))
                {
                    MessageBox.Show(this,
                        "The update preserved a pending guest cleanup. Guest sign-in may remain unavailable until an administrator reviews the agent log and resolves the cleanup.",
                        Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            finally
            {
                if (acquired)
                {
                    setupLock.ReleaseMutex();
                }
            }

            key.Clear();
            var message = updated
                ? "Connection details updated."
                : "Agent installed and the service start was requested.";
            message += " Check the dashboard for connection status. The tray icon appears after you sign in again; "
                + "you can also open Clm.Rr.Agent.Tray.exe from the CLM-RR Agent program folder. "
                + "Restart Windows once to reload the library sign-in component. After successful cleanup, the patron sign-in screen returns without signing Windows out. "
                + "Hold Shift at Windows sign-in to use your administrator account.";
            MessageBox.Show(this, message,
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            Close();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException
            or IOException or InvalidDataException or UnauthorizedAccessException or System.ComponentModel.Win32Exception
            or System.ServiceProcess.TimeoutException or System.Security.Cryptography.CryptographicException
            or System.Security.SecurityException or System.Runtime.InteropServices.COMException or JsonException
            or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            var message = ex.Message;
            if (profileReset)
            {
                message += "\n\nThe guest profile was reset, but setup did not finish. The agent service may be stopped and its cleanup task may be disabled.";
            }
            else if (pendingCleanup || File.Exists(AgentConfig.CleanupStatePath))
            {
                message += "\n\nA previous cleanup may remain pending. The agent service may be stopped and its cleanup task may be disabled. Ask an administrator to review the agent log and task before retrying.";
            }
            MessageBox.Show(this, message, "Installation failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            install.Enabled = true;
        }
    }
}
