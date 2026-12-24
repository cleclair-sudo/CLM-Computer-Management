using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Clm.Rr.Dashboard.Pages;

public sealed class StaffAccountsModel(DashboardStore store) : PageModel
{
    public (string Username, bool Enabled)[] Accounts { get; private set; } = [];

    public void OnGet() => Accounts = store.GetStaffAccounts();

    public IActionResult OnPostAdd(string? username, string? password)
    {
        return Update(() => store.AddStaffAccount(username ?? "", password ?? ""), "Staff account added.");
    }

    public IActionResult OnPostStatus(string? username, bool enabled)
    {
        return Update(() => store.SetStaffEnabled(username ?? "", enabled),
            enabled ? "Staff account enabled." : "Staff account disabled.");
    }

    public IActionResult OnPostPassword(string? username, string? password)
    {
        return Update(() => store.ResetStaffPassword(username ?? "", password ?? ""), "Staff password updated.");
    }

    private IActionResult Update(Action action, string message)
    {
        try
        {
            action();
            TempData["Message"] = message;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToPage();
    }
}
