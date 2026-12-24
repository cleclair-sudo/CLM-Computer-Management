namespace Clm.Rr.Core;

public sealed record PatronReservationRequest(Guid RequestId, string? Username, string? Passcode);

public sealed record PatronSignInSettings(string SignInMode);

public sealed record PatronSessionRequest(Guid SessionId);

public sealed record PatronSessionResult(
    Guid SessionId,
    string State,
    DateTimeOffset ServerTime,
    DateTimeOffset? ExpiresAt,
    bool DisconnectRequested);
