using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Clm.Rr.Dashboard.Pages;

public sealed class SetupModel(DashboardStore store) : PageModel
{
    public OpeningHours? Hours { get; private set; }

    public WeeklyHours[] Weekly { get; private set; } = [];
    public int DefaultSessionMinutes { get; private set; }
    public long DefaultPrintCreditCents { get; private set; }
    public PublicLogin[] PublicLogins { get; private set; } = [];

    public void OnGet()
    {
        var data = store.GetSnapshot();
        Hours = data.Hours;
        DefaultSessionMinutes = data.DefaultSessionMinutes ?? 60;
        DefaultPrintCreditCents = data.DefaultPrintCreditCents ?? 0;
        PublicLogins = data.PublicLogins ?? [];
        Weekly = Hours?.Weekly ?? Enum.GetValues<DayOfWeek>()
            .Select(day => new WeeklyHours(day, new OpenWindow(true, new TimeOnly(9, 0), new TimeOnly(17, 0))))
            .ToArray();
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
}
