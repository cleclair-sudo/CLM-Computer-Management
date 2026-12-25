using Microsoft.AspNetCore.Identity;

namespace Clm.Rr.Dashboard;

public sealed partial class DashboardStore
{
    internal PatronSession ReservePatronSession(Guid workstationId, Guid requestId, string username, string passcode)
    {
        ArgumentNullException.ThrowIfNull(username);
        ArgumentNullException.ThrowIfNull(passcode);
        lock (gate)
        {
            var now = DateTimeOffset.UtcNow;
            if (requestId == Guid.Empty || !data.Workstations.Any(item => item.Id == workstationId))
            {
                throw new InvalidOperationException("Invalid workstation or request.");
            }

            if (data.Hours?.IsOpen(now) != true)
            {
                throw new InvalidOperationException("The library is closed.");
            }

            CancelExpiredReservations(now);
            RefreshPatronCredits(now);
            var stationLocks = data.PatronWorkstationLocks ?? [];
            var stationLock = stationLocks.FirstOrDefault(item => item.WorkstationId == workstationId);
            if (stationLock?.LockedUntil > now)
            {
                throw new InvalidOperationException("The login is unavailable.");
            }

            var mode = data.PatronSignInMode ?? "both";
            var validUsername = username.Length is > 0 and <= 64 && !username.Any(char.IsControl);
            var validPasscode = passcode.Length == 6 && passcode.All(ch => ch >= '0' && ch <= '9');
            var index = mode == "passcode" && validPasscode ? GetPasscodeIndex(passcode) : null;
            var login = mode == "passcode"
                ? (data.PublicLogins ?? []).FirstOrDefault(item => !item.Deleted && item.PasscodeIndex == index
                    && index is not null)
                : (data.PublicLogins ?? []).FirstOrDefault(item => !item.Deleted
                    && string.Equals(item.Username, username.Trim(), StringComparison.OrdinalIgnoreCase));
            var locks = data.PatronLoginLocks ?? [];
            var loginLock = login is null ? null : locks.FirstOrDefault(item => item.LoginId == login.Id);
            var loginLocked = loginLock?.LockedUntil is DateTimeOffset until && until > now;
            var validInput = mode switch
            {
                "username" => validUsername,
                "passcode" => validPasscode,
                _ => validUsername && validPasscode
            };
            var hash = login is not null && login.Enabled && !loginLocked && login.PasscodeHash is not null
                ? login.PasscodeHash
                : dummyPasscodeHash;
            var checkedPasscode = validPasscode ? passcode : "invalid";
            var verified = hasher.VerifyHashedPassword(new object(), hash, checkedPasscode)
                != PasswordVerificationResult.Failed;
            var correct = (mode == "username" || (verified && login?.PasscodeHash is not null))
                && validInput && login is not null && login.Enabled && !loginLocked;

            if (!correct)
            {
                var previousStation = stationLock?.LockedUntil is not null ? 0 : stationLock?.FailedAttempts ?? 0;
                var stationFailures = previousStation + 1;
                var stationBlocked = stationFailures >= 5 ? now.AddMinutes(15) : (DateTimeOffset?)null;
                var nextStation = new PatronWorkstationLock(workstationId, stationFailures, stationBlocked);
                var nextLocks = locks;
                if (login is not null && login.Enabled && !loginLocked)
                {
                    var previous = loginLock?.LockedUntil is not null ? 0 : loginLock?.FailedAttempts ?? 0;
                    var failures = previous + 1;
                    nextLocks = ReplaceLoginLock(locks,
                        new PatronLoginLock(login.Id, failures, failures >= 5 ? now.AddMinutes(15) : null));
                }

                Commit(data with
                {
                    PatronLoginLocks = nextLocks,
                    PatronWorkstationLocks = stationLocks.Where(item => item.WorkstationId != workstationId)
                        .Append(nextStation).ToArray()
                });
                throw new InvalidOperationException("The login is unavailable.");
            }

            if (login is null)
            {
                throw new InvalidOperationException("The login is unavailable.");
            }

            var sessions = data.PatronSessions ?? [];
            var existing = sessions.FirstOrDefault(item => item.Id == requestId);
            if (existing is not null)
            {
                if (existing.WorkstationId != workstationId || existing.LoginId != login.Id
                    || existing.Status is PatronSessionStatus.Cancelled or PatronSessionStatus.Ended)
                {
                    throw new InvalidOperationException("The request is unavailable.");
                }

                return existing;
            }

            var today = DateOnly.FromDateTime(now.ToLocalTime().DateTime);
            var alreadyUsed = sessions.Any(item => item.LoginId == login.Id && item.StartedAt is not null
                && DateOnly.FromDateTime(item.StartedAt.Value.ToLocalTime().DateTime) >= today);
            var inUse = sessions.Any(item =>
                (item.LoginId == login.Id || item.WorkstationId == workstationId)
                && item.Status is PatronSessionStatus.Reserved or PatronSessionStatus.Active);
            if (alreadyUsed || inUse)
            {
                throw new InvalidOperationException("The login or workstation is unavailable.");
            }

            var session = new PatronSession(requestId, workstationId, login.Id, now,
                null, null, null, PatronSessionStatus.Reserved);
            Commit(data with
            {
                PatronSessions = [.. sessions, session],
                PatronLoginLocks = locks.Where(item => item.LoginId != login.Id).ToArray(),
                PatronWorkstationLocks = stationLocks.Where(item => item.WorkstationId != workstationId).ToArray()
            });
            return session;
        }
    }

