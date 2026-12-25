using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Clm.Rr.Agent.Tray;

internal sealed class StaffHotkey : NativeWindow, IDisposable
{
    private const int HotkeyId = 1;
    private const int HotkeyMessage = 0x0312;
    private readonly Action openControls;

    public StaffHotkey(Action openControls)
    {
        this.openControls = openControls;
        CreateHandle(new CreateParams());
        if (!RegisterHotKey(Handle, HotkeyId, 0x0002 | 0x0004 | 0x4000, 0x4C))
        {
            var error = Marshal.GetLastWin32Error();
            DestroyHandle();
            throw new Win32Exception(error);
        }
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == HotkeyMessage && message.WParam == (IntPtr)HotkeyId)
        {
            openControls();
        }

        base.WndProc(ref message);
    }

    public void Dispose()
    {
        if (Handle == IntPtr.Zero)
        {
            return;
        }

        if (!UnregisterHotKey(Handle, HotkeyId))
        {
            var error = Marshal.GetLastWin32Error();
            DestroyHandle();
            MessageBox.Show($"Ctrl+Shift+L could not be unregistered: {new Win32Exception(error).Message}",
                "CLM agent controls", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        DestroyHandle();
    }

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
}
