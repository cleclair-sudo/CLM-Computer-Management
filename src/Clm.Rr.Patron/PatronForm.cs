using System.Diagnostics;
using System.ComponentModel;
using Clm.Rr.Core;

namespace Clm.Rr.Patron;

internal sealed class PatronForm : Form
{
    private readonly Label message = new() { AutoSize = true, MaximumSize = new Size(280, 0) };
    private readonly Label remaining = new() { AutoSize = true };
    private readonly Label warning = new() { AutoSize = true, MaximumSize = new Size(280, 0) };
    private readonly TextBox username = new() { Width = 260, MaxLength = 64 };
    private readonly TextBox passcode = new() { Width = 260, MaxLength = 6, UseSystemPasswordChar = true };
    private readonly Label usernameLabel = new() { Text = "Library username", AutoSize = true };
    private readonly Label passcodeLabel = new() { Text = "Passcode", AutoSize = true };
    private readonly Button signIn = new() { Text = "Sign in", AutoSize = true };
    private readonly FlowLayoutPanel login = new() { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
    private readonly Button end = new() { Text = "End session", AutoSize = true, Enabled = false };
    private readonly Button refresh = new() { Text = "Check connection", AutoSize = true };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    private readonly Panel box = new() { Size = new Size(330, 310), BackColor = SystemColors.Control, AutoScroll = true };
    private TimeSpan? remainingAtUpdate;
    private long updatedAt;
    private int refreshSeconds;
    private bool busy;
    private bool ending;
    private bool showingDesktop;
    private KeyboardGuard? keyboard;
    private string signInMode = "both";

    public PatronForm()
    {
        Text = "Library computer";
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        ControlBox = false;
        ShowInTaskbar = false;
        BackColor = Color.Black;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(12),
            ColumnCount = 1,
            AutoSize = true
        };
        layout.Controls.Add(remaining);
        layout.Controls.Add(message);
        layout.Controls.Add(warning);
        login.Controls.Add(usernameLabel);
        login.Controls.Add(username);
        login.Controls.Add(passcodeLabel);
        login.Controls.Add(passcode);
        login.Controls.Add(signIn);
        layout.Controls.Add(login);
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        buttons.Controls.AddRange([end, refresh]);
        layout.Controls.Add(buttons);
        box.Controls.Add(layout);
        Controls.Add(box);
        ShowLoginScreen();
        Resize += (_, _) => CenterBox();

        end.Click += async (_, _) => await EndAsync();
        refresh.Click += async (_, _) => await RefreshAsync();
        signIn.Click += async (_, _) => await SignInAsync();
        AcceptButton = signIn;
        Shown += async (_, _) =>
        {
            try
            {
                keyboard = new KeyboardGuard(() => !showingDesktop);
            }
            catch (Win32Exception ex)
            {
                warning.Text = $"Sign-in shortcut protection is unavailable (Windows error {ex.NativeErrorCode}).";
            }

            await RefreshAsync();
        };
        timer.Tick += async (_, _) =>
        {
            if (!showingDesktop)
            {
                var screens = SystemInformation.VirtualScreen;
                if (Bounds != screens)
                {
                    Bounds = screens;
                }

                CenterBox();
                BringToFront();
                if (!ContainsFocus)
                {
                    Activate();
                }
            }

            UpdateRemaining();
            if (++refreshSeconds >= 10 && !ending)
            {
                refreshSeconds = 0;
                await RefreshAsync();
            }
        };
        timer.Start();
    }

    private async Task SignInAsync()
    {
        var name = username.Text.Trim();
        var code = passcode.Text;
        var needsUsername = signInMode != "passcode";
        var needsPasscode = signInMode != "username";
        if ((needsUsername && name.Length == 0)
            || (needsPasscode && (code.Length != 6 || !code.All(ch => ch >= '0' && ch <= '9'))))
        {
            message.Text = "Enter the required sign-in details. Passcodes have six digits.";
            return;
        }

        passcode.Clear();
        await SendAsync(new PatronRequest(Guid.NewGuid(), "login",
            needsUsername ? name : "", needsPasscode ? code : ""), true);
    }

