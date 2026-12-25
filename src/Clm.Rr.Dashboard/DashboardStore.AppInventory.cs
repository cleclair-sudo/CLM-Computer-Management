using Clm.Rr.Core;

namespace Clm.Rr.Dashboard;

public sealed partial class DashboardStore
{
    public void SetAppInventory(Guid workstationId, InventoryApp[]? apps)
    {
        if (!AreInventoryAppsValid(apps))
        {
            throw new ArgumentException("The workstation app inventory is invalid or too large.");
        }

        lock (gate)
        {
            if (!data.Workstations.Any(item => item.Id == workstationId))
            {
                throw new InvalidOperationException("The workstation no longer exists.");
            }

            var report = new WorkstationAppInventory(workstationId, DateTimeOffset.UtcNow,
                (InventoryApp[])apps!.Clone());
            var inventories = (data.AppInventories ?? []).Where(item => item.WorkstationId != workstationId)
                .Append(report).ToArray();
            Commit(data with { AppInventories = inventories });
        }
    }

    public void SetAppBlocklist(string[]? paths)
    {
        paths ??= [];
        if (!AreBlockedPathsValid(paths))
        {
            throw new ArgumentException("Select no more than 100 valid app paths.");
        }

        lock (gate)
        {
            var known = (data.AppInventories ?? []).SelectMany(item => item.Apps)
                .Select(item => item.Path).Concat(data.AppBlocklist ?? [])
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (paths.Any(path => !known.Contains(path)))
            {
                throw new ArgumentException("Select only applications reported by a workstation.");
            }

            var rules = new List<BlockedApp>();
            foreach (var path in paths)
            {
                var previous = (data.BlockedApps ?? []).FirstOrDefault(item =>
                    string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
                if (previous is not null)
                {
                    rules.Add(previous);
                    continue;
                }

                var identities = (data.AppInventories ?? []).SelectMany(item => item.Apps)
                    .Where(item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase))
                    .Select(item => item.Identity).Distinct().ToArray();
                if (identities.Length != 1 || identities[0] is null)
                {
                    throw new ArgumentException($"A single app identity is required for {path}. Wait for updated workstation reports or resolve differing versions.");
                }

                rules.Add(new BlockedApp(path, identities[0]!));
            }

            Commit(data with { AppBlocklist = (string[])paths.Clone(), BlockedApps = rules.ToArray() });
        }
    }

    public AppBlocklistSettings GetAppBlocklist()
    {
        lock (gate)
        {
            if (data.BlockedApps is null && (data.AppBlocklist?.Length ?? 0) > 0)
            {
                throw new InvalidOperationException("The saved draft must be reviewed and saved again with app identities.");
            }

            return new AppBlocklistSettings((BlockedApp[])(data.BlockedApps ?? []).Clone());
        }
    }

    private static void ValidateAppSettings(DashboardData value)
    {
        var inventories = value.AppInventories ?? [];
        if (inventories.Any(item => item is null || item.WorkstationId == Guid.Empty
                || !value.Workstations.Any(workstation => workstation.Id == item.WorkstationId)
                || item.ReportedAt == default || !AreInventoryAppsValid(item.Apps))
            || inventories.Select(item => item.WorkstationId).Distinct().Count() != inventories.Length
            || !AreBlockedPathsValid(value.AppBlocklist ?? [])
            || (value.BlockedApps is not null
                && (value.BlockedApps.Length != (value.AppBlocklist?.Length ?? 0)
                    || value.BlockedApps.Any(item => item is null || !AppInventoryRules.IsValidPath(item.Path)
                        || item.Identity is null || !AppInventoryRules.IsValidIdentity(item.Identity))
                    || !value.BlockedApps.Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase)
                        .SetEquals(value.AppBlocklist ?? []))))
        {
            throw new InvalidDataException("The dashboard data file contains invalid app inventory settings.");
        }
    }

    private static bool AreInventoryAppsValid(InventoryApp[]? apps)
    {
        return apps is not null && apps.Length <= AppInventoryRules.MaxApps
            && apps.All(AppInventoryRules.IsValid)
            && apps.Select(item => item.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() == apps.Length;
    }

    private static bool AreBlockedPathsValid(string[] paths)
    {
        return paths.Length <= AppInventoryRules.MaxBlockedApps
            && paths.All(AppInventoryRules.IsValidPath)
            && paths.Distinct(StringComparer.OrdinalIgnoreCase).Count() == paths.Length;
    }
}
