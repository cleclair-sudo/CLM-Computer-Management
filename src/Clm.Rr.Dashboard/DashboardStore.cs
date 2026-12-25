using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clm.Rr.Core;
using Microsoft.AspNetCore.Identity;

namespace Clm.Rr.Dashboard;

public sealed record Workstation(Guid Id, string Name, Guid? RoomId = null, int? Column = null, int? Row = null);

public sealed record ManualSession(
    Guid Id,
    Guid WorkstationId,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    int PrintedPages,
    long? ManualChargeCents)
{
    [JsonIgnore]
    public long PrintChargeCents => ManualChargeCents ?? (long)PrintedPages * SessionRecord.PrintPriceCents;
}

public sealed record AccountInfo(string PasswordHash, string SecurityStamp, bool ChangeRequired);

public sealed record StaffAccount(string Username, string PasswordHash, string SecurityStamp, bool Enabled,
    string Role = "Operator");

public sealed record StaffIdentity(string Username, string Role, string SecurityStamp, bool ChangeRequired);

public sealed record DashboardPreferences(
    string Theme, string[] NotificationEmails, bool WorkstationOffline, bool AgentErrors, bool DashboardErrors);

public sealed record AgentCredential(Guid WorkstationId, string KeyHash);

public sealed record WorkstationAppInventory(Guid WorkstationId, DateTimeOffset ReportedAt, InventoryApp[] Apps);

public sealed record DashboardData(
    int Version,
    AccountInfo Account,
    Workstation[] Workstations,
    ManualSession[] Sessions,
    OpeningHours? Hours,
    int? DefaultSessionMinutes,
    long? DefaultPrintCreditCents,
    AgentCredential[]? AgentCredentials,
    PublicLogin[]? PublicLogins,
    PrintCreditEntry[]? PrintCreditEntries,
    PatronSession[]? PatronSessions = null,
    PatronLoginLock[]? PatronLoginLocks = null,
    PatronWorkstationLock[]? PatronWorkstationLocks = null,
    PatronExtension[]? PatronExtensions = null,
    PendingPatronExtension[]? PendingPatronExtensions = null,
    StaffAccount[]? StaffAccounts = null,
    DashboardPreferences? Preferences = null,
    string? PatronSignInMode = null,
    int? PatronPasscodeMigration = null,
    string? PasscodeIndexKeyId = null,
    WorkstationAppInventory[]? AppInventories = null,
    string[]? AppBlocklist = null,
    BlockedApp[]? BlockedApps = null,
    RoomMap[]? Rooms = null,
    int PrintPriceCents = 30,
    PrintJobCharge[]? PrintJobs = null,
    bool CountDuplexAsTwoPages = false,
    DateOnly? LastPrintClosingReset = null,
    string[]? PatronCleanupDirectories = null,
    PatronBrowserSettings? PatronBrowsers = null,
    PatronAppBaselineSettings? PatronAppBaseline = null);

public sealed partial class DashboardStore : IDisposable
{
    private readonly object gate = new();
    private readonly string filePath;
    private readonly FileStream lockFile;
    private readonly PasswordHasher<object> hasher = new();
    private readonly string dummyPasscodeHash;
    private readonly byte[] passcodeIndexKey;
    private readonly JsonSerializerOptions json = new() { WriteIndented = true };
    private DashboardData data;

