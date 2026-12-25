using System.Diagnostics;
using System.ComponentModel;
using Clm.Rr.Core;
using Clm.Rr.WindowsUi;

namespace Clm.Rr.Patron;

internal sealed class PatronForm : Form
{
    private readonly Label title = new()
    {
        Text = "Welcome to the library",
        AutoSize = true,
        Font = new Font("Segoe UI", 15F, FontStyle.Bold),
        Margin = new Padding(3, 3, 3, 10)
    };
    private readonly Label message = new() { AutoSize = true, MaximumSize = new Size(330, 0) };
    private readonly Label remaining = new() { AutoSize = true };
    private readonly Label warning = new() { AutoSize = true, MaximumSize = new Size(330, 0) };
    private readonly TextBox username = new() { Width = 320, MaxLength = 64 };
    private readonly TextBox passcode = new() { Width = 320, MaxLength = 6, UseSystemPasswordChar = true };
    private readonly Label usernameLabel = new() { Text = "Library username", AutoSize = true };
    private readonly Label passcodeLabel = new() { Text = "Passcode", AutoSize = true };
    private readonly Button signIn = new() { Text = "Sign in", AutoSize = true };
    private readonly FlowLayoutPanel login = new() { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
    private readonly Button end = new()
    {
        Text = "Exit",
        Dock = DockStyle.Bottom,
        Height = 44,
        Enabled = false,
        Visible = false
    };
    private readonly Button refresh = new() { Text = "Check connection", AutoSize = true, Tag = "secondary" };
    private readonly Button staffLogin = new() { Text = "Staff Login", AutoSize = true, Tag = "secondary" };
    private readonly ProgressBar preparing = new()
    {
        Width = 320,
        Height = 14,
        Style = ProgressBarStyle.Marquee,
        MarqueeAnimationSpeed = 35,
        Visible = false,
        Margin = new Padding(3, 12, 3, 8)
    };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 1000 };
    private readonly Panel box = new() { Size = new Size(400, 420), BackColor = SystemColors.Control, AutoScroll = true };
    private TimeSpan? remainingAtUpdate;
    private long updatedAt;
    private int refreshSeconds;
    private bool busy;
    private bool ending;
    private bool showingDesktop;
    private KeyboardGuard? keyboard;
    private string? signInMode;
    private bool staffControlsOpen;

    public PatronForm()
    {
        Text = "Library computer";
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        ControlBox = false;
        ShowInTaskbar = false;
        BackColor = SystemInformation.HighContrast ? SystemColors.Desktop : Color.Black;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(22),
            ColumnCount = 1,
            AutoSize = true
        };
        layout.Controls.Add(title);
        layout.Controls.Add(remaining);
        layout.Controls.Add(message);
        layout.Controls.Add(warning);
        layout.Controls.Add(preparing);
        login.Controls.Add(usernameLabel);
        login.Controls.Add(username);
        login.Controls.Add(passcodeLabel);
        login.Controls.Add(passcode);
        login.Controls.Add(signIn);
        login.Visible = false;
        signIn.Enabled = false;
        message.Text = "Connecting to the session service...";
        layout.Controls.Add(login);
        layout.Controls.Add(refresh);
        layout.Controls.Add(staffLogin);
        box.Controls.Add(layout);
        box.Controls.Add(end);
        AgentTheme.Apply(box);
        Controls.Add(box);
        ShowLoginScreen();
        Resize += (_, _) => CenterBox();

