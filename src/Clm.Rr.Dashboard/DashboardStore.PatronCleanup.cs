using Clm.Rr.Core;

namespace Clm.Rr.Dashboard;

public sealed partial class DashboardStore
{
    public PatronCleanupSettings GetPatronCleanup()
    {
        lock (gate)
        {
            var directories = data.PatronCleanupDirectories ?? PatronCleanup.DefaultDirectories();
            var browsers = data.PatronBrowsers ?? new PatronBrowserSettings(false, false);
            var baseline = data.PatronAppBaseline ?? new PatronAppBaselineSettings();
            PatronCleanup.Validate(directories);
            PatronCleanup.ValidateBrowserProfiles(directories, browsers);
            PatronCleanup.ValidateAppBaseline(directories, baseline);
            return new PatronCleanupSettings((string[])directories.Clone(), browsers, baseline, 1);
        }
    }

    public void SetPatronCleanup(string[] directories)
    {
        PatronCleanup.Validate(directories);
        lock (gate)
        {
            PatronCleanup.ValidateBrowserProfiles(directories, data.PatronBrowsers ?? new PatronBrowserSettings(false, false));
            PatronCleanup.ValidateAppBaseline(directories, data.PatronAppBaseline ?? new PatronAppBaselineSettings());
            Commit(data with { PatronCleanupDirectories = (string[])directories.Clone() });
        }
    }

    public void SetPatronBrowsers(PatronBrowserSettings browsers)
    {
        lock (gate)
        {
            var directories = data.PatronCleanupDirectories ?? PatronCleanup.DefaultDirectories();
            directories = directories.Where(path =>
                !(browsers.Chrome && path.Equals(PatronCleanup.ChromeProfile, StringComparison.OrdinalIgnoreCase))
                && !(browsers.Edge && path.Equals(PatronCleanup.EdgeProfile, StringComparison.OrdinalIgnoreCase)))
                .ToArray();
            PatronCleanup.Validate(directories);
            PatronCleanup.ValidateBrowserProfiles(directories, browsers);
            PatronCleanup.ValidateAppBaseline(directories, data.PatronAppBaseline ?? new PatronAppBaselineSettings());
            Commit(data with { PatronCleanupDirectories = directories, PatronBrowsers = browsers });
        }
    }

    public void SetPatronAppBaseline(PatronAppBaselineSettings baseline)
    {
        lock (gate)
        {
            var directories = data.PatronCleanupDirectories ?? PatronCleanup.DefaultDirectories();
            PatronCleanup.ValidateAppBaseline(directories, baseline);
            Commit(data with { PatronAppBaseline = baseline });
        }
    }
}
