namespace Clm.Rr.Dashboard;

public sealed record PublicLogin(
    Guid Id,
    string Username,
    string? PasscodeHash,
    long PrintCreditCents,
    bool Enabled,
    DateOnly? CreditResetForUse = null,
    bool Deleted = false,
    string? PasscodeIndex = null);

public sealed record PrintCreditEntry(
    Guid Id,
    Guid LoginId,
    DateTimeOffset Time,
    string Action,
    long AmountCents);
