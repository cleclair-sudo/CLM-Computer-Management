using System.Buffers.Binary;
using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Clm.Rr.Agent;

internal sealed class WindowsLogonPipe(PatronCoordinator coordinator)
{
    public async Task RunAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var security = new PipeSecurity();
            security.SetAccessRuleProtection(true, false);
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
                PipeAccessRights.FullControl, AccessControlType.Deny));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                PipeAccessRights.FullControl, AccessControlType.Allow));
            using var pipe = NamedPipeServerStreamAcl.Create("CLMRR.WindowsLogon.v1", PipeDirection.InOut,
                1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
            await pipe.WaitForConnectionAsync(token);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            var request = new byte[148];
            var response = new byte[260];
            try
            {
                await pipe.ReadExactlyAsync(request, timeout.Token);
                if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var process)
                    || !ProcessIdToSessionId(process, out var session) || session == 0)
                {
                    throw new InvalidOperationException("Could not identify the Windows sign-in session.");
                }
                pipe.RunAsClient(() =>
                {
                    using var identity = WindowsIdentity.GetCurrent();
                    if (identity.User?.IsWellKnown(WellKnownSidType.LocalSystemSid) != true)
                    {
                        throw new UnauthorizedAccessException("Only Windows system sign-in can request guest credentials.");
                    }
                });

                var action = BinaryPrimitives.ReadUInt32LittleEndian(request);
                if (action == 0x324D4C43)
                {
                    coordinator.WindowsSignInFailed(
                        BinaryPrimitives.ReadUInt32LittleEndian(request.AsSpan(4)),
                        BinaryPrimitives.ReadUInt32LittleEndian(request.AsSpan(8)));
                }
                else if (action is 0x314D4C43 or 0x334D4C43)
                {
                    var guest = coordinator.WindowsSignIn(action == 0x314D4C43);
                    if (guest is not null)
                    {
                        BinaryPrimitives.WriteUInt32LittleEndian(response, 1);
                        Encoding.Unicode.GetBytes(guest.Password.AsSpan(), response.AsSpan(4, 254));
                    }
                }
                else
                {
                    throw new InvalidDataException("Invalid Windows sign-in request.");
                }
                await pipe.WriteAsync(response, timeout.Token);
                await pipe.FlushAsync(timeout.Token);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException
                or Win32Exception or OperationCanceledException or System.Security.SecurityException
                or System.Security.Cryptography.CryptographicException or System.Text.Json.JsonException or ArgumentException)
            {
                if (!token.IsCancellationRequested)
                {
                    AgentWorker.Log($"Windows sign-in request failed: {ex.Message}");
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(request);
                CryptographicOperations.ZeroMemory(response);
            }
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);
}
