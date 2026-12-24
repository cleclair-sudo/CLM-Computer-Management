namespace Clm.Rr.Agent;

internal sealed class PatronSessionLease
{
    private readonly TimeProvider clock;
    private long observedAt;
    private DateTimeOffset wallObservedAt;
    private TimeSpan remainingAtObservation;
    private DateTimeOffset serverExpiry;
    private bool disconnectRequested;

    private PatronSessionLease(Guid sessionId, TimeProvider clock, long observedAt,
        TimeSpan remaining, DateTimeOffset serverExpiry)
    {
        SessionId = sessionId;
        this.clock = clock;
        this.observedAt = observedAt;
        wallObservedAt = clock.GetUtcNow();
        remainingAtObservation = remaining;
        this.serverExpiry = serverExpiry;
    }

    public Guid SessionId { get; }
    public DateTimeOffset ServerExpiry => serverExpiry;

    public static PatronSessionLease Create(Guid sessionId, DateTimeOffset serverNow,
        DateTimeOffset expiresAt, long requestStartedAt, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        if (sessionId == Guid.Empty || expiresAt <= serverNow)
        {
            throw new ArgumentException("The session grant is invalid.");
        }

        var observedAt = clock.GetTimestamp();
        var elapsed = clock.GetElapsedTime(requestStartedAt, observedAt);
        if (elapsed < TimeSpan.Zero)
        {
            throw new InvalidOperationException("The session clock moved backwards.");
        }

        var remaining = expiresAt - serverNow - elapsed;
        if (remaining <= TimeSpan.Zero)
        {
            throw new InvalidOperationException("The session grant has expired.");
        }

        return new PatronSessionLease(sessionId, clock, observedAt, remaining, expiresAt);
    }

    public bool MustEnd()
    {
        return disconnectRequested || Remaining() <= TimeSpan.Zero;
    }

    public void RequestDisconnect()
    {
        disconnectRequested = true;
    }

    public void ApplyExtension(Guid sessionId, DateTimeOffset serverNow, DateTimeOffset expiresAt,
        long requestStartedAt)
    {
        var now = clock.GetTimestamp();
        var remaining = RemainingAt(now);
        if (sessionId != SessionId || disconnectRequested || remaining <= TimeSpan.Zero
            || expiresAt <= serverExpiry || expiresAt <= serverNow)
        {
            throw new InvalidOperationException("The extension is no longer valid.");
        }

        var elapsed = clock.GetElapsedTime(requestStartedAt, now);
        if (elapsed < TimeSpan.Zero)
        {
            throw new InvalidOperationException("The session clock moved backwards.");
        }

        var reportedRemaining = expiresAt - serverNow - elapsed;
        var maximumRemaining = remaining + (expiresAt - serverExpiry);
        if (reportedRemaining <= TimeSpan.Zero)
        {
            throw new InvalidOperationException("The extension has expired.");
        }

        remainingAtObservation = reportedRemaining < maximumRemaining ? reportedRemaining : maximumRemaining;
        observedAt = now;
        wallObservedAt = clock.GetUtcNow();
        serverExpiry = expiresAt;
    }

    public TimeSpan Remaining()
    {
        return RemainingAt(clock.GetTimestamp());
    }

    private TimeSpan RemainingAt(long now)
    {
        var elapsed = clock.GetElapsedTime(observedAt, now);
        if (elapsed < TimeSpan.Zero)
        {
            throw new InvalidOperationException("The session clock moved backwards.");
        }

        var wallElapsed = clock.GetUtcNow() - wallObservedAt;
        return remainingAtObservation - (wallElapsed > elapsed ? wallElapsed : elapsed);
    }
}
