using System.Buffers.Binary;
using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Clm.Rr.Core;
using Microsoft.Win32.SafeHandles;

namespace Clm.Rr.Agent;

internal sealed class PatronPipes(PatronCoordinator coordinator)
{
    private const string LoginPipe = "CLMRR.WindowsLogon.v1";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var tasks = new[] { RunLogonPipeAsync(shutdown.Token), RunGuestPipeAsync(shutdown.Token) };
        try
        {
            var finished = await Task.WhenAny(tasks);
            await finished;
        }
        finally
        {
            shutdown.Cancel();
            try
            {
                await Task.WhenAll(tasks);
            }
            catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
            {
            }
        }
    }

    private async Task RunLogonPipeAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            using var pipe = new NamedPipeServerStream(LoginPipe, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.WaitForConnectionAsync(cancellationToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            try
            {
                var session = ClientSession(pipe);
                var bytes = new byte[148];
                var response = new byte[260];
                try
                {
                    await pipe.ReadExactlyAsync(bytes, timeout.Token);
                    var magic = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
                    var username = Encoding.Unicode.GetString(bytes, 4, 130).TrimEnd('\0');
                    var passcode = Encoding.Unicode.GetString(bytes, 134, 14).TrimEnd('\0');
                    if (magic == 0x324D4C43)
                    {
                        coordinator.AbortLogon(session);
                    }
                    else if (magic == 0x314D4C43 && username.Length is >= 1 and <= 64
                        && !username.Any(char.IsControl) && passcode.Length == 6
                        && passcode.All(ch => ch >= '0' && ch <= '9'))
                    {
                        var password = await coordinator.SignInAsync(username, passcode, session, timeout.Token);
                        if (password is not null)
                        {
                            BinaryPrimitives.WriteInt32LittleEndian(response, 1);
                            Encoding.Unicode.GetBytes(password.AsSpan(), response.AsSpan(4, 256));
                        }
                    }

                    await pipe.WriteAsync(response, timeout.Token);
                    await pipe.FlushAsync(timeout.Token);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(bytes);
                    CryptographicOperations.ZeroMemory(response);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                or InvalidOperationException or Win32Exception or HttpRequestException
                or OperationCanceledException or System.Security.Cryptography.CryptographicException)
            {
                if (!cancellationToken.IsCancellationRequested)
                {
                    AgentWorker.Log($"Windows patron sign-in could not be completed: {ex.Message}");
                }
            }
        }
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
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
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

                var header = new byte[4];
                await pipe.ReadExactlyAsync(header, timeout.Token);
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
                    var result = coordinator.GuestRequest(session, request.Action);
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
                or InvalidOperationException or Win32Exception or OperationCanceledException or JsonException)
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
