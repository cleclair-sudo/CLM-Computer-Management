using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Clm.Rr.Patron;

internal sealed class KeyboardGuard : IDisposable
{
    private readonly Func<bool> isSignInScreen;
    private readonly HookProc callback;
    private IntPtr hook;

    public KeyboardGuard(Func<bool> isSignInScreen)
    {
        this.isSignInScreen = isSignInScreen;
        callback = HandleKey;
        hook = SetWindowsHookEx(13, callback, GetModuleHandle(null), 0);
        if (hook == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not protect sign-in shortcuts.");
        }
    }

    private IntPtr HandleKey(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0 && isSignInScreen())
        {
            var key = Marshal.ReadInt32(data);
            var flags = Marshal.ReadInt32(data, 8);
            var alt = (flags & 0x20) != 0;
            var ctrl = IsDown(0x11);
            if (key is 0x5B or 0x5C
                || (alt && key is 0x09 or 0x1B or 0x73 or 0x20)
                || (ctrl && key == 0x1B))
            {
                return new IntPtr(1);
            }
        }

        return CallNextHookEx(hook, code, message, data);
    }

    private static bool IsDown(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;

    public void Dispose()
    {
        if (hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
        }
    }

    private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr SetWindowsHookEx(int type, HookProc callback, IntPtr module, uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern short GetAsyncKeyState(int key);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetModuleHandle(string? name);
}
