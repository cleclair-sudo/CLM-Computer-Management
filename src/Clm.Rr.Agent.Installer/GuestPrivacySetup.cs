using Microsoft.Win32;

namespace Clm.Rr.Agent.Installer;

internal static class GuestPrivacySetup
{
    public static void Install()
    {
        using var key = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Policies\Microsoft\Windows\OOBE")
            ?? throw new InvalidOperationException("Could not open the Windows privacy setup policy.");
        key.SetValue("DisablePrivacyExperience", 1, RegistryValueKind.DWord);
        if (key.GetValue("DisablePrivacyExperience") is not int value || value != 1)
        {
            throw new InvalidOperationException("Windows did not save the privacy setup policy.");
        }

        using var logon = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System")
            ?? throw new InvalidOperationException("Could not open the Windows first-sign-in animation policy.");
        logon.SetValue("EnableFirstLogonAnimation", 0, RegistryValueKind.DWord);
        if (logon.GetValue("EnableFirstLogonAnimation") is not int animation || animation != 0)
        {
            throw new InvalidOperationException("Windows did not save the first-sign-in animation policy.");
        }
    }
}
