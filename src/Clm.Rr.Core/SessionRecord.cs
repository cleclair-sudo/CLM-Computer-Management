namespace Clm.Rr.Core;

public sealed class SessionRecord
{
    public SessionRecord(Guid id, string workstation, DateTimeOffset startedAt)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("A session ID is required.", nameof(id));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(workstation);

        Id = id;
        Workstation = workstation;
        StartedAt = startedAt;
    }

    public Guid Id { get; }
    public string Workstation { get; }
    public DateTimeOffset StartedAt { get; }
    public DateTimeOffset? EndedAt { get; private set; }
    public int PrintedPages { get; private set; }
    public long PrintChargeCents => checked((long)PrintedPages * PrintPriceCents);

    public const int PrintPriceCents = 30;

    public void SetPrintedPages(int pages)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pages);
        PrintedPages = pages;
    }

    public void End(DateTimeOffset endedAt)
    {
        if (EndedAt is not null)
        {
            throw new InvalidOperationException("The session has already ended.");
        }

        if (endedAt < StartedAt)
        {
            throw new ArgumentOutOfRangeException(nameof(endedAt), "The session cannot end before it starts.");
        }

        EndedAt = endedAt;
    }
}
