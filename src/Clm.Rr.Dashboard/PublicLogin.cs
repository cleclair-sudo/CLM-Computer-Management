namespace Clm.Rr.Dashboard;

public sealed record PublicLogin(
    Guid Id,
    string Username,
    string PasscodeHash,
    long PrintCreditCents,
    bool Enabled);

public sealed record PrintCreditEntry(
    Guid Id,
    Guid LoginId,
    DateTimeOffset Time,
    string Action,
    long AmountCents);