    internal PatronSession StartPatronSession(Guid workstationId, Guid sessionId)
    {
        lock (gate)
        {
            var session = FindPatronSession(workstationId, sessionId);
            var now = DateTimeOffset.UtcNow;
            if (session.Status == PatronSessionStatus.Active)
            {
                return session;
            }

            if (session.Status != PatronSessionStatus.Reserved)
            {
                throw new InvalidOperationException("The reservation is no longer available.");
            }

            if (session.ReservedAt.AddMinutes(2) <= now)
            {
                ReplacePatronSession(session with { Status = PatronSessionStatus.Cancelled });
                throw new InvalidOperationException("The reservation has expired.");
            }

            if (now < session.ReservedAt)
            {
                throw new InvalidOperationException("The system clock is earlier than the reservation.");
            }

            var login = FindPublicLogin(session.LoginId);
            if (!login.Enabled || data.Hours?.IsOpen(now) != true)
            {
                throw new InvalidOperationException("The login is unavailable.");
            }

            var started = session with
            {
                StartedAt = now,
                ExpiresAt = now.AddMinutes(data.DefaultSessionMinutes ?? 60),
                Status = PatronSessionStatus.Active
            };
            ReplacePatronSession(started);
            return started;
        }
    }

    internal void FinishPatronSession(Guid workstationId, Guid sessionId)
    {
        lock (gate)
        {
            var session = FindPatronSession(workstationId, sessionId);
            if (session.Status == PatronSessionStatus.Reserved)
            {
                ReplacePatronSession(session with { Status = PatronSessionStatus.Cancelled });
                return;
            }

            if (session.Status is PatronSessionStatus.Ended or PatronSessionStatus.Cancelled)
            {
                return;
            }

            if (session.Status != PatronSessionStatus.Active)
            {
                throw new InvalidOperationException("The session has already ended.");
            }

            var now = DateTimeOffset.UtcNow;
            if (now < session.StartedAt)
            {
                throw new InvalidOperationException("The system clock is earlier than the session start.");
            }

            ReplacePatronSession(session with { EndedAt = now, Status = PatronSessionStatus.Ended });
        }
    }

    internal PatronSession GetPatronSession(Guid workstationId, Guid sessionId)
    {
        lock (gate)
        {
            var session = FindPatronSession(workstationId, sessionId);
            ApplyPendingExtensions(session);
            return FindPatronSession(workstationId, sessionId);
        }
    }

