namespace Clm.Rr.Core;

public sealed record PrintBillingRequest(Guid JobId, Guid SessionId, int Pages, int PriceCents = 0,
    bool Duplex = false, bool? CountDuplexAsTwoPages = null);

public sealed record PrintQuote(Guid JobId, int Pages, int PriceCents, long BalanceCents,
    long CostCents, long BalanceAfterCents, bool Charged = false, bool Reserved = false,
    int SourcePages = 0, bool Duplex = false, bool CountDuplexAsTwoPages = false);

public sealed record PendingPrint(Guid JobId, string Document, string Printer, PrintQuote Quote);
