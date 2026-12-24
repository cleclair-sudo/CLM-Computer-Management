using Clm.Rr.Agent;

namespace Clm.Rr.Agent.Installer;

internal sealed class SetupForm : Form
{
    private readonly TextBox url = new() { Dock = DockStyle.Fill };
    private readonly TextBox workstation = new() { Dock = DockStyle.Fill };
    private readonly TextBox key = new() { Dock = DockStyle.Fill, UseSystemPasswordChar = true };
    private readonly CheckBox patronSignIn = new()
    {
        Text = "Enable library sign-in for the local LIBRARY GUEST account",
        AutoSize = true,
        MaximumSize = new Size(470, 0)
    };
    private readonly Button install = new() { Text = "Install or update connection", AutoSize = true };

    public SetupForm()
    {
        Text = "CLM workstation agent setup";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        ClientSize = new Size(520, 385);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(18),
            ColumnCount = 1,
            RowCount = 10,
            AutoSize = true
        };
        layout.Controls.Add(new Label
        {
            Text = "The patron sign-in feature is not validated for public use.",
            AutoSize = true,
            MaximumSize = new Size(470, 0)
        });
        layout.Controls.Add(patronSignIn);
        AddField(layout, "Dashboard HTTPS URL", url);
        AddField(layout, "Workstation ID", workstation);
        AddField(layout, "Agent key", key);
        layout.Controls.Add(new Label
        {
            Text = "Create the ID and key in Workstations > Agent setup. Running setup again replaces the connection details.",
            AutoSize = true,
            MaximumSize = new Size(470, 0)
        });
        install.Anchor = AnchorStyles.Right;
        install.Click += InstallClick;
        layout.Controls.Add(install);
        Controls.Add(layout);
        AcceptButton = install;
    }

    private static void AddField(TableLayoutPanel layout, string label, Control field)
    {
        layout.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(3, 8, 3, 0) });
        layout.Controls.Add(field);
    }

    private void InstallClick(object? sender, EventArgs e)
    {
        if (!Guid.TryParse(workstation.Text.Trim(), out var id))
        {
            MessageBox.Show(this, "Enter a valid workstation ID.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var config = new AgentConfig(url.Text.Trim(), id, key.Text.Trim());
        try
        {
            AgentConfig.Validate(config);
            System.Security.Principal.SecurityIdentifier? guest = null;
            string? guestPassword = null;
            if (patronSignIn.Checked)
            {
                var choice = MessageBox.Show(this,
                    "Setup will change the Windows password for LIBRARY GUEST and add a library sign-in tile. "
                    + "Back up that account's encrypted files and saved credentials first. Other Windows accounts are not changed. "
                    + "Other guest sign-in methods, such as a PIN or fingerprint, could bypass library sign-in. "
                    + "This unvalidated sign-in component could disrupt Windows sign-in, including for administrators. "
                    + "Do not install it on a computer you rely on. Continue?",
                    "Configure library sign-in", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (choice != DialogResult.Yes)
                {
                    return;
                }

                guest = GuestLogonSetup.Check();
                if (!GuestCredentialStore.IsConfigured)
                {
                    using var passwordForm = new GuestPasswordForm();
                    if (passwordForm.ShowDialog(this) != DialogResult.OK)
                    {
                        return;
                    }

                    guestPassword = passwordForm.TakePassword();
                }
            }

            install.Enabled = false;
            var updated = AgentInstaller.Install(config);
            AgentInstaller.EnsureTrayInstalled();
            if (guest is not null)
            {
                PatronStartup.Install(guest);
                GuestLogonSetup.Install(guest, guestPassword);
            }

            key.Clear();
            var message = updated
                ? "Connection details updated."
                : "Agent installed and the service start was requested.";
            message += " Check the dashboard for connection status. The tray icon appears after you sign in again; "
                + "you can also open Clm.Rr.Agent.Tray.exe from the CLM-RR Agent program folder.";
            if (guest is not null)
            {
                message += " Library sign-in was configured but has not been validated. Keep the administrator account available.";
            }
            MessageBox.Show(this, message,
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            Close();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException
            or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception
            or System.ServiceProcess.TimeoutException or System.Security.Cryptography.CryptographicException
            or System.Security.SecurityException)
        {
            MessageBox.Show(this, ex.Message, "Installation failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            install.Enabled = true;
        }
    }
}
