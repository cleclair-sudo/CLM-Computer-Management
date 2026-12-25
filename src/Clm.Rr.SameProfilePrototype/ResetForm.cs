using System.Runtime.InteropServices;

namespace Clm.Rr.SameProfilePrototype;

internal sealed class ResetForm : Form
{
    private readonly Button reset = new() { Text = "Reset test profile", AutoSize = true };
    private readonly Label status = new() { AutoSize = true, MaximumSize = new Size(520, 0) };
    private bool running;

    public ResetForm()
    {
        Text = "CLM same-profile reset prototype";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(610, 460);
        MinimumSize = new Size(550, 420);

        var layout = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(24),
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true
        };
        layout.Controls.Add(new Label
        {
            Text = "Experimental test only",
            Font = new Font("Segoe UI", 15, FontStyle.Bold),
            AutoSize = true
        });
        layout.Controls.Add(new Label
        {
            Text = "Use only in a disposable LIBRARY GUEST profile without an installed CLM agent or cleanup task. This is not integrated with the CLM agent and does not block the next user.",
            AutoSize = true,
            MaximumSize = new Size(520, 0),
            Margin = new Padding(3, 10, 3, 10)
        });
        layout.Controls.Add(new Label
        {
            Text = "The reset permanently deletes the guest's Desktop, Documents, Downloads, Pictures, Music and Videos contents, Chrome and Edge profile data, recent items, and Office unsaved files. It closes Chrome, Edge and Office apps without saving.",
            AutoSize = true,
            MaximumSize = new Size(520, 0),
            Margin = new Padding(3, 0, 3, 10)
        });
        layout.Controls.Add(new Label
        {
            Text = "Other app data, Office recovery files, temporary files, clipboard history, OneDrive, other drives and network files may remain. Disable other sync clients before testing. Office may need to be signed in again. A failure may occur after some files are already deleted.",
            AutoSize = true,
            MaximumSize = new Size(520, 0),
            Margin = new Padding(3, 0, 3, 12)
        });
        reset.Click += ResetClick;
        layout.Controls.Add(reset);
        layout.Controls.Add(status);
        Controls.Add(layout);
    }

    private async void ResetClick(object? sender, EventArgs e)
    {
        if (running)
        {
            return;
        }

        var answer = MessageBox.Show(this,
            "Permanently delete the listed guest files and browser data? Library-owned files, shortcuts and browser settings will also be deleted. Synchronized folders can propagate deletion to the cloud. This cannot be undone.",
            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes)
        {
            return;
        }

        running = true;
        reset.Enabled = false;
        status.Text = "Closing supported apps and cleaning the selected locations...";
        try
        {
            await Task.Run(PrototypeReset.Run);
            Clipboard.Clear();
            status.Text = "Selected locations were processed. Other patron data and clipboard history may remain. This is not a verified privacy reset.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.ComponentModel.Win32Exception or System.Security.SecurityException or ArgumentException
            or ExternalException or OverflowException or NotSupportedException or DllNotFoundException
            or EntryPointNotFoundException)
        {
            status.Text = "Reset stopped. Some files may already have been deleted. Do not use this profile for another patron.";
            MessageBox.Show(this, $"{status.Text}\n\n{ex.Message}",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            running = false;
            reset.Enabled = true;
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (running)
        {
            e.Cancel = true;
        }

        base.OnFormClosing(e);
    }
}