    internal void RequestPatronExtension(Guid sessionId, Guid operationId, int minutes)
    {
        if (operationId == Guid.Empty || minutes <= 0)
        {
            throw new ArgumentException("Enter a positive number of minutes.");
        }

        lock (gate)
        {
            var session = data.PatronSessions?.FirstOrDefault(item => item.Id == sessionId)
                ?? throw new InvalidOperationException("Patron session not found.");
            var now = DateTimeOffset.UtcNow;
            if (session.Status != PatronSessionStatus.Active || session.DisconnectRequested
                || session.ExpiresAt is null || session.ExpiresAt <= now)
            {
                throw new InvalidOperationException("This session cannot be extended.");
            }

            var pending = data.PendingPatronExtensions ?? [];
            var existing = pending.FirstOrDefault(item => item.Id == operationId);
            var completed = (data.PatronExtensions ?? []).FirstOrDefault(item => item.Id == operationId);
            if (existing is not null || completed is not null)
            {
                if ((existing is not null && (existing.SessionId != sessionId || existing.Minutes != minutes))
                    || (completed is not null && (completed.SessionId != sessionId || completed.Minutes != minutes)))
                {
                    throw new InvalidOperationException("That request was already used for a different extension.");
                }

                return;
            }

            try
            {
                var projected = session.ExpiresAt.Value;
                foreach (var queued in pending.Where(item => item.SessionId == sessionId))
                {
                    projected = projected.AddMinutes(queued.Minutes);
                }

                projected.AddMinutes(minutes);
            }
            catch (ArgumentOutOfRangeException ex)
            {
                throw new ArgumentException("The extension is too long.", ex);
            }

            var request = new PendingPatronExtension(operationId, sessionId, minutes, now);
            Commit(data with { PendingPatronExtensions = [.. pending, request] });
        }
    }

    private void ApplyPendingExtensions(PatronSession session)
    {
        var pending = (data.PendingPatronExtensions ?? [])
            .Where(item => item.SessionId == session.Id).OrderBy(item => item.RequestedAt).ToArray();
        foreach (var request in pending)
        {
            var current = FindPatronSession(session.WorkstationId, session.Id);
            if (current.Status == PatronSessionStatus.Active && !current.DisconnectRequested
                && current.ExpiresAt > DateTimeOffset.UtcNow)
            {
                ExtendPatronSession(session.Id, request.Id, request.Minutes);
            }

            Commit(data with
            {
                PendingPatronExtensions = (data.PendingPatronExtensions ?? [])
                    .Where(item => item.Id != request.Id).ToArray()
            });
        }
    }

    internal void CancelUnstartedPatronSession(Guid workstationId, Guid sessionId)
    {
        lock (gate)
        {
            var session = FindPatronSession(workstationId, sessionId);
            if (session.Status == PatronSessionStatus.Reserved)
            {
                ReplacePatronSession(session with { Status = PatronSessionStatus.Cancelled });
                return;
            }

            if (session.Status == PatronSessionStatus.Cancelled)
            {
                return;
            }

            var now = DateTimeOffset.UtcNow;
            if (session.Status != PatronSessionStatus.Active || session.StartedAt is null
                || now < session.StartedAt || now - session.StartedAt > TimeSpan.FromMinutes(5)
                || (data.PatronExtensions ?? []).Any(item => item.SessionId == sessionId))
            {
                throw new InvalidOperationException("The session can no longer be cancelled.");
            }

            ReplacePatronSession(session with
            {
                StartedAt = null,
                ExpiresAt = null,
                Status = PatronSessionStatus.Cancelled,
                DisconnectRequested = false
            });
        }
    }

    internal PatronSession? GetCurrentPatronSession(Guid workstationId)
    {
        lock (gate)
        {
            CancelExpiredReservations(DateTimeOffset.UtcNow);
            return (data.PatronSessions ?? []).FirstOrDefault(item =>
                item.WorkstationId == workstationId
                && item.Status is PatronSessionStatus.Reserved or PatronSessionStatus.Active);
        }
    }

    private void CancelExpiredReservations(DateTimeOffset now)
    {
        var sessions = data.PatronSessions ?? [];
        if (!sessions.Any(item => item.Status == PatronSessionStatus.Reserved
            && item.ReservedAt.AddMinutes(2) <= now))
        {
            return;
        }

        var updated = sessions.Select(item =>
            item.Status == PatronSessionStatus.Reserved && item.ReservedAt.AddMinutes(2) <= now
                ? item with { Status = PatronSessionStatus.Cancelled }
                : item).ToArray();
        Commit(data with { PatronSessions = updated });
    }