    public DashboardStore(string directory)
    {
        dummyPasscodeHash = hasher.HashPassword(new object(), Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));
        filePath = Path.Combine(directory, "dashboard.json");
        lockFile = new FileStream(Path.Combine(directory, "dashboard.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);

        if (File.Exists(filePath))
        {
            data = JsonSerializer.Deserialize<DashboardData>(File.ReadAllText(filePath), json)
                ?? throw new InvalidDataException("Dashboard data is empty.");
            Validate(data);
            var migratePasscodes = data.PatronPasscodeMigration is null;
            if (migratePasscodes)
            {
                data = data with
                {
                    PublicLogins = data.PublicLogins?.Select(item => item with
                    {
                        PasscodeHash = null,
                        PasscodeIndex = null
                    }).ToArray(),
                    PatronSessions = data.PatronSessions?.Select(item => item.Status == PatronSessionStatus.Reserved
                        ? item with { Status = PatronSessionStatus.Cancelled } : item).ToArray(),
                    PatronLoginLocks = null,
                    PatronWorkstationLocks = null,
                    PatronSignInMode = "both",
                    PatronPasscodeMigration = 1,
                    PasscodeIndexKeyId = null
                };
            }

            passcodeIndexKey = LoadPasscodeIndexKey(directory, data);
            var keyId = Convert.ToHexString(SHA256.HashData(passcodeIndexKey));
            if (data.PasscodeIndexKeyId is not null && data.PasscodeIndexKeyId != keyId)
            {
                throw new InvalidDataException("The passcode index key does not match the dashboard data backup.");
            }

            if (migratePasscodes || data.PasscodeIndexKeyId is null)
            {
                data = data with { PasscodeIndexKeyId = keyId };
                Save(data);
            }

            return;
        }

        var account = new AccountInfo(hasher.HashPassword(new object(), "admin"), NewStamp(), true);
        data = new DashboardData(1, account, [], [], null, null, null, null, null, null,
            PatronPasscodeMigration: 1);
        passcodeIndexKey = LoadPasscodeIndexKey(directory, data);
        data = data with { PasscodeIndexKeyId = Convert.ToHexString(SHA256.HashData(passcodeIndexKey)) };
        Save(data);
    }

    public AccountInfo GetAccount()
    {
        lock (gate)
        {
            return data.Account;
        }
    }

    public StaffIdentity? Authenticate(string username, string password)
    {
        lock (gate)
        {
            var staff = (data.StaffAccounts ?? []).FirstOrDefault(item =>
                string.Equals(item.Username, username, StringComparison.OrdinalIgnoreCase));
            var admin = string.Equals(username, "admin", StringComparison.OrdinalIgnoreCase);
            var hash = admin ? data.Account.PasswordHash : staff?.PasswordHash ?? dummyPasscodeHash;
            var correctPassword = hasher.VerifyHashedPassword(new object(), hash, password)
                != PasswordVerificationResult.Failed;
            if (!correctPassword)
            {
                return null;
            }

            if (admin)
            {
                return new StaffIdentity("admin", "Admin", data.Account.SecurityStamp, data.Account.ChangeRequired);
            }

            return staff?.Enabled == true
                ? new StaffIdentity(staff.Username, staff.Role, staff.SecurityStamp, false)
                : null;
        }
    }

    public string? GetStaffStamp(string username, string role)
    {
        lock (gate)
        {
            if (role == "Admin" && username == "admin")
            {
                return data.Account.SecurityStamp;
            }

            return role is "Operator" or "Admin"
                ? (data.StaffAccounts ?? []).FirstOrDefault(item => item.Enabled
                    && item.Role == role
                    && string.Equals(item.Username, username, StringComparison.OrdinalIgnoreCase))?.SecurityStamp
                : null;
        }
    }

    public void ChangePassword(string username, string role, string currentPassword, string newPassword)
    {
        lock (gate)
        {
            if (newPassword.Length < 12)
            {
                throw new ArgumentException("The new password must be at least 12 characters.");
            }

            if (role == "Admin" && username == "admin")
            {
                if (hasher.VerifyHashedPassword(new object(), data.Account.PasswordHash, currentPassword)
                    == PasswordVerificationResult.Failed)
                {
                    throw new InvalidOperationException("The current password is incorrect.");
                }

                var account = new AccountInfo(hasher.HashPassword(new object(), newPassword), NewStamp(), false);
                Commit(data with { Account = account });
                return;
            }

            var staff = (data.StaffAccounts ?? []).FirstOrDefault(item => item.Enabled
                && string.Equals(item.Username, username, StringComparison.OrdinalIgnoreCase));
            if (staff is null || staff.Role != role
                || hasher.VerifyHashedPassword(new object(), staff.PasswordHash, currentPassword)
                    == PasswordVerificationResult.Failed)
            {
                throw new InvalidOperationException("The current password is incorrect.");
            }

            var updated = staff with { PasswordHash = hasher.HashPassword(new object(), newPassword), SecurityStamp = NewStamp() };
            Commit(data with { StaffAccounts = data.StaffAccounts!.Select(item => item == staff ? updated : item).ToArray() });
        }
    }

    public DashboardData GetSnapshot()
    {
        lock (gate)
        {
            RefreshPatronCredits(DateTimeOffset.UtcNow);
            return data with
            {
                Workstations = (Workstation[])data.Workstations.Clone(),
                Sessions = (ManualSession[])data.Sessions.Clone(),
                AgentCredentials = data.AgentCredentials is null
                    ? null
                    : (AgentCredential[])data.AgentCredentials.Clone(),
                PublicLogins = data.PublicLogins is null ? null : (PublicLogin[])data.PublicLogins.Clone(),
                PrintCreditEntries = data.PrintCreditEntries is null
                    ? null
                    : (PrintCreditEntry[])data.PrintCreditEntries.Clone(),
                PatronSessions = data.PatronSessions is null
                    ? null
                    : (PatronSession[])data.PatronSessions.Clone(),
                PatronLoginLocks = data.PatronLoginLocks is null
                    ? null
                    : (PatronLoginLock[])data.PatronLoginLocks.Clone(),
                PatronWorkstationLocks = data.PatronWorkstationLocks is null
                    ? null
                    : (PatronWorkstationLock[])data.PatronWorkstationLocks.Clone(),
                PatronExtensions = data.PatronExtensions is null
                    ? null
                    : (PatronExtension[])data.PatronExtensions.Clone(),
                PendingPatronExtensions = data.PendingPatronExtensions is null
                    ? null
                    : (PendingPatronExtension[])data.PendingPatronExtensions.Clone(),
                StaffAccounts = data.StaffAccounts is null
                    ? null
                    : (StaffAccount[])data.StaffAccounts.Clone(),
                Preferences = data.Preferences is null
                    ? null
                    : data.Preferences with { NotificationEmails = (string[])data.Preferences.NotificationEmails.Clone() },
                AppInventories = data.AppInventories?.Select(item => item with
                {
                    Apps = (InventoryApp[])item.Apps.Clone()
                }).ToArray(),
                AppBlocklist = data.AppBlocklist is null ? null : (string[])data.AppBlocklist.Clone(),
                PatronCleanupDirectories = data.PatronCleanupDirectories is null
                    ? null : (string[])data.PatronCleanupDirectories.Clone(),
                BlockedApps = data.BlockedApps is null ? null : (BlockedApp[])data.BlockedApps.Clone(),
                Rooms = data.Rooms is null ? null : (RoomMap[])data.Rooms.Clone(),
                PrintJobs = data.PrintJobs is null ? null : (PrintJobCharge[])data.PrintJobs.Clone(),
                Hours = data.Hours is null ? null : data.Hours with
                {
                    Weekly = (WeeklyHours[])data.Hours.Weekly.Clone(),
                    Special = (SpecialHours[])data.Hours.Special.Clone()
                }
            };
        }
    }

    public void AddWorkstation(string name, Guid? roomId = null, int? column = null, int? row = null)
    {
        name = name.Trim();
        if (name.Length is < 1 or > 80)
        {
            throw new ArgumentException("Enter a workstation name of 1 to 80 characters.");
        }

        lock (gate)
        {
            if (data.Workstations.Any(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("A workstation with that name already exists.");
            }

            ValidateLocation(data, null, roomId, column, row);
            var item = new Workstation(Guid.NewGuid(), name, roomId, column, row);
            Commit(data with { Workstations = [.. data.Workstations, item] });
        }
    }

    public void StartSession(Guid workstationId)
    {
        lock (gate)
        {
            if (!data.Workstations.Any(item => item.Id == workstationId))
            {
                throw new InvalidOperationException("Workstation not found.");
            }

            if (data.Sessions.Any(item => item.WorkstationId == workstationId && item.EndedAt is null))
            {
                throw new InvalidOperationException("This workstation already has an open manual record.");
            }

            var session = new ManualSession(Guid.NewGuid(), workstationId, DateTimeOffset.UtcNow, null, 0, null);
            Commit(data with { Sessions = [.. data.Sessions, session] });
        }
    }

    public void EndSession(Guid sessionId)
    {
        lock (gate)
        {
            var session = FindSession(sessionId);
            if (session.EndedAt is not null)
            {
                throw new InvalidOperationException("This manual record is already closed.");
            }

            var now = DateTimeOffset.UtcNow;
            if (now < session.StartedAt)
            {
                throw new InvalidOperationException("The system clock is earlier than the session start.");
            }

            ReplaceSession(session with { EndedAt = now });
        }
    }

    public void SetPrintedPages(Guid sessionId, int pages)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pages);
        lock (gate)
        {
            ReplaceSession(FindSession(sessionId) with { PrintedPages = pages });
        }
    }