    private async Task EndAsync()
    {
        var answer = MessageBox.Show(this, "End your session?", Text,
            MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer == DialogResult.Yes)
        {
            await SendAsync(new PatronRequest(Guid.NewGuid(), "end", null, null), true);
        }
    }

    private Task RefreshAsync()
    {
        return SendAsync(new PatronRequest(Guid.NewGuid(), "status", null, null), false);
    }

    private async Task SendAsync(PatronRequest request, bool changingSession)
    {
        if (busy || ending)
        {
            return;
        }

        busy = true;
        end.Enabled = false;
        refresh.Enabled = false;
        signIn.Enabled = false;
        try
        {
            var response = await AgentPipeClient.SendAsync(request, CancellationToken.None);
            ApplyResponse(response);
        }
        catch (AgentConnectionException ex)
        {
            message.Text = changingSession && ex.RequestSent
                ? "The request could not be confirmed. Please ask staff for help."
                : "The session service is unavailable. Please ask staff for help.";
            message.Text += $"\nDiagnostic: {ex.Diagnostic}";
            end.Enabled = false;
        }
        finally
        {
            busy = false;
            refresh.Enabled = !ending;
            signIn.Enabled = !ending;
        }
    }

    private void ApplyResponse(PatronResponse response)
    {
        if (response.SignInMode is "both" or "username" or "passcode")
        {
            signInMode = response.SignInMode;
            usernameLabel.Visible = username.Visible = signInMode != "passcode";
            passcodeLabel.Visible = passcode.Visible = signInMode != "username";
        }

        if (response.State == "ending")
        {
            ending = true;
            login.Visible = false;
            ShowLoginScreen();
            remainingAtUpdate = null;
            remaining.Text = "";
            end.Enabled = false;
            message.Text = response.Message ?? "Your session is ending.";
            return;
        }

        if (response.State == "active" && response.RemainingSeconds is >= 0)
        {
            login.Visible = false;
            ShowSessionControls();
            remainingAtUpdate = TimeSpan.FromSeconds(response.RemainingSeconds.Value);
            updatedAt = Stopwatch.GetTimestamp();
            end.Enabled = true;
            message.Text = response.Message ?? "Your session is active.";
            UpdateRemaining();
            return;
        }

        remainingAtUpdate = null;
        login.Visible = true;
        ShowLoginScreen();
        remaining.Text = "";
        end.Enabled = false;
        message.Text = response.Message ?? "The session is unavailable. Please ask staff for help.";
    }

    private void ShowLoginScreen()
    {
        showingDesktop = false;
        box.Dock = DockStyle.None;
        box.Size = new Size(330, 310);
        FormBorderStyle = FormBorderStyle.None;
        Bounds = SystemInformation.VirtualScreen;
        CenterBox();
    }

    private void ShowSessionControls()
    {
        if (showingDesktop)
        {
            return;
        }

        showingDesktop = true;
        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        Size = new Size(330, 310);
        var area = Screen.PrimaryScreen?.WorkingArea ?? Screen.GetWorkingArea(this);
        Location = new Point(area.Right - Width, area.Top);
        box.Dock = DockStyle.Fill;
    }

    private void CenterBox()
    {
        if (!showingDesktop)
        {
            var screen = Screen.PrimaryScreen?.Bounds ?? SystemInformation.VirtualScreen;
            box.Location = new Point(
                screen.Left - Left + (screen.Width - box.Width) / 2,
                screen.Top - Top + (screen.Height - box.Height) / 2);
        }
    }

    private void UpdateRemaining()
    {
        if (remainingAtUpdate is null)
        {
            return;
        }

        var time = remainingAtUpdate.Value - Stopwatch.GetElapsedTime(updatedAt);
        if (time <= TimeSpan.Zero)
        {
            remaining.Text = "Your session time has ended.";
            return;
        }

        var minutes = (long)Math.Ceiling(time.TotalMinutes);
        remaining.Text = $"{minutes} minute{(minutes == 1 ? "" : "s")} remaining";
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
        }

        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            timer.Dispose();
            keyboard?.Dispose();
        }

        base.Dispose(disposing);
    }
}
