using Clm.Rr.Agent;
using Clm.Rr.WindowsUi;

namespace Clm.Rr.Agent.Tray;

internal sealed class PasswordForm : Form
{
    private readonly TextBox username = new() { Width = 430, MaxLength = 100 };
    private readonly TextBox password = new() { Width = 430, UseSystemPasswordChar = true, MaxLength = 1024 };
    private readonly Button submit = new() { Text = "Sign in", AutoSize = true };
    private readonly Label status = new() { AutoSize = true, MaximumSize = new Size(430, 0) };
    private bool busy;

    private PasswordForm()
    {
        Text = "Staff Login";
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        TopMost = true;
        ClientSize = new Size(500, 360);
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
            Text = "Use your dashboard Admin username and password.",
            AutoSize = true
        });
        panel.Controls.Add(new Label { Text = "Username", AutoSize = true });
        panel.Controls.Add(username);
        panel.Controls.Add(new Label { Text = "Password", AutoSize = true });
        panel.Controls.Add(password);
        panel.Controls.Add(submit);
        panel.Controls.Add(status);
        submit.Click += async (_, _) => await SignInAsync();
        FormClosing += (_, args) => args.Cancel = busy;
        Controls.Add(panel);
        Controls.Add(AgentTheme.Header("Staff Login", "Dashboard Admin access required"));
        AgentTheme.Apply(this);
        AcceptButton = submit;
    }

    public static bool Authenticate()
    {
        using var form = new PasswordForm();
        return form.ShowDialog() == DialogResult.OK;
    }

    private async Task SignInAsync()
    {
        if (busy)
        {
            return;
        }
        var name = username.Text.Trim();
        if (name.Length == 0 || name.Any(char.IsControl) || password.Text.Length == 0)
        {
            status.Text = "Enter your dashboard username and password.";
            return;
        }

        busy = true;
        submit.Enabled = false;
        username.Enabled = password.Enabled = false;
        var secret = password.Text;
        password.Clear();
        var accepted = false;
        try
        {
            using var client = new PatronDashboardClient(AgentConfig.Load());
            accepted = await client.AuthenticateStaffAsync(name, secret, CancellationToken.None);
            status.Text = accepted ? "" : "Login declined. Use an enabled dashboard Admin account with a changed password, and check the workstation connection.";
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException
            or InvalidOperationException or TaskCanceledException or ArgumentException
            or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException)
        {
            status.Text = $"Staff login could not be verified: {ex.Message}";
        }
        finally
        {
            busy = false;
            submit.Enabled = true;
            username.Enabled = password.Enabled = true;
        }

        if (accepted)
        {
            DialogResult = DialogResult.OK;
        }
    }
}
