using Clm.Rr.Core;

namespace Clm.Rr.Dashboard;

public sealed record PrintJobCharge(Guid Id, Guid WorkstationId, Guid SessionId, Guid LoginId,
    int SourcePages, bool Duplex, int Pages, int PriceCents, bool CountDuplexAsTwoPages,
    long BalanceBeforeCents, string State, bool ResetAtClose = false, DateTimeOffset? RequestedAt = null);

public sealed record PrintJobSummary(DateTimeOffset? Time, string Workstation, int Pages,
    int BilledPages, bool Duplex, long CostCents, string Status);

public sealed partial class DashboardStore
{
    public PrintJobSummary[] GetRecentPrintJobs()
    {
        lock (gate)
        {
            var names = data.Workstations.ToDictionary(item => item.Id, item => item.Name);
            return (data.PrintJobs ?? []).Reverse()
                .OrderByDescending(item => item.RequestedAt ?? DateTimeOffset.MinValue)
                .Take(15)
                .Select(item => new PrintJobSummary(item.RequestedAt, names[item.WorkstationId],
                    item.SourcePages, item.Pages, item.Duplex, (long)item.Pages * item.PriceCents,
                    item.State switch
                    {
                        "charged" => "Submission confirmed",
                        "cancelled" => "Cancelled",
                        _ => "Reserved / awaiting submission confirmation"
                    }))
                .ToArray();
        }
    }

    public void SetPrintPrice(int priceCents, bool countDuplexAsTwoPages)
    {
        if (priceCents is < 1 or > 10000)
        {
            throw new ArgumentException("Enter a print price between 1 and 10,000 cents.");
        }
        lock (gate)
        {
            Commit(data with { PrintPriceCents = priceCents, CountDuplexAsTwoPages = countDuplexAsTwoPages });
        }
    }

    internal PrintQuote GetPrintQuote(Guid workstationId, PrintBillingRequest request, string action)
    {
        if (request.JobId == Guid.Empty || request.SessionId == Guid.Empty || request.Pages is < 1 or > 10000
            || action is not ("quote" or "reserve" or "complete" or "cancel"))
        {
            throw new ArgumentException("The print request is invalid.");
        }
        lock (gate)
        {
            var previous = (data.PrintJobs ?? []).FirstOrDefault(item => item.Id == request.JobId);
            if (previous is not null)
            {
                if (previous.WorkstationId != workstationId || previous.SessionId != request.SessionId
                    || previous.SourcePages != request.Pages || previous.Duplex != request.Duplex
                    || (action != "quote" && (previous.PriceCents != request.PriceCents
                        || previous.CountDuplexAsTwoPages != request.CountDuplexAsTwoPages)))
                {
                    throw new InvalidOperationException("This print job was already used with different details.");
                }
                if (previous.State == "cancelled")
                {
                    throw new InvalidOperationException("This print reservation was cancelled.");
                }
                if (action == "reserve" && previous.ResetAtClose)
                    throw new InvalidOperationException("The library closed after this print reservation. Ask staff to reconcile it.");
                if (action == "cancel")
                {
                    if (previous.State == "charged")
                        throw new InvalidOperationException("A completed print charge cannot be cancelled.");
                    ReplacePrintJob(previous with { State = "cancelled" });
                    return Quote(previous with { State = "cancelled" });
                }
                if (action == "complete" && previous.State == "reserved")
                {
                    var login = FindPublicLogin(previous.LoginId);
                    var cost = (long)previous.Pages * previous.PriceCents;
                    if (!previous.ResetAtClose && login.PrintCreditCents < cost)
                        throw new InvalidOperationException("The reserved print balance is no longer available.");
                    var completed = previous with { State = "charged" };
                    var entry = new PrintCreditEntry(previous.Id, login.Id, DateTimeOffset.UtcNow, "Print charge", cost);
                    Commit(data with
                    {
                        PublicLogins = data.PublicLogins!.Select(item => item.Id == login.Id
                            ? item with { PrintCreditCents = item.PrintCreditCents - (previous.ResetAtClose ? 0 : cost) } : item).ToArray(),
                        PrintCreditEntries = [.. (data.PrintCreditEntries ?? []), entry],
                        PrintJobs = data.PrintJobs!.Select(item => item.Id == previous.Id ? completed : item).ToArray()
                    });
                    return Quote(completed);
                }
                return Quote(previous);
            }
            if (action is "complete" or "cancel")
                throw new InvalidOperationException("The print reservation was not found.");

            RefreshPatronCredits(DateTimeOffset.UtcNow);
            var session = FindPatronSession(workstationId, request.SessionId);
            if (session.Status != PatronSessionStatus.Active || session.DisconnectRequested
                || session.ExpiresAt is null || session.ExpiresAt <= DateTimeOffset.UtcNow
                || data.Hours?.IsOpen(DateTimeOffset.UtcNow) != true)
                throw new InvalidOperationException("An active patron session is required to print.");
            var account = FindPublicLogin(session.LoginId);
            EnsurePublicLoginAvailable(account);
            if (!account.Enabled)
                throw new InvalidOperationException("The patron account is disabled.");

            var pages = request.Duplex && !data.CountDuplexAsTwoPages ? (request.Pages + 1) / 2 : request.Pages;
            var available = AvailablePrintCredit(account);
            var pending = new PrintJobCharge(request.JobId, workstationId, session.Id, account.Id,
                request.Pages, request.Duplex, pages, data.PrintPriceCents, data.CountDuplexAsTwoPages,
                available, "reserved", RequestedAt: DateTimeOffset.UtcNow);
            if (action == "quote") return Quote(pending) with { Reserved = false };
            if (request.PriceCents != data.PrintPriceCents || request.CountDuplexAsTwoPages != data.CountDuplexAsTwoPages)
                throw new InvalidOperationException("Print pricing changed. Review the new balance before printing.");
            if ((long)pages * data.PrintPriceCents > available)
                throw new InvalidOperationException("There is not enough print balance for this job.");
            if ((data.PrintCreditEntries ?? []).Any(item => item.Id == request.JobId))
                throw new InvalidOperationException("This print transaction ID is already in use.");
            Commit(data with { PrintJobs = [.. (data.PrintJobs ?? []), pending] });
            return Quote(pending);
        }
    }

