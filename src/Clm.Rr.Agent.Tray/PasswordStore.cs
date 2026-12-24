using System.Security.Cryptography;
using System.Text.Json;

namespace Clm.Rr.Agent.Tray;

internal sealed record PasswordRecord(
    string Salt,
    string Hash,
    int Failures,
    DateTimeOffset? LockedUntil,
    string? Username = null);

internal sealed record StaffCredentials(string Username, string Password);

internal static class PasswordStore
{
    private const int Iterations = 600_000;

    public static void Create(StaffCredentials credentials)
    {
        ValidateUsername(credentials.Username);
        if (credentials.Password.Length is < 12 or > 1024)
        {
            throw new ArgumentException("The staff password must be between 12 and 1024 characters.");
        }

        var salt = RandomNumberGenerator.GetBytes(32);
        var hash = Rfc2898DeriveBytes.Pbkdf2(credentials.Password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        var record = new PasswordRecord(Convert.ToBase64String(salt), Convert.ToBase64String(hash), 0, null,
            credentials.Username.Trim());
        using var file = new FileStream(TraySetup.PasswordPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(file, record);
        file.Flush(flushToDisk: true);
    }

    public static bool Check(string username, string password)
    {
        using var guard = new FileStream(TraySetup.PasswordPath + ".lock", FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        var record = JsonSerializer.Deserialize<PasswordRecord>(File.ReadAllText(TraySetup.PasswordPath))
            ?? throw new InvalidDataException("The staff password record is empty.");
        if (record.LockedUntil > DateTimeOffset.UtcNow)
        {
            throw new InvalidOperationException("Too many attempts. Wait five minutes and try again.");
        }

        byte[] salt;
        byte[] expected;
        try
        {
            salt = Convert.FromBase64String(record.Salt);
            expected = Convert.FromBase64String(record.Hash);
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException("The staff password record is invalid.", ex);
        }

        if (salt.Length != 32 || expected.Length != 32 || record.Failures < 0
            || (record.Username is not null && !IsValidUsername(record.Username)))
        {
            throw new InvalidDataException("The staff password record is invalid.");
        }

        var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        var passwordMatches = CryptographicOperations.FixedTimeEquals(actual, expected);
        CryptographicOperations.ZeroMemory(actual);
        var storedUsername = record.Username ?? "admin";
        var correct = passwordMatches && string.Equals(storedUsername, username.Trim(), StringComparison.OrdinalIgnoreCase);
        var failures = correct || record.LockedUntil is not null ? 0 : record.Failures;
        if (!correct)
        {
            failures++;
        }

        var lockedUntil = failures >= 5 ? DateTimeOffset.UtcNow.AddMinutes(5) : (DateTimeOffset?)null;
        Save(record with { Failures = failures, LockedUntil = lockedUntil });
        return correct;
    }

    private static void ValidateUsername(string username)
    {
        if (!IsValidUsername(username))
        {
            throw new ArgumentException("Enter a staff username of 1 to 64 characters without control characters.");
        }
    }

    private static bool IsValidUsername(string username)
    {
        var name = username.Trim();
        return name.Length is >= 1 and <= 64 && !name.Any(char.IsControl);
    }

    private static void Save(PasswordRecord record)
    {
        var temp = Path.Combine(Path.GetDirectoryName(TraySetup.PasswordPath)!, $".password-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, record);
                file.Flush(flushToDisk: true);
            }

            File.Move(temp, TraySetup.PasswordPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }
}
