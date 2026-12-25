namespace Clm.Rr.Core;

public sealed record AppIdentity(string Kind, string? Publisher, string? Product, string? Binary,
    string? Hash, string? SourceName, long? SourceLength);

public sealed record InventoryApp(string Name, string Path, AppIdentity? Identity = null);

public sealed record AppInventoryRequest(InventoryApp[] Apps);

public sealed record BlockedApp(string Path, AppIdentity Identity);

public sealed record AppBlocklistSettings(BlockedApp[] Apps);

public static class AppInventoryRules
{
    public const int MaxApps = 512;
    public const int MaxBlockedApps = 100;

    public static bool IsValid(InventoryApp? app)
    {
        return app is not null
            && !string.IsNullOrWhiteSpace(app.Name) && app.Name.Length <= 128
            && !app.Name.Any(char.IsControl)
            && IsValidPath(app.Path)
            && (app.Identity is null || IsValidIdentity(app.Identity));
    }

    public static bool IsValidIdentity(AppIdentity identity)
    {
        if (identity.Kind == "publisher")
        {
            return IsIdentityText(identity.Publisher) && IsIdentityText(identity.Product)
                && IsIdentityText(identity.Binary) && identity.Hash is null
                && identity.SourceName is null && identity.SourceLength is null;
        }

        return identity.Kind == "hash"
            && identity.Publisher is null && identity.Product is null && identity.Binary is null
            && identity.Hash is { Length: 66 } hash && hash.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && hash.AsSpan(2).ToString().All(Uri.IsHexDigit)
            && IsIdentityText(identity.SourceName) && identity.SourceLength is > 0;
    }

    public static bool IsValidBlocklist(BlockedApp[]? apps)
    {
        return apps is not null && apps.Length <= MaxBlockedApps
            && apps.All(item => item is not null && IsValidPath(item.Path)
                && item.Identity is not null && IsValidIdentity(item.Identity))
            && apps.Select(item => item.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() == apps.Length;
    }

    private static bool IsIdentityText(string? value)
    {
        return !string.IsNullOrWhiteSpace(value) && value.Length <= 512
            && !value.Any(ch => char.IsControl(ch) || ch is '*' or '?');
    }

    public static bool IsValidPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length is < 7 or > 260
            || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\'
            || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var rest = path[3..];
        return !rest.Any(ch => char.IsControl(ch) || ch is '/' or ':' or '*' or '?' or '"' or '<' or '>' or '|')
            && rest.Split('\\').All(part => part.Length > 0 && part is not ("." or ".."));
    }
}
