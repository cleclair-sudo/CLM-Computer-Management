using System.Buffers.Binary;
using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using Clm.Rr.Core;
using Microsoft.Win32.SafeHandles;

namespace Clm.Rr.Patron;

internal static class AgentPipeClient
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task<PatronResponse> SendAsync(PatronRequest request, CancellationToken cancellationToken)
    {
        var sent = false;
        var stage = "connect";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(request.Action == "print" ? 155 : 35));
        using var pipe = new NamedPipeClientStream(".", PatronProtocol.PipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        try
        {
            await pipe.ConnectAsync(timeout.Token);
            CheckServer(pipe, ref stage);

            stage = "send";
            var bytes = JsonSerializer.SerializeToUtf8Bytes(request, Json);
            try
            {
                if (bytes.Length > PatronProtocol.MaxMessageBytes)
                {
                    throw new InvalidDataException("The request is too large.");
                }

                var header = new byte[4];
                BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
                sent = true;
                await pipe.WriteAsync(header, timeout.Token);
                await pipe.WriteAsync(bytes, timeout.Token);
                await pipe.FlushAsync(timeout.Token);
                stage = "receive";
                await pipe.ReadExactlyAsync(header, timeout.Token);
                var length = BinaryPrimitives.ReadInt32LittleEndian(header);
                if (length is < 1 or > PatronProtocol.MaxMessageBytes)
                {
                    throw new InvalidDataException("The agent response is invalid.");
                }

                var responseBytes = new byte[length];
                await pipe.ReadExactlyAsync(responseBytes, timeout.Token);
                return JsonSerializer.Deserialize<PatronResponse>(responseBytes, Json)
                    ?? throw new InvalidDataException("The agent response is empty.");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException
            or Win32Exception or JsonException or InvalidOperationException or System.Security.SecurityException)
        {
            var detail = ex switch
            {
                Win32Exception error => $"Windows error {error.NativeErrorCode}",
                UnauthorizedAccessException => "access denied",
                OperationCanceledException => "timeout or cancelled",
                _ => ex.GetType().Name
            };
            throw new AgentConnectionException("The workstation agent could not be contacted.", sent,
                $"{stage}: {detail}", ex);
        }
    }

    private static void CheckServer(NamedPipeClientStream pipe, ref string stage)
    {
        stage = "agent process ID";
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var processId))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        stage = "open agent process";
        using var process = OpenProcess(0x1000, false, processId);
        if (process.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        stage = "open agent token";
        if (!OpenProcessToken(process, 0x0008, out var token))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        stage = "verify agent identity";
        using (token)
        using (var identity = new WindowsIdentity(token.DangerousGetHandle()))
        {
            if (identity.User?.IsWellKnown(WellKnownSidType.LocalSystemSid) != true)
            {
                throw new UnauthorizedAccessException("The workstation agent identity could not be verified.");
            }
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint serverProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeProcessHandle OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle,
        uint processId);

    [DllImport("advapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint desiredAccess, out SafeAccessTokenHandle token);
}
