using Clm.Rr.Core;

namespace Clm.Rr.Dashboard;

public sealed partial class DashboardStore
{
    public PatronCleanupSettings GetPatronCleanup()
    {
        lock (gate)
        {
            var directories = data.PatronCleanupDirectories ?? PatronCleanup.DefaultDirectories();
            PatronCleanup.Validate(directories);
            return new PatronCleanupSettings((string[])directories.Clone());
        }
    }

    public void SetPatronCleanup(string[] directories)
    {
        PatronCleanup.Validate(directories);
        lock (gate)
        {
            Commit(data with { PatronCleanupDirectories = (string[])directories.Clone() });
        }
    }
}
