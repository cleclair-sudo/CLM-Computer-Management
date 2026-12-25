using System.Text.Json;

namespace Clm.Rr.Agent;

internal sealed record LockdownStatus(bool Configured, bool Requested, string State, string Detail,
    DateTimeOffset UpdatedAt);

internal static class LockdownState
{
    private static readonly string Pathname = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "CLM-RR-Agent", "lockdown.json");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static LockdownStatus Read()
    {
        return WithLock(ReadLocked);
    }

    public static void Request(bool enabled)
    {
        WithLock(() =>
        {
            WriteLocked(new LockdownStatus(true, enabled, "pending",
                "Waiting for the agent to apply the requested setting.", DateTimeOffset.UtcNow));
            return true;
        });
    }

    public static void Report(bool requested, string state, string detail)
    {
        WithLock(() =>
        {
            var current = ReadLocked();
            if (current.Configured && current.Requested == requested)
            {
                WriteLocked(new LockdownStatus(true, requested, state, detail, DateTimeOffset.UtcNow));
            }

            return true;
        });
    }

    private static LockdownStatus ReadLocked()
    {
        if (!File.Exists(Pathname))
        {
            return new LockdownStatus(false, false, "not configured",
                "App blocking has not been enabled.", DateTimeOffset.UtcNow);
        }

        return JsonSerializer.Deserialize<LockdownStatus>(File.ReadAllText(Pathname), Json)
            ?? throw new InvalidDataException("The lockdown state is empty.");
    }

    private static void WriteLocked(LockdownStatus state)
    {
        var directory = Path.GetDirectoryName(Pathname)
            ?? throw new InvalidOperationException("The agent data directory is unavailable.");
        if (!Directory.Exists(directory)
            || (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException("The agent data directory is unavailable or invalid.");
        }

        var temp = Path.Combine(directory, $".lockdown-{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(state, Json));
            File.Move(temp, Pathname, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    private static T WithLock<T>(Func<T> action)
    {
        using var mutex = new Mutex(false, @"Global\CLMRRLockdownState");
        var acquired = false;
        try
        {
            try
            {
                acquired = mutex.WaitOne(TimeSpan.FromSeconds(5));
            }
            catch (AbandonedMutexException)
            {
                acquired = true;
            }

            if (!acquired)
            {
                throw new InvalidOperationException("Another lockdown operation is updating the state.");
            }

            return action();
        }
        finally
        {
            if (acquired)
            {
                mutex.ReleaseMutex();
            }
        }
    }
}
