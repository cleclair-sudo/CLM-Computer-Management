namespace Clm.Rr.Dashboard;

public sealed partial class DashboardStore
{
    public (int Added, int Updated, int Skipped) ImportPublicLogins(
        IReadOnlyList<(string Username, string Passcode)> rows, bool assignMissing)
    {
        if (rows.Count > 200)
        {
            throw new ArgumentException("Import at most 200 accounts at a time.");
        }

        var checkedRows = rows.Select(row =>
        {
            var username = ValidatePublicUsername(row.Username);
            return (Username: username, row.Passcode);
        }).ToArray();

        lock (gate)
        {
            var logins = (data.PublicLogins ?? []).ToList();
            var names = logins.ToDictionary(item => item.Username, StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var updatedIds = new HashSet<Guid>();
            var added = 0;
            var updated = 0;
            var entries = new List<PrintCreditEntry>();
            var indices = (data.PublicLogins ?? []).Where(item => !item.Deleted && item.PasscodeIndex is not null)
                .Select(item => item.PasscodeIndex!).ToHashSet(StringComparer.Ordinal);
            foreach (var row in checkedRows)
            {
                if (!seen.Add(row.Username))
                {
                    continue;
                }

                names.TryGetValue(row.Username, out var existing);
                if (existing is not null && (!assignMissing || existing.Deleted || existing.PasscodeHash is not null))
                {
                    continue;
                }

                ValidatePasscode(row.Passcode);
                var index = GetPasscodeIndex(row.Passcode);
                if (data.PatronSignInMode == "passcode" && !indices.Add(index))
                {
                    throw new InvalidOperationException("A passcode in the CSV is already in use.");
                }

                var hash = hasher.HashPassword(new object(), row.Passcode);
                if (existing is not null)
                {
                    var replacement = existing with { PasscodeHash = hash, PasscodeIndex = index };
                    logins[logins.IndexOf(existing)] = replacement;
                    updatedIds.Add(existing.Id);
                    updated++;
                    continue;
                }

                var credit = data.DefaultPrintCreditCents ?? 0;
                var login = new PublicLogin(Guid.NewGuid(), row.Username,
                    hash, credit, true, PasscodeIndex: index);
                logins.Add(login);
                names.Add(login.Username, login);
                entries.Add(new PrintCreditEntry(Guid.NewGuid(), login.Id, DateTimeOffset.UtcNow, "Starting credit", credit));
                added++;
            }

            if (added > 0 || updated > 0)
            {
                Commit(data with
                {
                    PublicLogins = logins.ToArray(),
                    PrintCreditEntries = [.. (data.PrintCreditEntries ?? []), .. entries],
                    PatronSessions = data.PatronSessions?.Select(item => updatedIds.Contains(item.LoginId)
                        && item.Status == PatronSessionStatus.Reserved
                            ? item with { Status = PatronSessionStatus.Cancelled } : item).ToArray(),
                    PatronLoginLocks = data.PatronLoginLocks?.Where(item => !updatedIds.Contains(item.LoginId)).ToArray()
                });
            }

            return (added, updated, rows.Count - added - updated);
        }
    }

    public void RenamePublicLogin(Guid loginId, string username)
    {
        username = ValidatePublicUsername(username);
        lock (gate)
        {
            var login = FindPublicLogin(loginId);
            EnsurePublicLoginAvailable(login);
            if ((data.PublicLogins ?? []).Any(item => item.Id != loginId
                && item.Username.Equals(username, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("That username already exists or belongs to a deleted account.");
            }

            ReplacePublicLogin(login with { Username = username });
        }
    }

    public void DeletePublicLogin(Guid loginId)
    {
        lock (gate)
        {
            var login = FindPublicLogin(loginId);
            EnsurePublicLoginAvailable(login);
            if ((data.PatronSessions ?? []).Any(item => item.LoginId == loginId
                && item.Status == PatronSessionStatus.Active))
            {
                throw new InvalidOperationException("End the active patron session before deleting this account.");
            }

            var logins = (data.PublicLogins ?? []).Select(item => item.Id == loginId
                ? item with { Deleted = true, Enabled = false, PasscodeHash = null, PasscodeIndex = null }
                : item).ToArray();
            var sessions = data.PatronSessions?.Select(item => item.LoginId == loginId
                && item.Status == PatronSessionStatus.Reserved
                    ? item with { Status = PatronSessionStatus.Cancelled } : item).ToArray();
            Commit(data with { PublicLogins = logins, PatronSessions = sessions });
        }
    }
}