    internal void RequestPatronDisconnect(Guid sessionId)
    {
        lock (gate)
        {
            var session = data.PatronSessions?.FirstOrDefault(item => item.Id == sessionId)
                ?? throw new InvalidOperationException("Patron session not found.");
            if (session.Status != PatronSessionStatus.Active)
            {
                throw new InvalidOperationException("This patron session is not active.");
            }

            if (!session.DisconnectRequested)
            {
                ReplacePatronSession(session with { DisconnectRequested = true });
            }
        }
    }

    internal PatronExtension ExtendPatronSession(Guid sessionId, Guid operationId, int minutes)
    {
        if (operationId == Guid.Empty || minutes <= 0)
        {
            throw new ArgumentException("Enter a valid extension request and a positive number of minutes.");
        }

        lock (gate)
        {
            var extensions = data.PatronExtensions ?? [];
            var existing = extensions.FirstOrDefault(item => item.Id == operationId);
            if (existing is not null)
            {
                if (existing.SessionId != sessionId || existing.Minutes != minutes)
                {
                    throw new InvalidOperationException("That request was already used for a different extension.");
                }

                return existing;
            }

            var session = data.PatronSessions?.FirstOrDefault(item => item.Id == sessionId)
                ?? throw new InvalidOperationException("Patron session not found.");
            var now = DateTimeOffset.UtcNow;
            if (session.Status != PatronSessionStatus.Active || session.DisconnectRequested
                || session.StartedAt is null || now < session.StartedAt
                || session.ExpiresAt is null || session.ExpiresAt <= now)
            {
                throw new InvalidOperationException("This session cannot be extended.");
            }

            var end = session.ExpiresAt.Value.AddMinutes(minutes);
            var extension = new PatronExtension(operationId, sessionId, now, minutes, end);
            var sessions = (data.PatronSessions ?? [])
                .Select(item => item.Id == sessionId ? item with { ExpiresAt = end } : item).ToArray();
            Commit(data with { PatronSessions = sessions, PatronExtensions = [.. extensions, extension] });
            return extension;
        }
    }

    private PatronSession FindPatronSession(Guid workstationId, Guid sessionId)
    {
        return data.PatronSessions?.FirstOrDefault(item => item.Id == sessionId && item.WorkstationId == workstationId)
            ?? throw new InvalidOperationException("Patron session not found.");
    }

    private void ReplacePatronSession(PatronSession session)
    {
        var sessions = (data.PatronSessions ?? [])
            .Select(item => item.Id == session.Id ? session : item).ToArray();
        var pending = data.PendingPatronExtensions;
        if (session.Status is PatronSessionStatus.Ended or PatronSessionStatus.Cancelled)
        {
            pending = pending?.Where(item => item.SessionId != session.Id).ToArray();
        }

        Commit(data with { PatronSessions = sessions, PendingPatronExtensions = pending });
    }

    private static PatronLoginLock[] ReplaceLoginLock(PatronLoginLock[] locks, PatronLoginLock updated)
    {
        return locks.Where(item => item.LoginId != updated.LoginId).Append(updated).ToArray();
    }

