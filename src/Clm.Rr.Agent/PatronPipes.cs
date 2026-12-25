using System.Buffers.Binary;
using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using Clm.Rr.Core;
using Microsoft.Win32.SafeHandles;

namespace Clm.Rr.Agent;

internal sealed class PatronPipes(PatronCoordinator coordinator)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await RunGuestPipeAsync(cancellationToken);
    }

    private async Task RunGuestPipeAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var permissions = new PipeSecurity();
            permissions.SetAccessRuleProtection(true, false);
            permissions.AddAccessRule(new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
                PipeAccessRights.FullControl, AccessControlType.Deny));
            permissions.AddAccessRule(new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                PipeAccessRights.FullControl, AccessControlType.Allow));
            permissions.AddAccessRule(new PipeAccessRule(GuestAccount.Find(),
                PipeAccessRights.ReadWrite, AccessControlType.Allow));
            using var pipe = NamedPipeServerStreamAcl.Create(PatronProtocol.PipeName, PipeDirection.InOut,
                1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, permissions);
            await pipe.WaitForConnectionAsync(cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(150));
            try
            {
                var header = new byte[4];
                // Windows captures the client's security context when pipe data is read.
                await pipe.ReadExactlyAsync(header, timeout.Token);
                var session = ClientSession(pipe);
                SecurityIdentifier? client = null;
                pipe.RunAsClient(() =>
                {
                    using var identity = WindowsIdentity.GetCurrent();
                    client = identity.User;
                });
                if (client is null || !GuestAccount.Find().Equals(client))
                {
                    throw new UnauthorizedAccessException("The pipe client is not the guest account.");
                }

                var length = BinaryPrimitives.ReadInt32LittleEndian(header);
                if (length is < 1 or > PatronProtocol.MaxMessageBytes)
                {
                    throw new InvalidDataException("The patron request is too large.");
                }

                var bytes = new byte[length];
                try
                {
                    await pipe.ReadExactlyAsync(bytes, timeout.Token);
                    var request = JsonSerializer.Deserialize<PatronRequest>(bytes, Json)
                        ?? throw new InvalidDataException("The patron request is empty.");
                    PatronResponse result;
                    if (request.Action == "login")
                    {
                        if (request.Username is null || request.Username.Length > 64
                            || request.Username.Any(char.IsControl) || request.Passcode is null
                            || request.Passcode.Length > 6
                            || !request.Passcode.All(ch => ch >= '0' && ch <= '9'))
                        {
                            result = new PatronResponse("login", "Enter valid sign-in details.", null);
                        }
                        else if (request.Action is "status" or "print" or "cancel-print")
                        {
                            result = await coordinator.PrintRequestAsync(session, request, timeout.Token);
                        }
                        else
                        {
                            result = await coordinator.SignInAsync(request.Username, request.Passcode, session, timeout.Token);
                        }
                    }
                    else
                    {
                        result = coordinator.GuestRequest(session, request.Action);
                    }
                    var response = JsonSerializer.SerializeToUtf8Bytes(result, Json);
                    BinaryPrimitives.WriteInt32LittleEndian(header, response.Length);
                    await pipe.WriteAsync(header, timeout.Token);
                    await pipe.WriteAsync(response, timeout.Token);
                    await pipe.FlushAsync(timeout.Token);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(bytes);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or InvalidOperationException or Win32Exception or OperationCanceledException or JsonException
                or HttpRequestException)
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    AgentWorker.Log($"Patron session request failed: {ex.Message}");
                }
            }
        }
    }

    private static int ClientSession(NamedPipeServerStream pipe)
    {
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var process)
            || !ProcessIdToSessionId(process, out var session) || session == 0)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not identify the client session.");
        }

        return checked((int)session);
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