    private long AvailablePrintCredit(PublicLogin login)
    {
        var held = (data.PrintJobs ?? []).Where(item => item.LoginId == login.Id && item.State == "reserved" && !item.ResetAtClose)
            .Sum(item => (long)item.Pages * item.PriceCents);
        return login.PrintCreditCents - held;
    }

    private void ReplacePrintJob(PrintJobCharge job)
    {
        Commit(data with { PrintJobs = data.PrintJobs!.Select(item => item.Id == job.Id ? job : item).ToArray() });
    }

    private static PrintQuote Quote(PrintJobCharge job)
    {
        var cost = (long)job.Pages * job.PriceCents;
        return new PrintQuote(job.Id, job.Pages, job.PriceCents, job.BalanceBeforeCents,
            cost, job.BalanceBeforeCents - cost, job.State == "charged", job.State == "reserved",
            job.SourcePages, job.Duplex, job.CountDuplexAsTwoPages);
    }

    private static void ValidatePrinting(DashboardData value)
    {
        var jobs = value.PrintJobs ?? [];
        if (value.PrintPriceCents is < 1 or > 10000 || jobs.Any(item => item is null)
            || jobs.Select(item => item.Id).Distinct().Count() != jobs.Length
            || jobs.Any(item => item.Id == Guid.Empty || item.SourcePages is < 1 or > 10000
                || item.Pages != (item.Duplex && !item.CountDuplexAsTwoPages ? (item.SourcePages + 1) / 2 : item.SourcePages)
                || item.PriceCents is < 1 or > 10000 || item.State is not ("reserved" or "charged" or "cancelled")
                || item.BalanceBeforeCents < (long)item.Pages * item.PriceCents
                || !(value.PatronSessions ?? []).Any(session => session.Id == item.SessionId
                    && session.WorkstationId == item.WorkstationId && session.LoginId == item.LoginId)
                || (item.State == "charged" && !(value.PrintCreditEntries ?? []).Any(entry => entry.Id == item.Id
                    && entry.LoginId == item.LoginId && entry.Action == "Print charge"
                    && entry.AmountCents == (long)item.Pages * item.PriceCents)))
            || jobs.Where(item => item.State == "reserved" && !item.ResetAtClose).GroupBy(item => item.LoginId).Any(group =>
                group.Sum(item => (long)item.Pages * item.PriceCents)
                    > (value.PublicLogins ?? []).First(item => item.Id == group.Key).PrintCreditCents))
            throw new InvalidDataException("The dashboard data contains invalid print settings or reservations.");
    }

    internal void ResetPrintBalancesAtClosing(DateTimeOffset now)
    {
        lock (gate)
        {
            if (data.Hours is null) return;
            var local = now.ToLocalTime();
            var today = DateOnly.FromDateTime(local.DateTime);
            DateOnly? due = null;
            for (var offset = 0; offset <= 366; offset++)
            {
                var day = today.AddDays(-offset);
                var hours = data.Hours.ForDate(day);
                if (!hours.Closed && (offset > 0 || TimeOnly.FromDateTime(local.DateTime) >= hours.Closes))
                {
                    due = day;
                    break;
                }
            }
            if (due is null || data.LastPrintClosingReset >= due) return;
            if (data.LastPrintClosingReset is null && due < today)
            {
                Commit(data with { LastPrintClosingReset = due });
                return;
            }
            var credit = data.DefaultPrintCreditCents ?? 0;
            var logins = data.PublicLogins ?? [];
            var entries = logins.Where(item => !item.Deleted)
                .Select(item => new PrintCreditEntry(Guid.NewGuid(), item.Id, now, "Closing reset", credit));
            Commit(data with
            {
                LastPrintClosingReset = due,
                PublicLogins = logins.Select(item => item.Deleted ? item
                    : item with { PrintCreditCents = credit, CreditResetForUse = due }).ToArray(),
                PrintCreditEntries = [.. (data.PrintCreditEntries ?? []), .. entries],
                PrintJobs = data.PrintJobs?.Select(item => item.State == "reserved"
                    ? item with { ResetAtClose = true } : item).ToArray()
            });
        }
    }
}
