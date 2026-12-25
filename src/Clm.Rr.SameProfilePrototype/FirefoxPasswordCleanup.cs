using Microsoft.Win32.SafeHandles;

namespace Clm.Rr.SameProfilePrototype;

internal static class FirefoxPasswordCleanup
{
    private static readonly string[] Roaming = ["AppData", "Roaming", "Mozilla", "Firefox"];
    private static readonly string[] Packages = ["AppData", "Local", "Packages"];
    private static readonly string[] StoreSuffix = ["LocalCache", "Roaming", "Mozilla", "Firefox"];

    public static void Run(SafeFileHandle profile, bool delete, bool requireEmpty = false)
    {
        using (var firefox = HandleCleaner.OpenDirectory(profile, Roaming))
        {
            if (firefox is not null)
            {
                CleanProfiles(firefox, delete, requireEmpty);
            }
        }

        using var packages = HandleCleaner.OpenDirectory(profile, Packages);
        if (packages is null)
        {
            return;
        }

        foreach (var name in HandleCleaner.DirectoryNames(packages,
            name => name.StartsWith("Mozilla.Firefox", StringComparison.OrdinalIgnoreCase)))
        {
            using var firefox = HandleCleaner.OpenDirectory(packages, [name, .. StoreSuffix]);
            if (firefox is not null)
            {
                CleanProfiles(firefox, delete, requireEmpty);
            }
        }
    }

    private static void CleanProfiles(SafeFileHandle firefox, bool delete, bool requireEmpty)
    {
        var profiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ReadProfiles(HandleCleaner.ReadText(firefox, "profiles.ini"), profiles);
        ReadInstalls(HandleCleaner.ReadText(firefox, "installs.ini"), profiles);
        using (var defaultProfiles = HandleCleaner.OpenDirectory(firefox, ["Profiles"]))
        {
            if (defaultProfiles is not null)
            {
                foreach (var name in HandleCleaner.DirectoryNames(defaultProfiles, _ => true))
                {
                    profiles.Add($@"Profiles\{name}");
                }
            }
        }

        if (profiles.Count > 500)
        {
            throw new InvalidOperationException("There are too many Firefox profiles to clean safely.");
        }

        foreach (var path in profiles)
        {
            using var directory = HandleCleaner.OpenDirectory(firefox, path.Split('\\'));
            if (directory is not null)
            {
                HandleCleaner.FirefoxPasswordFiles(directory, delete, requireEmpty);
            }
        }
    }

    private static void ReadProfiles(string? text, HashSet<string> profiles)
    {
        foreach (var section in ParseSections(text))
        {
            if (IsProfileSection(section.Key))
            {
                if (!section.Value.TryGetValue("IsRelative", out var relative) || relative != "1"
                    || !section.Value.TryGetValue("Path", out var path))
                {
                    throw new InvalidOperationException("A Firefox profile uses an unsupported location. Ask staff to review it.");
                }
                profiles.Add(ValidatePath(path));
            }
            else if (section.Key.StartsWith("Install", StringComparison.OrdinalIgnoreCase)
                && section.Value.TryGetValue("Default", out var path))
            {
                profiles.Add(ValidatePath(path));
            }
        }
    }

    private static void ReadInstalls(string? text, HashSet<string> profiles)
    {
        foreach (var section in ParseSections(text))
        {
            if (section.Value.TryGetValue("Default", out var path))
            {
                profiles.Add(ValidatePath(path));
            }
        }
    }

    private static bool IsProfileSection(string name)
    {
        const string prefix = "Profile";
        return name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && name.Length > prefix.Length && name[prefix.Length..].All(char.IsAsciiDigit);
    }

    private static string ValidatePath(string path)
    {
        var normalized = path.Replace('/', '\\');
        var parts = normalized.Split('\\');
        if (Path.IsPathRooted(normalized) || parts.Any(part => string.IsNullOrWhiteSpace(part)
            || part is "." or ".." || part.EndsWith(' ') || part.EndsWith('.')
            || part.IndexOfAny([':', '\0']) >= 0))
        {
            throw new InvalidOperationException("A Firefox profile uses an unsupported location. Ask staff to review it.");
        }
        return normalized;
    }

    private static Dictionary<string, Dictionary<string, string>> ParseSections(string? text)
    {
        var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string>? current = null;
        if (text is null)
        {
            return sections;
        }

        foreach (var line in text.Split('\n'))
        {
            var value = line.Trim();
            if (value.Length == 0 || value[0] is ';' or '#')
            {
                continue;
            }
            if (value.StartsWith('[') && value.EndsWith(']'))
            {
                var name = value[1..^1];
                current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (name.Length == 0 || !sections.TryAdd(name, current))
                {
                    throw new InvalidOperationException("The Firefox profile list is invalid.");
                }
                continue;
            }

            var separator = value.IndexOf('=');
            if (current is null || separator <= 0
                || !current.TryAdd(value[..separator].Trim(), value[(separator + 1)..].Trim()))
            {
                throw new InvalidOperationException("The Firefox profile list is invalid.");
            }
        }
        return sections;
    }
}
