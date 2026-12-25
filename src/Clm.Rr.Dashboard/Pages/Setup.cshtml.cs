using System.Globalization;
using System.Text;
using Clm.Rr.Core;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.VisualBasic.FileIO;

namespace Clm.Rr.Dashboard.Pages;

[RequestSizeLimit(512 * 1024)]
public sealed class SetupModel(DashboardStore store) : PageModel
{
    public OpeningHours? Hours { get; private set; }

    public WeeklyHours[] Weekly { get; private set; } = [];
    public int DefaultSessionMinutes { get; private set; }
    public long DefaultPrintCreditCents { get; private set; }
    public int PrintPriceCents { get; private set; }
    public bool CountDuplexAsTwoPages { get; private set; }
    public PublicLogin[] PublicLogins { get; private set; } = [];
    public DashboardPreferences Preferences { get; private set; } = null!;
    public string PatronSignInMode { get; private set; } = "both";
    public string[] CleanupDirectories { get; private set; } = [];
    public PatronBrowserSettings BrowserSettings { get; private set; } = new(false, false);
    public PatronAppBaselineSettings AppBaseline { get; private set; } = new();
    public AppOption[] AppOptions { get; private set; } = [];
    public HashSet<Guid> DuplicatePasscodes { get; private set; } = [];
    [BindProperty(SupportsGet = true)]
    public string? Search { get; set; }

    public void OnGet()
    {
        var data = store.GetSnapshot();
        Hours = data.Hours;
        DefaultSessionMinutes = data.DefaultSessionMinutes ?? 60;
        DefaultPrintCreditCents = data.DefaultPrintCreditCents ?? 0;
        PrintPriceCents = data.PrintPriceCents;
        CountDuplexAsTwoPages = data.CountDuplexAsTwoPages;
        PublicLogins = (data.PublicLogins ?? []).Where(item => !item.Deleted
            && (string.IsNullOrWhiteSpace(Search)
                || item.Username.Contains(Search.Trim(), StringComparison.OrdinalIgnoreCase))).ToArray();
        DuplicatePasscodes = (data.PublicLogins ?? []).Where(item => !item.Deleted && item.PasscodeIndex is not null)
            .GroupBy(item => item.PasscodeIndex, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .SelectMany(group => group.Select(item => item.Id)).ToHashSet();
        Preferences = store.GetPreferences();
        PatronSignInMode = store.GetPatronSignInMode();
        var cleanup = store.GetPatronCleanup();
        CleanupDirectories = cleanup.Directories;
        BrowserSettings = cleanup.Browsers ?? new PatronBrowserSettings(false, false);
        AppBaseline = cleanup.AppBaseline ?? new PatronAppBaselineSettings();
        AppOptions = GetAppOptions(data);
        Weekly = Hours?.Weekly ?? Enum.GetValues<DayOfWeek>()
            .Select(day => new WeeklyHours(day, new OpenWindow(true, new TimeOnly(9, 0), new TimeOnly(17, 0))))
            .ToArray();
    }

    private static AppOption[] GetAppOptions(DashboardData data)
    {
        var selected = (data.AppBlocklist ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var reported = (data.AppInventories ?? []).SelectMany(inventory =>
            inventory.Apps.Select(app => new
            {
                app.Name,
                app.Path,
                app.Identity,
                inventory.WorkstationId,
                inventory.ReportedAt
            }));
        var options = reported.GroupBy(app => app.Path, StringComparer.OrdinalIgnoreCase)
            .Select(group => new AppOption(
                group.First().Name, group.Key, group.Select(item => item.WorkstationId).Distinct().Count(),
                group.Max(item => item.ReportedAt), selected.Contains(group.Key),
                IdentityDescription(group.Select(item => item.Identity).ToArray())))
            .ToList();
        var reportedPaths = options.Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in selected.Where(path => !reportedPaths.Contains(path)))
        {
            options.Add(new AppOption(path.Split('\\').Last(), path, 0, null, true, "Not available"));
        }

        return options.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public IActionResult OnPostPrintPrice(int? priceCents, bool? countDuplexAsTwoPages)
    {
        try
        {
            if (!ModelState.IsValid || priceCents is null || countDuplexAsTwoPages is null)
            {
                throw new ArgumentException("Enter a print price and a double-sided billing choice.");
            }
            store.SetPrintPrice(priceCents.Value, countDuplexAsTwoPages.Value);
            TempData["Message"] = "Print pricing saved. New jobs use these settings.";
        }
        catch (ArgumentException ex)
        {
            TempData["Error"] = ex.Message;
        }
        return RedirectToPage();
    }

    private static string IdentityDescription(Clm.Rr.Core.AppIdentity?[] identities)
    {
        if (identities.Any(identity => identity is null))
        {
            return "Not available on every workstation";
        }

        if (identities.Distinct().Count() != 1)
        {
            return "Differs between workstations";
        }

        return identities[0]?.Kind == "publisher" ? "Publisher" : "File fingerprint";
    }

    public IActionResult OnPostAppBlocklist(string[]? paths)
    {
        try
        {
            if (!ModelState.IsValid)
            {
                throw new ArgumentException("The selected apps are invalid.");
            }

            store.SetAppBlocklist(paths);
            TempData["Message"] = "Blocked-app choices saved. Workstations apply them only when lockdown is on.";
        }
        catch (ArgumentException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToPage();
    }

    public IActionResult OnGetExport()
    {
        var names = (store.GetSnapshot().PublicLogins ?? []).Where(item => !item.Deleted)
            .OrderBy(item => item.Username, StringComparer.OrdinalIgnoreCase);
        var csv = new StringBuilder("Username\r\n");
        foreach (var login in names)
        {
            var username = login.Username;
            if (username.Length > 0 && "=+-@".Contains(username[0]))
            {
                username = "'" + username;
            }

            csv.Append('"').Append(username.Replace("\"", "\"\"")).Append("\"\r\n");
        }

        return File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv.ToString())).ToArray(),
            "text/csv; charset=utf-8", "patron-usernames.csv");
    }