    private void RefreshPatronCredits(DateTimeOffset now)
    {
        var sessions = data.PatronSessions ?? [];
        if (sessions.Length == 0 || data.Hours?.IsOpen(now) != true)
        {
            return;
        }

        var today = DateOnly.FromDateTime(now.ToLocalTime().DateTime);
        var inUse = sessions.Where(item => item.Status is PatronSessionStatus.Reserved or PatronSessionStatus.Active)
            .Select(item => item.LoginId)
            .Concat((data.PrintJobs ?? []).Where(item => item.State == "reserved").Select(item => item.LoginId))
            .ToHashSet();
        var used = sessions.Where(item => item.StartedAt is not null)
            .GroupBy(item => item.LoginId)
            .ToDictionary(group => group.Key, group => group.Max(item =>
                DateOnly.FromDateTime(item.StartedAt!.Value.ToLocalTime().DateTime)));
        var entries = new List<PrintCreditEntry>();
        var logins = (data.PublicLogins ?? []).Select(login =>
        {
            if (!login.Enabled || inUse.Contains(login.Id) || !used.TryGetValue(login.Id, out var lastUsed)
                || lastUsed >= today || login.CreditResetForUse >= lastUsed)
            {
                return login;
            }

            var credit = data.DefaultPrintCreditCents ?? 0;
            entries.Add(new PrintCreditEntry(Guid.NewGuid(), login.Id, now, "Daily reset", credit));
            return login with { PrintCreditCents = credit, CreditResetForUse = lastUsed };
        }).ToArray();

        if (entries.Count > 0)
        {
            Commit(data with { PublicLogins = logins, PrintCreditEntries = [.. (data.PrintCreditEntries ?? []), .. entries] });
        }
    }

    private static void ValidatePatronSessions(DashboardData value)
    {
        var sessions = value.PatronSessions ?? [];
        var locks = value.PatronLoginLocks ?? [];
        var stationLocks = value.PatronWorkstationLocks ?? [];
        var extensions = value.PatronExtensions ?? [];
        var pendingExtensions = value.PendingPatronExtensions ?? [];
        if (sessions.Any(item => item is null || item.Id == Guid.Empty
                || !value.Workstations.Any(workstation => workstation.Id == item.WorkstationId)
                || !(value.PublicLogins ?? []).Any(login => login.Id == item.LoginId)
                || !Enum.IsDefined(item.Status)
                || (item.Status is PatronSessionStatus.Reserved or PatronSessionStatus.Cancelled
                    && (item.StartedAt is not null || item.ExpiresAt is not null || item.EndedAt is not null))
                || (item.Status is PatronSessionStatus.Active or PatronSessionStatus.Ended
                    && (item.StartedAt is null || item.ExpiresAt is null
                        || item.StartedAt < item.ReservedAt || item.ExpiresAt <= item.StartedAt))
                || (item.Status == PatronSessionStatus.Active && item.EndedAt is not null)
                || (item.Status == PatronSessionStatus.Ended
                    && (item.EndedAt is null || item.EndedAt < item.StartedAt)))
            || sessions.Select(item => item.Id).Distinct().Count() != sessions.Length
            || sessions.Where(item => item.Status is PatronSessionStatus.Reserved or PatronSessionStatus.Active)
                .GroupBy(item => item.WorkstationId).Any(group => group.Count() > 1)
            || sessions.Where(item => item.Status is PatronSessionStatus.Reserved or PatronSessionStatus.Active)
                .GroupBy(item => item.LoginId).Any(group => group.Count() > 1)
            || locks.Any(item => item is null || item.LoginId == Guid.Empty || item.FailedAttempts < 1
                || !(value.PublicLogins ?? []).Any(login => login.Id == item.LoginId))
            || locks.Select(item => item.LoginId).Distinct().Count() != locks.Length
            || stationLocks.Any(item => item is null || item.WorkstationId == Guid.Empty || item.FailedAttempts < 1
                || !value.Workstations.Any(workstation => workstation.Id == item.WorkstationId))
            || stationLocks.Select(item => item.WorkstationId).Distinct().Count() != stationLocks.Length
            || extensions.Any(item => item is null || item.Id == Guid.Empty || item.Minutes <= 0
                || !sessions.Any(session => session.Id == item.SessionId && session.StartedAt is not null
                    && item.GrantedAt >= session.StartedAt && item.NewExpiry <= session.ExpiresAt))
            || extensions.Select(item => item.Id).Distinct().Count() != extensions.Length
            || pendingExtensions.Any(item => item is null || item.Id == Guid.Empty || item.Minutes <= 0
                || !sessions.Any(session => session.Id == item.SessionId && session.StartedAt is not null))
            || pendingExtensions.Select(item => item.Id).Distinct().Count() != pendingExtensions.Length)
        {
            throw new InvalidDataException("The dashboard data file contains invalid patron session records.");
        }
    }
}
