using Clm.Rr.WindowsUi;

namespace Clm.Rr.Agent.Tray;

internal sealed class PasswordForm : Form
{
    private readonly TextBox username = new() { Dock = DockStyle.Top, MaxLength = 64 };
    private readonly TextBox password = new() { Dock = DockStyle.Top, UseSystemPasswordChar = true, MaxLength = 1024 };
    private readonly TextBox confirmation = new() { Dock = DockStyle.Top, UseSystemPasswordChar = true, MaxLength = 1024 };
    private readonly bool creating;

    private PasswordForm(bool creating)
    {
        this.creating = creating;
        Text = creating ? "Set staff login" : "Staff sign in";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = false;
        ClientSize = new Size(500, creating ? 420 : 360);
        MinimumSize = new Size(450, 320);

        var panel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(22),
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true
        };
        panel.Controls.Add(new Label
        {
            Text = creating ? "Choose a staff username and password." : "Enter your staff login.",
            AutoSize = true
        });
        panel.Controls.Add(new Label { Text = "Username", AutoSize = true });
        username.Width = 430;
        panel.Controls.Add(username);
        panel.Controls.Add(new Label
        {
            Text = creating ? "Password (at least 12 characters)" : "Password",
            AutoSize = true
        });
        password.Width = 430;
        panel.Controls.Add(password);
        if (creating)
        {
            panel.Controls.Add(new Label { Text = "Confirm password", AutoSize = true });
            confirmation.Width = 430;
            panel.Controls.Add(confirmation);
        }

        var submit = new Button { Text = creating ? "Set staff login" : "Sign in", AutoSize = true };
        submit.Click += Submit;
        panel.Controls.Add(submit);
        Controls.Add(panel);
        Controls.Add(AgentTheme.Header(creating ? "Create staff login" : "Staff sign in",
            "CLM workstation controls"));
        AgentTheme.Apply(this);
        AcceptButton = submit;
    }

    public static StaffCredentials? CreateCredentials()
    {
        using var form = new PasswordForm(creating: true);
        return form.ShowDialog() == DialogResult.OK
            ? new StaffCredentials(form.username.Text.Trim(), form.password.Text)
            : null;
    }

    public static bool Authenticate()
    {
        using var form = new PasswordForm(creating: false);
        return form.ShowDialog() == DialogResult.OK;
    }

    private void Submit(object? sender, EventArgs e)
    {
        if (creating)
        {
            var name = username.Text.Trim();
            if (name.Length is < 1 or > 64 || name.Any(char.IsControl))
            {
                MessageBox.Show(this, "Enter a staff username of 1 to 64 characters without control characters.",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (password.Text.Length < 12 || password.Text != confirmation.Text)
            {
                MessageBox.Show(this, "Passwords must match and be at least 12 characters.",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            DialogResult = DialogResult.OK;
            return;
        }

        try
        {
            if (!PasswordStore.Check(username.Text, password.Text))
            {
                password.Clear();
                MessageBox.Show(this, "Incorrect staff username or password.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            password.Clear();
            DialogResult = DialogResult.OK;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException)
        {
            password.Clear();
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