    public void SetManualCharge(Guid sessionId, long? cents)
    {
        if (cents < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(cents));
        }

        lock (gate)
        {
            ReplaceSession(FindSession(sessionId) with { ManualChargeCents = cents });
        }
    }

    public void SetWeeklyHours(WeeklyHours[] weekly)
    {
        ValidateWeekly(weekly);
        lock (gate)
        {
            var special = data.Hours?.Special ?? [];
            var hours = new OpeningHours((WeeklyHours[])weekly.Clone(), special);
            Commit(data with { Hours = hours });
        }
    }

    public void SetSpecialHours(DateOnly date, OpenWindow window)
    {
        ValidateWindow(window);
        lock (gate)
        {
            var hours = data.Hours ?? throw new InvalidOperationException("Save weekly hours first.");
            var special = hours.Special.Where(item => item.Date != date)
                .Append(new SpecialHours(date, window)).OrderBy(item => item.Date).ToArray();
            Commit(data with { Hours = hours with { Special = special } });
        }
    }

    public void RemoveSpecialHours(DateOnly date)
    {
        lock (gate)
        {
            var hours = data.Hours ?? throw new InvalidOperationException("Opening hours are not configured.");
            if (!hours.Special.Any(item => item.Date == date))
            {
                throw new InvalidOperationException("Special hours not found.");
            }

            var special = hours.Special.Where(item => item.Date != date).ToArray();
            Commit(data with { Hours = hours with { Special = special } });
        }
    }

    public void SetLoginDefaults(int minutes, long printCreditCents)
    {
        if (minutes <= 0 || printCreditCents < 0)
        {
            throw new ArgumentException("Enter a positive session length and a non-negative print credit.");
        }

        lock (gate)
        {
            Commit(data with { DefaultSessionMinutes = minutes, DefaultPrintCreditCents = printCreditCents });
        }
    }

    public string IssueAgentKey(Guid workstationId)
    {
        lock (gate)
        {
            if (!data.Workstations.Any(item => item.Id == workstationId))
            {
                throw new InvalidOperationException("Workstation not found.");
            }

            var key = RandomNumberGenerator.GetBytes(32);
            var hash = Convert.ToHexString(SHA256.HashData(key));
            var credentials = (data.AgentCredentials ?? [])
                .Where(item => item.WorkstationId != workstationId)
                .Append(new AgentCredential(workstationId, hash)).ToArray();
            Commit(data with { AgentCredentials = credentials });
            return Convert.ToHexString(key);
        }
    }

    public string? AuthenticateAgent(Guid workstationId, string key)
    {
        if (key.Length != 64 || !key.All(Uri.IsHexDigit))
        {
            return null;
        }

        lock (gate)
        {
            var credential = data.AgentCredentials?.FirstOrDefault(item => item.WorkstationId == workstationId);
            if (credential is null)
            {
                return null;
            }

            var hash = SHA256.HashData(Convert.FromHexString(key));
            return CryptographicOperations.FixedTimeEquals(hash, Convert.FromHexString(credential.KeyHash))
                ? credential.KeyHash
                : null;
        }
    }

    public void AddPublicLogin(string username, string passcode)
    {
        username = ValidatePublicUsername(username);
        ValidatePasscode(passcode);
        lock (gate)
        {
            var logins = data.PublicLogins ?? [];
            if (logins.Any(item => string.Equals(item.Username, username, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("That username already exists.");
            }

            var credit = data.DefaultPrintCreditCents ?? 0;
            var index = GetPasscodeIndex(passcode);
            EnsureUniquePasscode(index, null);
            var login = new PublicLogin(Guid.NewGuid(), username,
                hasher.HashPassword(new object(), passcode), credit, true, PasscodeIndex: index);
            var entry = new PrintCreditEntry(Guid.NewGuid(), login.Id, DateTimeOffset.UtcNow, "Starting credit", credit);
            Commit(data with
            {
                PublicLogins = [.. logins, login],
                PrintCreditEntries = [.. (data.PrintCreditEntries ?? []), entry]
            });
        }
    }

    public void SetPublicPasscode(Guid loginId, string passcode)
    {
        ValidatePasscode(passcode);
        lock (gate)
        {
            var login = FindPublicLogin(loginId);
            EnsurePublicLoginAvailable(login);
            var index = GetPasscodeIndex(passcode);
            EnsureUniquePasscode(index, loginId);
            var logins = (data.PublicLogins ?? []).Select(item => item.Id == loginId
                ? item with { PasscodeHash = hasher.HashPassword(new object(), passcode), PasscodeIndex = index }
                : item).ToArray();
            var sessions = data.PatronSessions?.Select(item =>
                item.LoginId == login.Id && item.Status == PatronSessionStatus.Reserved
                    ? item with { Status = PatronSessionStatus.Cancelled }
                    : item).ToArray();
            var locks = data.PatronLoginLocks?.Where(item => item.LoginId != loginId).ToArray();
            Commit(data with { PublicLogins = logins, PatronSessions = sessions, PatronLoginLocks = locks });
        }
    }

    public void SetPublicLoginEnabled(Guid loginId, bool enabled)
    {
        lock (gate)
        {
            var login = FindPublicLogin(loginId);
            EnsurePublicLoginAvailable(login);
            ReplacePublicLogin(login with { Enabled = enabled });
        }
    }

    public bool AdjustPrintCredit(Guid operationId, Guid loginId, string username, long amountCents, bool charge)
    {
        if (operationId == Guid.Empty || amountCents <= 0)
        {
            throw new ArgumentException("Enter a valid request and an amount greater than zero.");
        }

        lock (gate)
        {
            RefreshPatronCredits(DateTimeOffset.UtcNow);
            var login = FindPublicLogin(loginId);
            EnsurePublicLoginAvailable(login);
            if (!string.Equals(login.Username, username.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("The selected username does not match the login.");
            }

            var action = charge ? "Print charge" : "Credit added";
            var existing = data.PrintCreditEntries?.FirstOrDefault(item => item.Id == operationId);
            if (existing is not null)
            {
                if (existing.LoginId != loginId || existing.AmountCents != amountCents || existing.Action != action)
                {
                    throw new InvalidOperationException("That request was already used for a different transaction.");
                }

                return false;
            }

            if (charge && amountCents > AvailablePrintCredit(login))
            {
                throw new InvalidOperationException("The charge cannot exceed the available print credit.");
            }

            if (!charge && amountCents > long.MaxValue - login.PrintCreditCents)
            {
                throw new InvalidOperationException("The resulting credit is too large.");
            }

            var balance = charge ? login.PrintCreditCents - amountCents : login.PrintCreditCents + amountCents;
            var logins = (data.PublicLogins ?? [])
                .Select(item => item.Id == loginId ? item with { PrintCreditCents = balance } : item).ToArray();
            var entry = new PrintCreditEntry(operationId, loginId, DateTimeOffset.UtcNow, action, amountCents);
            Commit(data with
            {
                PublicLogins = logins,
                PrintCreditEntries = [.. (data.PrintCreditEntries ?? []), entry]
            });
            return true;
        }
    }

    private PublicLogin FindPublicLogin(Guid loginId)
    {
        return data.PublicLogins?.FirstOrDefault(item => item.Id == loginId)
            ?? throw new InvalidOperationException("Public login not found.");
    }

    private void ReplacePublicLogin(PublicLogin login)
    {
        var logins = (data.PublicLogins ?? [])
            .Select(item => item.Id == login.Id ? login : item).ToArray();
        Commit(data with { PublicLogins = logins });
    }

    private static void ValidatePasscode(string passcode)
    {
        if (passcode is null || passcode.Length != 6 || passcode.Any(ch => ch < '0' || ch > '9'))
        {
            throw new ArgumentException("The passcode must contain exactly six digits.");
        }
    }

    private static string ValidatePublicUsername(string username)
    {
        ArgumentNullException.ThrowIfNull(username);
        username = username.Trim();
        if (username.Length is < 1 or > 64 || username.Any(char.IsControl))
        {
            throw new ArgumentException("Enter a username of 1 to 64 characters.");
        }

        return username;
    }

    private static void EnsurePublicLoginAvailable(PublicLogin login)
    {
        if (login.Deleted)
        {
            throw new InvalidOperationException("Public login not found.");
        }
    }

    private ManualSession FindSession(Guid id)
    {
        return data.Sessions.FirstOrDefault(item => item.Id == id)
            ?? throw new InvalidOperationException("Session record not found.");
    }

    private void ReplaceSession(ManualSession session)
    {
        var sessions = data.Sessions.Select(item => item.Id == session.Id ? session : item).ToArray();
        Commit(data with { Sessions = sessions });
    }

    private void Commit(DashboardData next)
    {
        Save(next);
        data = next;
    }

    private void Save(DashboardData next)
    {
        var tempPath = Path.Combine(Path.GetDirectoryName(filePath)!, $".dashboard-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, next, json);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    private static void Validate(DashboardData value)
    {
        if (value.Version != 1 || value.Account is null || string.IsNullOrWhiteSpace(value.Account.PasswordHash)
            || string.IsNullOrWhiteSpace(value.Account.SecurityStamp)
            || value.Workstations is null || value.Sessions is null
            || value.DefaultSessionMinutes <= 0 || value.DefaultPrintCreditCents < 0)
        {
            throw new InvalidDataException("The dashboard data file is invalid or has an unsupported version.");
        }

        var staff = value.StaffAccounts ?? [];
        if (staff.Any(item => item is null || string.IsNullOrWhiteSpace(item.Username)
                || item.Username.Length > 64 || item.Username.Any(char.IsControl)
                || item.Username.Equals("admin", StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(item.PasswordHash) || string.IsNullOrWhiteSpace(item.SecurityStamp)
                || item.Role is not ("Operator" or "Admin"))
            || staff.Select(item => item.Username).Distinct(StringComparer.OrdinalIgnoreCase).Count() != staff.Length)
        {
            throw new InvalidDataException("The dashboard data file contains invalid staff accounts.");
        }

        if (value.Preferences is not null && !ArePreferencesValid(value.Preferences))
        {
            throw new InvalidDataException("The dashboard data file contains invalid dashboard preferences.");
        }

        if (value.Workstations.Any(item => item is null || item.Id == Guid.Empty
                || string.IsNullOrWhiteSpace(item.Name) || item.Name.Length > 80)
            || value.Workstations.Select(item => item.Id).Distinct().Count() != value.Workstations.Length
            || value.Workstations.Select(item => item.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()
                != value.Workstations.Length
            || value.Sessions.Any(item => item is null || item.Id == Guid.Empty || item.PrintedPages < 0
                || item.ManualChargeCents < 0
                || !value.Workstations.Any(workstation => workstation.Id == item.WorkstationId)
                || (item.EndedAt is not null && item.EndedAt < item.StartedAt))
            || value.Sessions.Select(item => item.Id).Distinct().Count() != value.Sessions.Length
            || value.Sessions.Where(item => item.EndedAt is null).GroupBy(item => item.WorkstationId)
                .Any(group => group.Count() > 1))
        {
            throw new InvalidDataException("The dashboard data file contains invalid records.");
        }

        if (value.Hours is not null)
        {
            try
            {
                ValidateWeekly(value.Hours.Weekly);
                if (value.Hours.Special is null
                    || value.Hours.Special.Any(item => item is null || item.Window is null)
                    || value.Hours.Special.Select(item => item.Date).Distinct().Count() != value.Hours.Special.Length)
                {
                    throw new ArgumentException("Special hours are invalid.");
                }

                foreach (var item in value.Hours.Special)
                {
                    ValidateWindow(item.Window);
                }
            }

            catch (ArgumentException ex)
            {
                throw new InvalidDataException("The dashboard data file contains invalid opening hours.", ex);
            }
        }

        if (value.AgentCredentials is not null
            && (value.AgentCredentials.Any(item => item is null || item.KeyHash is null
                    || item.KeyHash.Length != 64 || !item.KeyHash.All(Uri.IsHexDigit)
                    || !value.Workstations.Any(workstation => workstation.Id == item.WorkstationId))
                || value.AgentCredentials.Select(item => item.WorkstationId).Distinct().Count()
                    != value.AgentCredentials.Length))
        {
            throw new InvalidDataException("The dashboard data file contains invalid agent credentials.");
        }

        var logins = value.PublicLogins ?? [];
        var entries = value.PrintCreditEntries ?? [];
        if (logins.Any(item => item is null || item.Id == Guid.Empty
                || string.IsNullOrWhiteSpace(item.Username) || item.Username.Length > 64
                || item.Username.Any(char.IsControl)
                || (item.PasscodeHash is not null && string.IsNullOrWhiteSpace(item.PasscodeHash))
                || (item.PasscodeHash is null && item.PasscodeIndex is not null)
                || item.PrintCreditCents < 0 || (item.Deleted && item.Enabled)
                || (item.PasscodeIndex is not null && (item.PasscodeIndex.Length != 64
                    || !item.PasscodeIndex.All(Uri.IsHexDigit)
                    || item.PasscodeIndex != item.PasscodeIndex.ToUpperInvariant())))
            || logins.Select(item => item.Id).Distinct().Count() != logins.Length
            || logins.Select(item => item.Username).Distinct(StringComparer.OrdinalIgnoreCase).Count() != logins.Length
            || entries.Any(item => item is null || item.Id == Guid.Empty || item.AmountCents < 0
                || item.Action is not ("Starting credit" or "Credit added" or "Print charge" or "Daily reset" or "Closing reset")
                || !logins.Any(login => login.Id == item.LoginId))
            || entries.Select(item => item.Id).Distinct().Count() != entries.Length)
        {
            throw new InvalidDataException("The dashboard data file contains invalid public login records.");
        }

        if (value.PatronPasscodeMigration is not (null or 1)
            || (value.PasscodeIndexKeyId is not null && (value.PasscodeIndexKeyId.Length != 64
                || !value.PasscodeIndexKeyId.All(Uri.IsHexDigit)))
            || value.PatronSignInMode is not (null or "both" or "username" or "passcode")
            || (value.PatronSignInMode == "passcode" && !PasscodeAccountsReady(logins)))
        {
            throw new InvalidDataException("The dashboard data file contains invalid patron sign-in settings.");
        }

        ValidateAppSettings(value);
        ValidateRoomMaps(value);
        ValidatePrinting(value);
        ValidatePatronSessions(value);
    }

    private static void ValidateWeekly(WeeklyHours[] weekly)
    {
        if (weekly is null || weekly.Length != 7
            || weekly.Any(item => item is null || !Enum.IsDefined(item.Day) || item.Window is null)
            || weekly.Select(item => item.Day).Distinct().Count() != 7)
        {
            throw new ArgumentException("Enter hours for all seven days.");
        }

        foreach (var item in weekly)
        {
            ValidateWindow(item.Window);
        }
    }

    private static void ValidateWindow(OpenWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (!window.Closed && window.Closes <= window.Opens)
        {
            throw new ArgumentException("Closing time must be after opening time on the same day.");
        }
    }

    private static string NewStamp() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    public void Dispose()
    {
        lockFile.Dispose();
    }
}
