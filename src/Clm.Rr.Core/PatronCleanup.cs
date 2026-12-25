namespace Clm.Rr.Core;

public sealed record PatronBrowserSettings(bool Chrome, bool Edge, bool Configured = false);

public sealed record PatronAppBaselineSettings(
    bool Configured = false,
    bool Firefox = false,
    bool FirefoxHistory = true,
    bool FirefoxCookies = true,
    bool FirefoxCache = true,
    bool FirefoxFormData = true,
    bool OfficeSkipStart = false,
    int? WordRecent = null,
    int? ExcelRecent = null,
    int? PowerPointRecent = null,
    int? ReaderRecent = null,
    int? LibreOfficeRecent = null);

public sealed record PatronCleanupSettings(
    string[] Directories,
    PatronBrowserSettings? Browsers = null,
    PatronAppBaselineSettings? AppBaseline = null,
    int FirefoxPasswordCleanupVersion = 0);

public static class PatronCleanup
{
    public const string ChromeProfile = @"AppData\Local\Google\Chrome\User Data";
    public const string EdgeProfile = @"AppData\Local\Microsoft\Edge\User Data";
    public const string FirefoxProfile = @"AppData\Roaming\Mozilla\Firefox";
    private const string PackagesPath = @"AppData\Local\Packages";

    public static string[] DefaultDirectories() =>
    [
        "Desktop", "Documents", "Downloads", "Pictures", "Music", "Videos",
        ChromeProfile,
        EdgeProfile,
        @"AppData\Local\Microsoft\Office\UnsavedFiles",
        @"AppData\Roaming\Microsoft\Windows\Recent"
    ];

    public static void Validate(string[]? directories)
    {
        if (directories is null || directories.Length is < 1 or > 50)
        {
            throw new ArgumentException("Enter between 1 and 50 cleanup directories.");
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in directories)
        {
            if (string.IsNullOrWhiteSpace(path) || path.Length > 220)
            {
                throw new ArgumentException("Enter valid paths relative to the guest profile.");
            }

            var parts = path.Split('\\');
            if (parts.Any(InvalidComponent)
                || (parts[0].Equals("AppData", StringComparison.OrdinalIgnoreCase)
                    && (parts.Length < 3 || !(parts[1].Equals("Local", StringComparison.OrdinalIgnoreCase)
                        || parts[1].Equals("Roaming", StringComparison.OrdinalIgnoreCase)))))
            {
                throw new ArgumentException($"Invalid cleanup directory: {path}");
            }

            if (!seen.Add(path))
            {
                throw new ArgumentException($"Duplicate cleanup directory: {path}");
            }
        }

        foreach (var path in seen)
        {
            if (seen.Any(other => !path.Equals(other, StringComparison.OrdinalIgnoreCase)
                && path.StartsWith(other + "\\", StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException($"Cleanup directories cannot overlap: {path}");
            }
        }
    }

    public static void ValidateBrowserProfiles(string[] directories, PatronBrowserSettings browsers)
    {
        if (!browsers.Configured && (browsers.Chrome || browsers.Edge))
        {
            throw new ArgumentException("Browser settings are incomplete.");
        }

        foreach (var path in directories)
        {
            if ((browsers.Chrome && Overlaps(path, ChromeProfile))
                || (browsers.Edge && Overlaps(path, EdgeProfile)))
            {
                throw new ArgumentException(
                    $"The cleanup directory {path} overlaps a preserved browser profile. Remove it before enabling browser preservation.");
            }
        }
    }

    public static void ValidateAppBaseline(string[] directories, PatronAppBaselineSettings settings)
    {
        if (!settings.Configured && (settings.Firefox || settings.OfficeSkipStart
            || settings.WordRecent is not null || settings.ExcelRecent is not null
            || settings.PowerPointRecent is not null || settings.ReaderRecent is not null
            || settings.LibreOfficeRecent is not null))
        {
            throw new ArgumentException("Application baseline settings are incomplete.");
        }

        if (settings.WordRecent is < 0 or > 50 || settings.ExcelRecent is < 0 or > 50
            || settings.PowerPointRecent is < 0 or > 50 || settings.ReaderRecent is < 0 or > 100
            || settings.LibreOfficeRecent is < 0 or > 100)
        {
            throw new ArgumentException("Enter recent-file limits between 0 and the stated maximum.");
        }

        if (settings.Firefox && directories.Any(path => Overlaps(path, FirefoxProfile) || OverlapsFirefoxStore(path)))
        {
            throw new ArgumentException("The Firefox profile overlaps a cleanup directory. Remove that path before enabling its baseline.");
        }
    }

    private static bool OverlapsFirefoxStore(string path)
    {
        if (PackagesPath.Equals(path, StringComparison.OrdinalIgnoreCase)
            || PackagesPath.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var prefix = PackagesPath + "\\";
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var package = path[prefix.Length..].Split('\\')[0];
        if (!package.StartsWith("Mozilla.Firefox", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        var firefox = prefix + package + @"\LocalCache\Roaming\Mozilla\Firefox";
        return Overlaps(path, firefox);
    }

    private static bool Overlaps(string path, string profile)
    {
        return path.Equals(profile, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(profile + "\\", StringComparison.OrdinalIgnoreCase)
            || profile.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private static bool InvalidComponent(string part)
    {
        if (part.Length == 0 || part is "." or ".." || part.EndsWith(' ') || part.EndsWith('.')
            || part.Any(ch => ch < 32 || "<>:\"/|?*%".Contains(ch)))
        {
            return true;
        }

        var name = part.Split('.')[0];
        return name.Equals("CON", StringComparison.OrdinalIgnoreCase)
            || name.Equals("PRN", StringComparison.OrdinalIgnoreCase)
            || name.Equals("AUX", StringComparison.OrdinalIgnoreCase)
            || name.Equals("NUL", StringComparison.OrdinalIgnoreCase)
            || (name.Length == 4 && (name.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
                && name[3] is >= '1' and <= '9');
    }
}
