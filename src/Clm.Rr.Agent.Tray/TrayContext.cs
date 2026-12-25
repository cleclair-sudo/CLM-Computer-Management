using System.ComponentModel;
using System.Security.Principal;

namespace Clm.Rr.Agent.Tray;

internal sealed class TrayContext : ApplicationContext
{
    private readonly NotifyIcon icon;
    private readonly StaffHotkey? hotkey;

    public TrayContext()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Agent controls", null, (_, _) => OpenControls());
        menu.Items.Add("Exit tray", null, (_, _) => ExitThread());
        icon = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "CLM agent controls",
            ContextMenuStrip = menu,
            Visible = true
        };
        icon.DoubleClick += (_, _) => OpenControls();
        using var identity = WindowsIdentity.GetCurrent();
        if (string.Equals(identity.Name, $@"{Environment.MachineName}\LIBRARY GUEST",
            StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                hotkey = new StaffHotkey(OpenControls);
            }
            catch (Win32Exception ex)
            {
                MessageBox.Show($"Ctrl+Shift+L could not be registered: {ex.Message}",
                    "CLM agent controls", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }

    private static void OpenControls()
    {
        try
        {
            Program.StartElevated("--manage");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            MessageBox.Show("Windows administrator approval is required to open agent controls.",
                "CLM agent controls", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(ex.Message, "CLM agent controls", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    protected override void ExitThreadCore()
    {
        hotkey?.Dispose();
        icon.Visible = false;
        icon.Dispose();
        base.ExitThreadCore();
    }
}
