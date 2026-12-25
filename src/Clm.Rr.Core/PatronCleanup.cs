namespace Clm.Rr.Core;

public sealed record PatronCleanupSettings(string[] Directories);

public static class PatronCleanup
{
    public static string[] DefaultDirectories() =>
    [
        "Desktop", "Documents", "Downloads", "Pictures", "Music", "Videos",
        @"AppData\Local\Google\Chrome\User Data",
        @"AppData\Local\Microsoft\Edge\User Data",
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