        end.Click += async (_, _) => await EndAsync();
        refresh.Click += async (_, _) => await RefreshAsync();
        signIn.Click += async (_, _) => await SignInAsync();
        staffLogin.Click += async (_, _) => await OpenStaffControlsAsync();
        AcceptButton = signIn;
        Shown += async (_, _) =>
        {
            try
            {
                keyboard = new KeyboardGuard(() => !showingDesktop && !staffControlsOpen);
            }
            catch (Win32Exception ex)
            {
                warning.Text = $"Sign-in shortcut protection is unavailable (Windows error {ex.NativeErrorCode}).";
            }

            await RefreshAsync();
        };
        timer.Tick += async (_, _) =>
        {
            if (!showingDesktop && !staffControlsOpen)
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
            if (++refreshSeconds >= 10 && !ending && !staffControlsOpen)
            {
                refreshSeconds = 0;
                await RefreshAsync();
            }
        };
        timer.Start();
    }

    private async Task SignInAsync()
    {
        if (signInMode is null)
        {
            message.Text = "Check the connection before signing in.";
            return;
        }

        var name = username.Text.Trim();
        var code = passcode.Text;
        var needsUsername = signInMode != "passcode";
        var needsPasscode = signInMode != "username";
        if ((needsUsername && name.Length == 0)
            || (needsPasscode && (code.Length != 6 || !code.All(ch => ch >= '0' && ch <= '9'))))
        {
            message.Text = needsPasscode
                ? "Enter the required sign-in details. Passcodes have six digits."
                : "Enter your library username.";
            return;
        }

        passcode.Clear();
        await SendAsync(new PatronRequest(Guid.NewGuid(), "login",
            needsUsername ? name : "", needsPasscode ? code : ""), true);
    }

    private async Task OpenStaffControlsAsync()
    {
        if (staffControlsOpen)
        {
            return;
        }
        if (busy)
        {
            message.Text = "Wait for the current request to finish before opening Staff Login.";
            return;
        }

        staffControlsOpen = true;
        staffLogin.Enabled = false;
        TopMost = false;
        try
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "CLM-RR Agent");
            var executable = Path.Combine(folder, "Clm.Rr.Agent.Tray.exe");
            if (!File.Exists(executable) || (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0
                || (File.GetAttributes(executable) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException("Staff controls are missing or invalid. Update the workstation installer.");
            }
            var start = new ProcessStartInfo(executable) { UseShellExecute = true, Verb = "runas" };
            start.ArgumentList.Add("--manage");
            using var process = Process.Start(start)
                ?? throw new InvalidOperationException("Could not open staff controls.");
            await process.WaitForExitAsync();
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            MessageBox.Show(this, "Windows administrator approval is required for Staff Login.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException
            or UnauthorizedAccessException or System.Security.SecurityException)
        {
            MessageBox.Show(this, $"Staff controls could not be opened: {ex.Message}",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            staffControlsOpen = false;
            staffLogin.Enabled = true;
            TopMost = true;
        }
    }

    private async Task EndAsync()
    {
        if (busy || ending)
        {
            return;
        }

        var answer = MessageBox.Show(this,
            "End your session? The agent will close supported apps, delete selected guest files and browser data, then sign out of Windows. Other data may remain.",
            Text,
            MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer == DialogResult.Yes)
        {
            ShowPreparingScreen();
            Refresh();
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
            if (response.State == "active" && response.Print is not null)
            {
                using var prompt = new PrintConfirmation(response.Print);
                var confirmed = prompt.ShowDialog(this) == DialogResult.OK;
                var printRequest = new PatronRequest(Guid.NewGuid(), confirmed ? "print" : "cancel-print", null, null,
                    response.Print.JobId, response.Print.Quote.PriceCents, response.Print.Quote.CountDuplexAsTwoPages);
                changingSession = true;
                var printed = await AgentPipeClient.SendAsync(printRequest, CancellationToken.None);
                ApplyResponse(printed);
            }
        }
        catch (AgentConnectionException ex)
        {
            if (request.Action == "end")
            {
                ShowSessionControls();
                end.Visible = true;
                end.Enabled = !ex.RequestSent;
            }

            message.Text = changingSession && ex.RequestSent
                ? "The request could not be confirmed. Please ask staff for help."
                : "The session service is unavailable. Please ask staff for help.";
            message.Text += $"\nDiagnostic: {ex.Diagnostic}";
            if (request.Action != "end")
            {
                end.Enabled = false;
            }
        }
        finally
        {
            busy = false;
            refresh.Enabled = !ending;
            signIn.Enabled = !ending && signInMode is not null && login.Visible;
        }
    }

    private void ApplyResponse(PatronResponse response)
    {
        if (response.SignInMode is "both" or "username" or "passcode")
        {
            signInMode = response.SignInMode;
            usernameLabel.Visible = username.Visible = signInMode != "passcode";
            passcodeLabel.Visible = passcode.Visible = signInMode != "username";
            if (signInMode == "username")
            {
                passcode.Clear();
            }
            else if (signInMode == "passcode")
            {
                username.Clear();
            }
        }

        if (response.State == "ending")
        {
            ending = true;
            remainingAtUpdate = null;
            remaining.Text = "";
            ShowPreparingScreen();
            return;
        }

        if (response.State == "active" && response.RemainingSeconds is >= 0)
        {
            login.Visible = false;
            ShowSessionControls();
            remainingAtUpdate = TimeSpan.FromSeconds(response.RemainingSeconds.Value);
            updatedAt = Stopwatch.GetTimestamp();
            end.Enabled = true;
            end.Visible = true;
            message.Text = response.Message ?? "Your session is active.";
            UpdateRemaining();
            return;
        }

        remainingAtUpdate = null;
        login.Visible = response.State == "login" && signInMode is not null;
        ShowLoginScreen();
        remaining.Text = "";
        end.Enabled = false;
        end.Visible = false;
        message.Text = response.Message ?? "The session is unavailable. Please ask staff for help.";
    }

    private void ShowLoginScreen()
    {
        showingDesktop = false;
        preparing.Visible = false;
        refresh.Visible = true;
        staffLogin.Visible = true;
        warning.Visible = true;
        box.Dock = DockStyle.None;
        box.Size = new Size(400, 420);
        title.Text = "Welcome to the library";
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
        preparing.Visible = false;
        refresh.Visible = true;
        staffLogin.Visible = true;
        warning.Visible = true;
        FormBorderStyle = FormBorderStyle.FixedToolWindow;
        Size = new Size(380, 270);
        var area = Screen.PrimaryScreen?.WorkingArea ?? Screen.GetWorkingArea(this);
        Location = new Point(area.Right - Width, area.Bottom - Height);
        box.Dock = DockStyle.Fill;
        title.Text = "Your session";
    }

    private void ShowPreparingScreen()
    {
        ShowLoginScreen();
        login.Visible = false;
        refresh.Visible = false;
        staffLogin.Visible = false;
        warning.Visible = false;
        end.Enabled = false;
        end.Visible = false;
        title.Text = "Getting the computer ready";
        message.Text = "Please wait while we reset this computer. Patron privacy and security is extremely important to us. "
            + "If this takes more than 45 seconds, please notify staff.";
        preparing.Visible = true;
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
