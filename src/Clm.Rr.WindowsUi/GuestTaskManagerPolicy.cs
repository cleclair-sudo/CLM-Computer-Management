using System.Runtime.InteropServices;
using Clm.Rr.Agent;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Clm.Rr.WindowsUi;

internal enum TaskManagerPolicyState
{
    Unmanaged,
    Conflict,
    Enabled,
    Disabled
}

internal static class GuestTaskManagerPolicy
{
    private const string PolicyPath = @"Software\Microsoft\Windows\CurrentVersion\Policies\System";
    private const string MarkerPath = @"Software\Policies\CLM-RR\TaskManager";
    private const string PolicyValue = "DisableTaskMgr";
    private const string MarkerValue = "Enabled";
    public static TaskManagerPolicyState Read()
    {
        return GuestUserPolicy.WithPolicy(root => GetState(root));
    }

    public static void EnsureDefault()
    {
        GuestUserPolicy.WithPolicy(root =>
        {
            var state = GetState(root);
            if (state == TaskManagerPolicyState.Conflict)
            {
                throw new InvalidOperationException(
                    "Another local policy already configures Task Manager for LIBRARY GUEST. It was not changed.");
            }

            if (state == TaskManagerPolicyState.Unmanaged)
            {
                SetValues(root, true);
                return true;
            }

            return false;
        });
    }

    public static void SetEnabled(bool enabled)
    {
        GuestUserPolicy.WithPolicy(root =>
        {
            var state = GetState(root);
            if (state == TaskManagerPolicyState.Conflict)
            {
                throw new InvalidOperationException(
                    "Another local policy already configures Task Manager for LIBRARY GUEST. It was not changed.");
            }

            if ((enabled && state == TaskManagerPolicyState.Enabled)
                || (!enabled && state is TaskManagerPolicyState.Disabled or TaskManagerPolicyState.Unmanaged))
            {
                return false;
            }

            SetValues(root, enabled);
            return true;
        });
    }

    private static TaskManagerPolicyState GetState(RegistryKey root)
    {
        using var marker = root.OpenSubKey(MarkerPath);
        using var policy = root.OpenSubKey(PolicyPath);
        var owned = marker?.GetValue(MarkerValue);
        var value = policy?.GetValue(PolicyValue);
        if (owned is null)
        {
            return value is null ? TaskManagerPolicyState.Unmanaged : TaskManagerPolicyState.Conflict;
        }

        if (owned is int setting && setting == 1 && value is int disabled && disabled == 1)
        {
            return TaskManagerPolicyState.Enabled;
        }

        if (owned is int off && off == 0 && value is int allowed && allowed == 0)
        {
            return TaskManagerPolicyState.Disabled;
        }

        throw new InvalidOperationException(
            "The saved Task Manager policy was changed outside CLM. Review the guest's local policy before continuing.");
    }

    private static void SetValues(RegistryKey root, bool enabled)
    {
        using var marker = root.CreateSubKey(MarkerPath)
            ?? throw new InvalidOperationException("Could not open the CLM policy marker.");
        using var policy = root.CreateSubKey(PolicyPath)
            ?? throw new InvalidOperationException("Could not open the guest Task Manager policy.");
        try
        {
            policy.SetValue(PolicyValue, enabled ? 1 : 0, RegistryValueKind.DWord);
            marker.SetValue(MarkerValue, enabled ? 1 : 0, RegistryValueKind.DWord);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            throw new InvalidOperationException(
                "The guest Task Manager policy could not be updated and may have been partially changed.", ex);
        }
    }
}

internal static class GuestUserPolicy
{
    private static readonly Guid RegistryExtension = new("35378EAC-683F-11D2-A89A-00C04FBBCFA2");
    private static readonly Guid ApplicationId = new("5DA41128-30DD-4DA6-8427-D747573B5C22");

    public static T WithPolicy<T>(Func<RegistryKey, T> action)
    {
        using var policyLock = new Mutex(false, @"Global\CLMRRTaskManagerPolicy");
        var acquired = false;
        try
        {
            try
            {
                acquired = policyLock.WaitOne(0);
            }
            catch (AbandonedMutexException ex)
            {
                acquired = true;
                throw new InvalidOperationException(
                    "A previous guest policy operation did not finish. Check the guest policy before continuing.", ex);
            }

            if (!acquired)
            {
                throw new InvalidOperationException("Another guest policy operation is running.");
            }

            var guest = GuestAccount.Find();
            var gpo = (IGroupPolicyObject2)new GroupPolicyObject();
            try
            {
                Marshal.ThrowExceptionForHR(gpo.OpenForPrincipal(guest.Value, 1));
                Marshal.ThrowExceptionForHR(gpo.GetRegistryKey(1, out var handle));
                using var safeHandle = new SafeRegistryHandle(handle, true);
                using var root = RegistryKey.FromHandle(safeHandle);
                var result = action(root);
                if (result is bool changed && changed)
                {
                    var extension = RegistryExtension;
                    var application = ApplicationId;
                    var hr = gpo.Save(false, true, ref extension, ref application);
                    if (hr < 0)
                    {
                        throw new InvalidOperationException(
                            "Windows could not save the guest policy. The policy may have been partially changed.",
                            Marshal.GetExceptionForHR(hr));
                    }
                }

                return result;
            }
            finally
            {
                Marshal.FinalReleaseComObject(gpo);
            }
        }
        finally
        {
            if (acquired)
            {
                policyLock.ReleaseMutex();
            }
        }
    }

    [ComImport]
    [Guid("EA502722-A23D-11D1-A7D3-0000F87571E3")]
    private class GroupPolicyObject;

    [ComImport]
    [Guid("7E37D5E7-263D-45CF-842B-96A95C63E46C")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGroupPolicyObject2
    {
        void Slot00();
        void Slot01();
        void Slot02();
        void Slot03();
        [PreserveSig] int Save([MarshalAs(UnmanagedType.Bool)] bool machine,
            [MarshalAs(UnmanagedType.Bool)] bool add, ref Guid extension, ref Guid application);
        void Slot05();
        void Slot06();
        void Slot07();
        void Slot08();
        void Slot09();
        void Slot10();
        void Slot11();
        [PreserveSig] int GetRegistryKey(uint section, out IntPtr key);
        void Slot13();
        void Slot14();
        void Slot15();
        void Slot16();
        void Slot17();
        [PreserveSig] int OpenForPrincipal([MarshalAs(UnmanagedType.LPWStr)] string sid, uint flags);
    }
}
