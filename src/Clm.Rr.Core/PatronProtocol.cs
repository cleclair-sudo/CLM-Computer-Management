namespace Clm.Rr.Core;

public static class PatronProtocol
{
    public const string PipeName = "CLMRR.Patron.v1";
    public const int MaxMessageBytes = 8192;
}

public sealed record PatronRequest(Guid RequestId, string Action, string? Username, string? Passcode,
    Guid? PrintJobId = null, int? PrintPriceCents = null, bool? CountDuplexAsTwoPages = null);

public sealed record PatronResponse(string State, string? Message, DateTimeOffset? ExpiresAt,
    double? RemainingSeconds = null, string? SignInMode = null, PendingPrint? Print = null,
    PatronAppBaselineSettings? AppBaseline = null);
