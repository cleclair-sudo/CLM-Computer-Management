using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;

namespace Clm.Rr.Agent;

internal sealed record GuestCredential(string Sid, string Password);

internal sealed class GuestCredentialMismatchException(string message) : InvalidOperationException(message);

internal static class GuestCredentialStore
{
    private static readonly string PathName = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "CLM-RR-Agent", "guest.dat");

    public static bool IsConfigured
    {
        get
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\CLM-RR\Agent");
            return File.Exists(PathName) || key?.GetValue("PatronEnabled") is int enabled && enabled == 1;
        }
    }

    public static void MarkConfigured()
    {
        using var key = Registry.LocalMachine.CreateSubKey(@"SOFTWARE\CLM-RR\Agent")
            ?? throw new InvalidOperationException("Could not save the patron sign-in configuration.");
        key.SetValue("PatronEnabled", 1, RegistryValueKind.DWord);
    }

    public static void Create(GuestCredential credential, bool replace = false)
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(credential);
        try
        {
            var protectedData = ProtectedData.Protect(plain, null, DataProtectionScope.LocalMachine);
            var temp = Path.Combine(Path.GetDirectoryName(PathName)!, $".guest-{Guid.NewGuid():N}.tmp");
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(protectedData);
                    file.Flush(flushToDisk: true);
                }

                if (replace && (File.GetAttributes(PathName) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidOperationException("The guest credential cannot be a symbolic link.");
                }

                File.Move(temp, PathName, overwrite: replace);
            }
            finally
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public static void RemoveNewCredential()
    {
        File.Delete(PathName);
    }

    public static GuestCredential Load()
    {
        if ((File.GetAttributes(PathName) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException("The guest credential cannot be a symbolic link.");
        }

        var plain = ProtectedData.Unprotect(File.ReadAllBytes(PathName), null, DataProtectionScope.LocalMachine);
        try
        {
            var guest = JsonSerializer.Deserialize<GuestCredential>(plain)
                ?? throw new InvalidDataException("The guest credential is empty.");
            var expected = GuestAccount.Find();
            if (string.IsNullOrEmpty(guest.Sid) || guest.Password is null
                || !expected.Equals(new SecurityIdentifier(guest.Sid))
                || guest.Password.Length is < 24 or > 127)
            {
                throw new GuestCredentialMismatchException("The saved guest credential does not match the local account or password requirements.");
            }

            return guest;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

}
