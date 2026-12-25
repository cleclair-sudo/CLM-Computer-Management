using System.ComponentModel;
using Clm.Rr.Core;
using Microsoft.Extensions.Hosting;

namespace Clm.Rr.Agent;

internal sealed class PatronCoordinator : BackgroundService
{
    private const string ResetMessage =
        "Please wait while we reset this computer. Patron privacy and security is extremely important to us. "
        + "If this takes more than 45 seconds, please notify staff.";
    private readonly object gate = new();
    private readonly TimeProvider clock = TimeProvider.System;
    private PatronDashboardClient? dashboard;
    private ActiveSession? active;
    private Guid? unstarted;
    private bool ready;
    private bool busy;
    private string signInMode = "both";
    private PrintManager? printing;
    private bool windowsSignInFailed;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            PatronServiceAccess.AllowGuestVerification(GuestAccount.Find());
            var config = AgentConfig.Load();
            using var client = new PatronDashboardClient(config);
            dashboard = client;
            printing = new PrintManager(config, client);
            var pipe = new PatronPipes(this);
            using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            var tasks = new[]
            {
                GuardAsync(shutdown.Token), RecoverAsync(shutdown.Token),
                PollAsync(shutdown.Token), pipe.RunAsync(shutdown.Token),
                new WindowsLogonPipe(this).RunAsync(shutdown.Token)
            };
            try
            {
                var finished = await Task.WhenAny(tasks);
                await finished;
                if (!stoppingToken.IsCancellationRequested)
                {
                    throw new InvalidOperationException("A patron service worker exited unexpectedly.");
                }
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
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            AgentWorker.Log($"The patron service stopped unexpectedly: {ex}");
        }
    }

    internal static void SignOutGuests()
    {
        try
        {
            foreach (var session in GuestSessions.Find())
            {
                GuestSessions.LogOff(session);
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            AgentWorker.Log($"Could not sign out the guest while stopping: {ex.Message}");
        }
    }

    public async Task<PatronResponse> SignInAsync(string username, string passcode, int windowsSession,
        CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (!ready || busy || active is not null)
            {
                return new PatronResponse("unavailable", "This computer is not ready for sign-in. Please ask staff for help.", null);
            }

            ready = false;
            busy = true;
        }

        try
        {
            var mode = await dashboard!.SignInModeAsync(cancellationToken);
            lock (gate)
            {
                signInMode = mode;
            }

            var id = Guid.NewGuid();
            var reservation = await dashboard!.ReserveAsync(id, username, passcode, cancellationToken);
            if (reservation is null || reservation.SessionId != id || reservation.State != "reserved")
            {
                return new PatronResponse("login", "Sign-in was not accepted. Check your details or ask staff.", null,
                    SignInMode: mode);
            }

            lock (gate)
            {
                unstarted = id;
            }

            try
            {
                var directories = await dashboard.CleanupDirectoriesAsync(cancellationToken);
                GuestProfileCleanup.Begin(windowsSession, directories);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                or Win32Exception or System.Security.SecurityException or ArgumentException or HttpRequestException
                or System.Text.Json.JsonException or TaskCanceledException)
            {
                AgentWorker.Log($"Could not prepare guest profile cleanup: {ex.Message}");
                return new PatronResponse("unavailable",
                    "This computer could not prepare session cleanup. Please ask staff for help.", null);
            }

            var startedAt = clock.GetTimestamp();
            var grant = await dashboard.StartAsync(id, cancellationToken);
            if (grant is null || grant.SessionId != id || grant.State != "active"
                || grant.ExpiresAt is null || grant.DisconnectRequested)
            {
                return new PatronResponse("login", "The session could not be started. Please ask staff for help.", null);
            }

            var lease = PatronSessionLease.Create(id, grant.ServerTime, grant.ExpiresAt.Value,
                startedAt, clock);
            lock (gate)
            {
                active = new ActiveSession(lease, windowsSession, clock.GetTimestamp())
                {
                    SeenGuest = true
                };
                unstarted = null;
            }

            return new PatronResponse("active", null, lease.ServerExpiry,
                Math.Max(0, lease.Remaining().TotalSeconds));
        }
        finally
        {
            lock (gate)
            {
                busy = false;
            }
        }
    }

    public PatronResponse GuestRequest(int windowsSession, string action)
    {
        lock (gate)
        {
            if (active is not null && active.WindowsSession == windowsSession && active.EndRequested)
            {
                return new PatronResponse("ending", ResetMessage, null);
            }

            if (active is null || active.WindowsSession != windowsSession || active.EndRequested)
            {
                return ready && active is null
                    ? new PatronResponse("login", "Enter your sign-in details.", null, SignInMode: signInMode)
                    : new PatronResponse("unavailable", "This computer is not ready for sign-in. Please ask staff for help.",
                        null, SignInMode: signInMode);
            }

            if (action == "end")
            {
                active.EndRequested = true;
                return new PatronResponse("ending", ResetMessage, null);
            }

            if (action != "status")
            {
                return new PatronResponse("unavailable", "This request is not available.", null);
            }

            return new PatronResponse("active", null, active.Lease.ServerExpiry,
                Math.Max(0, active.Lease.Remaining().TotalSeconds));
        }
    }

    public GuestCredential? WindowsSignIn(bool includePassword)
    {
        lock (gate)
        {
            if (!ready || busy || active is not null || windowsSignInFailed
                || !GuestCredentialStore.IsConfigured || GuestSessions.Find().Length != 0
                || File.Exists(AgentConfig.CleanupStatePath))
            {
                return null;
            }

            return includePassword ? GuestCredentialStore.Load() : new GuestCredential("", "");
        }
    }

    public void WindowsSignInFailed(uint status, uint substatus)
    {
        lock (gate)
        {
            windowsSignInFailed = true;
            ready = false;
        }
        AgentWorker.Log($"Automatic Windows sign-in failed (status 0x{status:X8}, substatus 0x{substatus:X8}). "
            + "Use the administrator sign-in to review guest credentials and restart the service.");
    }

    public async Task<PatronResponse> PrintRequestAsync(int windowsSession, PatronRequest request, CancellationToken token)
    {
        ActiveSession? current;
        lock (gate)
        {
            current = active;
        }
        if (current is null || current.WindowsSession != windowsSession || current.EndRequested
            || current.Lease.MustEnd())
        {
            if (request.Action == "status")
            {
                var mode = await dashboard!.SignInModeAsync(token);
                lock (gate)
                {
                    signInMode = mode;
                }
            }

            return GuestRequest(windowsSession, request.Action);
        }
        try
        {
            if (request.Action is "print" or "cancel-print")
            {
                if (request.PrintJobId is null || request.PrintJobId == Guid.Empty
                    || (request.Action == "print" && request.PrintPriceCents is not (>= 1 and <= 10000)))
                {
                    throw new ArgumentException("Select a valid print job.");
                }
                await printing!.ConfirmAsync(current.Lease.SessionId, current.StartedUtc, request.PrintJobId.Value,
                    request.PrintPriceCents ?? 0, request.CountDuplexAsTwoPages ?? false,
                    request.Action == "cancel-print", token);
                return GuestRequest(windowsSession, "status") with
                {
                    Message = request.Action == "print" ? "Print submitted to the configured printer." : "Print cancelled."
                };
            }
            var pending = await printing!.PendingAsync(current.Lease.SessionId, current.StartedUtc, token);
            return GuestRequest(windowsSession, "status") with { Print = pending };
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException
            or UnauthorizedAccessException or System.Xml.XmlException or System.Text.Json.JsonException)
        {
            AgentWorker.Log($"Print request failed: {ex.Message}");
            return GuestRequest(windowsSession, "status") with { Message = ex.Message };
        }
    }

    public void AbortLogon(int windowsSession)
    {
        lock (gate)
        {
            if (active is not null && active.WindowsSession == windowsSession && !active.SeenGuest)
            {
                active.EndRequested = true;
            }
        }
    }

    private async Task GuardAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        var failures = 0;
        do
        {
            try
            {
                var sessions = GuestSessions.Find();
                ActiveSession? current;
                lock (gate)
                {
                    current = active;
                    if (current is not null)
                    {
                        if (sessions.Contains(current.WindowsSession))
                        {
                            current.SeenGuest = true;
                        }

                        if (current.Lease.MustEnd()
                            || sessions.Any(session => session != current.WindowsSession)
                            || (!current.SeenGuest
                                && clock.GetElapsedTime(current.GrantedAt) >= TimeSpan.FromMinutes(2))
                            || (current.SeenGuest && !sessions.Contains(current.WindowsSession)))
                        {
                            current.EndRequested = true;
                        }
                    }

                }

                lock (gate)
                {
                    if (current is not null && ReferenceEquals(active, current) && current.EndRequested)
                    {
                        unstarted = current.SeenGuest ? null : current.Lease.SessionId;
                        active = null;
                        ready = false;
                    }
                }

                failures = 0;
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
            {
                AgentWorker.Log($"Could not enforce the guest session: {ex.Message}");
                lock (gate)
                {
                    ready = false;
                    if (active is not null)
                    {
                        active.EndRequested = true;
                    }
                }

                if (++failures >= 3)
                {
                    throw new InvalidOperationException("The guest session could not be supervised.", ex);
                }
            }
        }
        while (await timer.WaitForNextTickAsync(cancellationToken));
    }

    private async Task RecoverAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        do
        {
            lock (gate)
            {
                if (ready || busy || active is not null || windowsSignInFailed)
                {
                    continue;
                }

                busy = true;
            }

            var recovered = false;
            try
            {
                await printing!.CleanupDocumentsAsync(cancellationToken);
                if (!GuestProfileCleanup.Complete(signOutGuests: true))
                {
                    continue;
                }

                var mode = await dashboard!.SignInModeAsync(cancellationToken);
                var session = await dashboard!.CurrentAsync(cancellationToken);
                if (session is not null)
                {
                    Guid? candidate;
                    lock (gate)
                    {
                        candidate = unstarted;
                    }

                    var cancelled = candidate == session.SessionId
                        && await dashboard.CancelUnstartedAsync(session.SessionId, cancellationToken);
                    if (!cancelled)
                    {
                        await dashboard.FinishAsync(session.SessionId, cancellationToken);
                    }
                }

                lock (gate)
                {
                    unstarted = null;
                    signInMode = mode;
                }

                recovered = true;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException
                or InvalidOperationException or Win32Exception or TaskCanceledException
                or UnauthorizedAccessException or System.Security.SecurityException
                or System.Text.Json.JsonException or ArgumentException or OverflowException
                or NotSupportedException or DllNotFoundException or EntryPointNotFoundException)
            {
                AgentWorker.Log($"Patron session recovery is waiting: {ex.Message}");
            }
            finally
            {
                lock (gate)
                {
                    ready = recovered;
                    busy = false;
                }
            }
        }
        while (await timer.WaitForNextTickAsync(cancellationToken));
    }

    private async Task PollAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        while (await timer.WaitForNextTickAsync(cancellationToken))
        {
            try
            {
                await PrintRecovery.CompleteSubmittedAsync(dashboard!, cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidOperationException
                or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                AgentWorker.Log($"Print billing recovery is waiting: {ex.Message}");
            }

            try
            {
                var mode = await dashboard!.SignInModeAsync(cancellationToken);
                lock (gate)
                {
                    signInMode = mode;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException
                or InvalidOperationException or TaskCanceledException)
            {
                AgentWorker.Log($"Patron sign-in settings update failed: {ex.Message}");
            }

            ActiveSession? current;
            lock (gate)
            {
                current = active;
            }

            if (current is null)
            {
                continue;
            }

            try
            {
                var startedAt = clock.GetTimestamp();
                var status = await dashboard!.StatusAsync(current.Lease.SessionId, cancellationToken);
                lock (gate)
                {
                    if (!ReferenceEquals(current, active))
                    {
                        continue;
                    }

                    if (status is null || status.SessionId != current.Lease.SessionId
                        || status.State != "active" || status.ExpiresAt is null || status.DisconnectRequested)
                    {
                        current.EndRequested = true;
                    }
                    else if (status.ExpiresAt.Value > current.Lease.ServerExpiry)
                    {
                        current.Lease.ApplyExtension(status.SessionId, status.ServerTime,
                            status.ExpiresAt.Value, startedAt);
                    }
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException
                or InvalidOperationException or TaskCanceledException)
            {
                AgentWorker.Log($"Patron session update failed: {ex.Message}");
            }
        }
    }

    private sealed class ActiveSession(PatronSessionLease lease, int windowsSession, long grantedAt)
    {
        public PatronSessionLease Lease { get; } = lease;
        public int WindowsSession { get; } = windowsSession;
        public long GrantedAt { get; } = grantedAt;
        public DateTime StartedUtc { get; } = DateTime.UtcNow;
        public bool SeenGuest { get; set; }
        public bool EndRequested { get; set; }
    }
}
