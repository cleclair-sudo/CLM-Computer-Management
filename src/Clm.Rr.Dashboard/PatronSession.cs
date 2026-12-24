namespace Clm.Rr.Dashboard;

public enum PatronSessionStatus
{
    Reserved,
    Active,
    Ended,
    Cancelled
}

public sealed record PatronSession(
    Guid Id,
    Guid WorkstationId,
    Guid LoginId,
    DateTimeOffset ReservedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? EndedAt,
    PatronSessionStatus Status,
    bool DisconnectRequested = false);

public sealed record PatronLoginLock(
    Guid LoginId,
    int FailedAttempts,
    DateTimeOffset? LockedUntil);

public sealed record PatronWorkstationLock(
    Guid WorkstationId,
    int FailedAttempts,
    DateTimeOffset? LockedUntil);

public sealed record PatronExtension(
    Guid Id,
    Guid SessionId,
    DateTimeOffset GrantedAt,
    int Minutes,
    DateTimeOffset NewExpiry);

public sealed record PendingPatronExtension(
    Guid Id,
    Guid SessionId,
    int Minutes,
    DateTimeOffset RequestedAt);
