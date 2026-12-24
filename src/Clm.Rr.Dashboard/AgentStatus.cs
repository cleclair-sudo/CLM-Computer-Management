using System.Collections.Concurrent;

namespace Clm.Rr.Dashboard;

public sealed class AgentStatus
{
    private readonly ConcurrentDictionary<Guid, (string KeyHash, DateTimeOffset Time)> lastSeen = new();

    public void Seen(Guid workstationId, string keyHash)
    {
        lastSeen[workstationId] = (keyHash, DateTimeOffset.UtcNow);
    }

    public void Clear(Guid workstationId)
    {
        lastSeen.TryRemove(workstationId, out _);
    }

    public bool IsOnline(Guid workstationId, string? keyHash)
    {
        return lastSeen.TryGetValue(workstationId, out var seen)
            && seen.KeyHash == keyHash
            && DateTimeOffset.UtcNow - seen.Time < TimeSpan.FromMinutes(1);
    }
}