    public IActionResult OnPostImport(IFormFile? csv, bool assignMissing)
    {
        if (csv is null || csv.Length == 0 || csv.Length > 32 * 1024)
        {
            TempData["Error"] = "Choose a CSV file no larger than 32 KB.";
            return RedirectToPage();
        }

        try
        {
            using var reader = new StreamReader(csv.OpenReadStream(), new UTF8Encoding(false, true), true);
            using var parser = new TextFieldParser(reader) { TextFieldType = FieldType.Delimited, HasFieldsEnclosedInQuotes = true };
            parser.SetDelimiters(",");
            var header = parser.ReadFields();
            if (header is null || header.Length != 2
                || !header[0].Trim().Equals("username", StringComparison.OrdinalIgnoreCase)
                || !(header[1].Trim().Equals("passcode", StringComparison.OrdinalIgnoreCase)
                    || header[1].Trim().Equals("password", StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException("The CSV must start with Username,Passcode or Username,Password.");
            }

            var rows = new List<(string Username, string Passcode)>();
            while (!parser.EndOfData)
            {
                var fields = parser.ReadFields();
                if (fields is null || fields.Length != 2 || rows.Count >= 200)
                {
                    throw new ArgumentException("Each row needs a username and passcode; import at most 200 rows.");
                }

                rows.Add((fields[0], fields[1].Trim()));
            }

            var result = store.ImportPublicLogins(rows, assignMissing);
            TempData["Message"] = $"Added {result.Added} accounts; assigned {result.Updated} passcodes; skipped {result.Skipped} existing or duplicate usernames.";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or MalformedLineException
            or DecoderFallbackException)
        {
            TempData["Error"] = $"Could not import CSV: {ex.Message}";
        }

        return RedirectToPage();
    }

    public IActionResult OnPostPatronSignInMode(string? mode)
    {
        try
        {
            store.SetPatronSignInMode(mode ?? "");
            TempData["Message"] = "Patron sign-in mode saved. Workstations may take up to 15 seconds to update.";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToPage();
    }

    public IActionResult OnPostPatronCleanup(string? directories)
    {
        try
        {
            var paths = (directories ?? "").Split(['\r', '\n'],
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            store.SetPatronCleanup(paths);
            TempData["Message"] = "Cleanup directories saved. New patron sessions use these settings.";
        }

        catch (ArgumentException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToPage();
    }

    public IActionResult OnPostPatronBrowsers(bool chrome, bool edge)
    {
        try
        {
            store.SetPatronBrowsers(new PatronBrowserSettings(chrome, edge, true));
            TempData["Message"] = "Browser settings saved. Updated agents apply them when the next session starts.";
        }
        catch (ArgumentException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToPage();
    }

    public IActionResult OnPostAppBaseline(bool firefox, bool firefoxHistory, bool firefoxCookies,
        bool firefoxCache, bool firefoxFormData, bool officeSkipStart, int? wordRecent, int? excelRecent,
        int? powerPointRecent, int? readerRecent, int? libreOfficeRecent)
    {
        try
        {
            if (!ModelState.IsValid)
            {
                throw new ArgumentException("Enter valid recent-file limits.");
            }

            var baseline = new PatronAppBaselineSettings(true, firefox, firefoxHistory, firefoxCookies,
                firefoxCache, firefoxFormData, officeSkipStart, wordRecent, excelRecent, powerPointRecent,
                readerRecent, libreOfficeRecent);
            store.SetPatronAppBaseline(baseline);
            TempData["Message"] = "Application baselines saved. Updated agents apply them for the next session.";
        }
        catch (ArgumentException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToPage();
    }

    public IActionResult OnPostRenamePublicLogin(Guid loginId, string? username)
    {
        try
        {
            store.RenamePublicLogin(loginId, username ?? "");
            TempData["Message"] = "Patron username updated.";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToPage();
    }

    public IActionResult OnPostDeletePublicLogin(Guid loginId, bool confirm)
    {
        if (!confirm)
        {
            TempData["Error"] = "Confirm deletion before deleting the patron account.";
            return RedirectToPage();
        }

        try
        {
            store.DeletePublicLogin(loginId);
            TempData["Message"] = "Patron account deleted. Its history and username are retained.";
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToPage();
    }

    public IActionResult OnPostPreferences(string? theme, string? emails, bool workstationOffline,
        bool agentErrors, bool dashboardErrors)
    {
        var addresses = (emails ?? "").Split([',', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries
            | StringSplitOptions.TrimEntries);
        try
        {
            store.SetPreferences(new DashboardPreferences(theme ?? "", addresses,
                workstationOffline, agentErrors, dashboardErrors));
            TempData["Message"] = "Dashboard preferences saved. Email delivery is not yet available.";
        }
        catch (ArgumentException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToPage();
    }

    public IActionResult OnPostWeekly(List<HoursInput> days)
    {
        try
        {
            if (!ModelState.IsValid || days is null || days.Count != 7)
            {
                throw new ArgumentException("Enter hours for all seven days.");
            }

            var weekly = new List<WeeklyHours>();
            foreach (var day in days)
            {
                if (!Enum.TryParse<DayOfWeek>(day.Day, out var name) || !Enum.IsDefined(name))
                {
                    throw new ArgumentException("Enter a valid day of the week.");
                }

                weekly.Add(new WeeklyHours(name, ParseWindow(day.Closed, day.Opens, day.Closes)));
            }

            store.SetWeeklyHours(weekly.ToArray());
            TempData["Message"] = "Weekly hours saved.";
        }
        catch (ArgumentException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToPage();
    }

    public IActionResult OnPostSpecial(string? date, bool closed, string? opens, string? closes)
    {
        try
        {
            if (!ModelState.IsValid || !DateOnly.TryParseExact(date, "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            {
                throw new ArgumentException("Enter a valid date and status for the special hours.");
            }

            store.SetSpecialHours(day, ParseWindow(closed, opens, closes));
            TempData["Message"] = "Special hours saved.";
        }
        catch (ArgumentException ex)
        {
            TempData["Error"] = ex.Message;
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToPage();
    }

    public IActionResult OnPostRemove(string? date)
    {
        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var day))
        {
            TempData["Error"] = "Enter a valid date for the special hours.";
            return RedirectToPage();
        }

        try
        {
            store.RemoveSpecialHours(day);
            TempData["Message"] = "Special hours removed.";
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToPage();
    }

    public IActionResult OnPostLoginDefaults(int? minutes, string? credit)
    {
        var validCredit = decimal.TryParse(credit, NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var amount);
        if (!ModelState.IsValid || minutes is null || minutes <= 0
            || !validCredit || amount < 0 || decimal.Round(amount, 2) != amount
            || amount > long.MaxValue / 100m)
        {
            TempData["Error"] = "Enter a positive session length and a valid print credit.";
            return RedirectToPage();
        }

        store.SetLoginDefaults(minutes.Value, decimal.ToInt64(amount * 100m));
        TempData["Message"] = "Public login defaults saved.";
        return RedirectToPage();
    }

    public IActionResult OnPostAddPublicLogin(string? username, string? passcode)
    {
        try
        {
            store.AddPublicLogin(username ?? "", passcode ?? "");
            TempData["Message"] = "Public login added.";
        }
        catch (ArgumentException ex)
        {
            TempData["Error"] = ex.Message;
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToPage();
    }

    public IActionResult OnPostPublicPasscode(Guid loginId, string? passcode)
    {
        try
        {
            store.SetPublicPasscode(loginId, passcode ?? "");
            TempData["Message"] = "Passcode updated.";
        }
        catch (ArgumentException ex)
        {
            TempData["Error"] = ex.Message;
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToPage();
    }

    public IActionResult OnPostPublicStatus(Guid loginId, bool? enabled)
    {
        if (!ModelState.IsValid || enabled is null)
        {
            TempData["Error"] = "Enter a valid public login status.";
            return RedirectToPage();
        }

        try
        {
            store.SetPublicLoginEnabled(loginId, enabled.Value);
            TempData["Message"] = enabled.Value ? "Public login enabled." : "Public login disabled.";
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToPage();
    }

    private static OpenWindow ParseWindow(bool closed, string? opens, string? closes)
    {
        if (closed && string.IsNullOrWhiteSpace(opens) && string.IsNullOrWhiteSpace(closes))
        {
            return new OpenWindow(true, new TimeOnly(9, 0), new TimeOnly(17, 0));
        }

        if (!TimeOnly.TryParseExact(opens, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
            || !TimeOnly.TryParseExact(closes, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end))
        {
            throw new ArgumentException("Enter a valid opening and closing time.");
        }

        if (!closed && end <= start)
        {
            throw new ArgumentException("Closing time must be after opening time on the same day.");
        }

        return new OpenWindow(closed, start, end);
    }

    public sealed class HoursInput
    {
        public string? Day { get; set; }
        public bool Closed { get; set; }
        public string? Opens { get; set; }
        public string? Closes { get; set; }
    }

    public sealed record AppOption(string Name, string Path, int WorkstationCount,
        DateTimeOffset? LastReported, bool Selected, string Identity);
}
