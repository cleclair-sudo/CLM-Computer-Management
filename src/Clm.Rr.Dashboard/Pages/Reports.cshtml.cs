using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Clm.Rr.Dashboard.Pages;

public sealed class ReportsModel(DashboardStore store) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public string? From { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? To { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? WorkstationId { get; set; }

    public DashboardData Data { get; private set; } = null!;
    public ManualSession[] PeriodSessions { get; private set; } = [];
    public ManualSession[] Sessions { get; private set; } = [];
    public PatronSession[] PeriodPatronSessions { get; private set; } = [];
    public PatronSession[] PatronSessions { get; private set; } = [];
    public string? FilterError { get; private set; }

    public void OnGet()
    {
        Data = store.GetSnapshot();
        if (!TryDate(From, out var from) || !TryDate(To, out var to))
        {
            FilterError = "Enter valid start and end dates.";
            return;
        }

        if (from is not null && to is not null && from > to)
        {
            FilterError = "The start date must be on or before the end date.";
            return;
        }

        Guid? workstation = null;
        if (!string.IsNullOrWhiteSpace(WorkstationId))
        {
            if (!Guid.TryParse(WorkstationId, out var id) || !Data.Workstations.Any(item => item.Id == id))
            {
                FilterError = "Choose a valid workstation.";
                return;
            }

            workstation = id;
        }

        try
        {
            var start = from is null ? (DateTimeOffset?)null : StartOfDay(from.Value);
            var end = to is null || to == DateOnly.MaxValue
                ? (DateTimeOffset?)null
                : StartOfDay(to.Value.AddDays(1));
            var now = DateTimeOffset.UtcNow;

            PeriodSessions = Data.Sessions
                .Where(item => (end is null || item.StartedAt < end)
                    && (start is null || (item.EndedAt ?? now) > start))
                .OrderByDescending(item => item.StartedAt)
                .ToArray();
            Sessions = workstation is null
                ? PeriodSessions
                : PeriodSessions.Where(item => item.WorkstationId == workstation).ToArray();
            PeriodPatronSessions = (Data.PatronSessions ?? [])
                .Where(item => item.StartedAt is not null
                    && (end is null || item.StartedAt < end)
                    && (start is null || (item.EndedAt ?? now) > start))
                .OrderByDescending(item => item.StartedAt)
                .ToArray();
            PatronSessions = workstation is null
                ? PeriodPatronSessions
                : PeriodPatronSessions.Where(item => item.WorkstationId == workstation).ToArray();
        }
        catch (ArgumentException ex)
        {
            FilterError = ex.Message;
        }
    }

    public IActionResult OnPostPages(Guid sessionId, int? pages)
    {
        if (!ModelState.IsValid || pages is null || pages < 0)
        {
            TempData["Error"] = "Enter a valid non-negative whole number of pages.";
            return RedirectToPage(new { From, To, WorkstationId });
        }

        try
        {
            store.SetPrintedPages(sessionId, pages.Value);
            TempData["Message"] = "Page count saved.";
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToPage(new { From, To, WorkstationId });
    }

    public IActionResult OnPostCharge(Guid sessionId, string? amount)
    {
        long? cents = null;
        if (!string.IsNullOrWhiteSpace(amount))
        {
            var valid = decimal.TryParse(amount, NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var value);
            if (!valid || value < 0 || decimal.Round(value, 2) != value
                || value > long.MaxValue / 100m)
            {
                TempData["Error"] = "Enter a valid dollar amount with at most two decimal places.";
                return RedirectToPage(new { From, To, WorkstationId });
            }

            cents = decimal.ToInt64(value * 100m);
        }

        try
        {
            store.SetManualCharge(sessionId, cents);
            TempData["Message"] = cents is null
                ? "Charge will be calculated from the page count."
                : "Manual print charge saved.";
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToPage(new { From, To, WorkstationId });
    }

    private static bool TryDate(string? text, out DateOnly? date)
    {
        date = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        if (!DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var value))
        {
            return false;
        }

        date = value;
        return true;
    }

    private static DateTimeOffset StartOfDay(DateOnly date)
    {
        var local = date.ToDateTime(TimeOnly.MinValue);
        var zone = TimeZoneInfo.Local;
        if (zone.IsInvalidTime(local))
        {
            throw new ArgumentException("A selected date begins at a nonexistent time in the server's time zone.");
        }

        var offset = zone.IsAmbiguousTime(local)
            ? zone.GetAmbiguousTimeOffsets(local).Max()
            : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}
