namespace Clm.Rr.Agent.Installer;

internal sealed class GuestPasswordForm : Form
{
    private readonly TextBox password = new() { Dock = DockStyle.Fill, UseSystemPasswordChar = true };

    public GuestPasswordForm()
    {
        Text = "LIBRARY GUEST password";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(440, 145);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(12),
            ColumnCount = 1,
            AutoSize = true
        };
        layout.Controls.Add(new Label
        {
            Text = "Enter the current LIBRARY GUEST Windows password. Leave it blank if the account has no password.",
            AutoSize = true,
            MaximumSize = new Size(410, 0)
        });
        layout.Controls.Add(password);
        var button = new Button { Text = "Continue", DialogResult = DialogResult.OK, AutoSize = true };
        layout.Controls.Add(button);
        Controls.Add(layout);
        AcceptButton = button;
    }

    public string TakePassword()
    {
        var value = password.Text;
        password.Clear();
        return value;
    }
}
