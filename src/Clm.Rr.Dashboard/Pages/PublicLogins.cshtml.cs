using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Clm.Rr.Dashboard.Pages;

public sealed class PublicLoginsModel(DashboardStore store) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public string? Username { get; set; }

    public PublicLogin? Login { get; private set; }
    public PrintCreditEntry[] Entries { get; private set; } = [];
    public bool Searched { get; private set; }

    public void OnGet()
    {
        Searched = Request.Query.ContainsKey(nameof(Username));
        if (string.IsNullOrWhiteSpace(Username))
        {
            return;
        }

        var data = store.GetSnapshot();
        Login = data.PublicLogins?.FirstOrDefault(item => !item.Deleted
            && string.Equals(item.Username, Username.Trim(), StringComparison.OrdinalIgnoreCase));
        if (Login is not null)
        {
            Entries = (data.PrintCreditEntries ?? []).Where(item => item.LoginId == Login.Id)
                .OrderByDescending(item => item.Time).ToArray();
        }
    }

    public IActionResult OnPostAdd(Guid operationId, Guid loginId, string? amount)
    {
        return UpdateCredit(operationId, loginId, amount, charge: false);
    }

    public IActionResult OnPostCharge(Guid operationId, Guid loginId, string? amount)
    {
        return UpdateCredit(operationId, loginId, amount, charge: true);
    }

    private IActionResult UpdateCredit(Guid operationId, Guid loginId, string? amount, bool charge)
    {
        var valid = decimal.TryParse(amount, NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var value);
        if (!ModelState.IsValid || !valid || value <= 0 || decimal.Round(value, 2) != value
            || value > long.MaxValue / 100m)
        {
            TempData["Error"] = "Enter an amount greater than zero with at most two decimal places.";
            return RedirectToPage(new { Username });
        }

        try
        {
            var applied = store.AdjustPrintCredit(operationId, loginId, Username ?? "",
                decimal.ToInt64(value * 100m), charge);
            if (!applied)
            {
                TempData["Message"] = "That transaction was already recorded.";
            }
            else
            {
                TempData["Message"] = charge ? "Print charge recorded." : "Print credit added.";
            }
        }
        catch (ArgumentException ex)
        {
            TempData["Error"] = ex.Message;
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToPage(new { Username });
    }
}
