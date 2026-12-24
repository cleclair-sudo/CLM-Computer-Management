using System.Security.Cryptography;
using System.Text;

namespace Clm.Rr.Dashboard;

public sealed partial class DashboardStore
{
    public string GetPatronSignInMode()
    {
        lock (gate)
        {
            return data.PatronSignInMode ?? "both";
        }
    }

    public void SetPatronSignInMode(string mode)
    {
        if (mode is not ("both" or "username" or "passcode"))
        {
            throw new ArgumentException("Choose a valid patron sign-in mode.");
        }

        lock (gate)
        {
            if (mode == "passcode" && !PasscodeAccountsReady(data.PublicLogins ?? []))
            {
                throw new InvalidOperationException(
                    "Reset every existing patron passcode, then resolve any duplicate passcodes before enabling passcode-only sign-in.");
            }

            var sessions = data.PatronSessions?.Select(item => item.Status == PatronSessionStatus.Reserved
                ? item with { Status = PatronSessionStatus.Cancelled } : item).ToArray();
            Commit(data with { PatronSignInMode = mode, PatronSessions = sessions });
        }
    }

    private static bool PasscodeAccountsReady(IEnumerable<PublicLogin> accounts)
    {
        var active = accounts.Where(item => !item.Deleted).ToArray();
        return active.All(item => item.PasscodeIndex is not null && item.PasscodeHash is not null)
            && active.Select(item => item.PasscodeIndex).Distinct(StringComparer.Ordinal).Count() == active.Length;
    }

    private string GetPasscodeIndex(string passcode)
    {
        return Convert.ToHexString(HMACSHA256.HashData(passcodeIndexKey, Encoding.UTF8.GetBytes(passcode)));
    }

    private void EnsureUniquePasscode(string index, Guid? except)
    {
        if (data.PatronSignInMode == "passcode"
            && (data.PublicLogins ?? []).Any(item => !item.Deleted && item.Id != except && item.PasscodeIndex == index))
        {
            throw new InvalidOperationException("That passcode is already in use.");
        }
    }

    private static byte[] LoadPasscodeIndexKey(string directory, DashboardData value)
    {
        var path = Path.Combine(directory, "passcode-index.key");
        if (!File.Exists(path))
        {
            if (value.PasscodeIndexKeyId is not null
                || (value.PublicLogins ?? []).Any(item => item.PasscodeIndex is not null))
            {
                throw new InvalidDataException("The passcode index key is missing. Restore it from the dashboard backup.");
            }

            var key = RandomNumberGenerator.GetBytes(32);
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using var stream = new FileStream(path, options);
            stream.Write(key);
            stream.Flush(flushToDisk: true);
            return key;
        }

        var existing = File.ReadAllBytes(path);
        if (existing.Length != 32)
        {
            throw new InvalidDataException("The passcode index key is invalid. Restore it from the dashboard backup.");
        }

        return existing;
    }
}
