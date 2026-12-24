using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Clm.Rr.Dashboard.Pages;

public sealed class ChangePasswordModel(DashboardStore store) : PageModel
{
    [BindProperty, Required, StringLength(1024)]
    public string CurrentPassword { get; set; } = "";

    [BindProperty, Required, StringLength(1024, MinimumLength = 12)]
    public string NewPassword { get; set; } = "";

    [BindProperty, Required, StringLength(1024)]
    public string ConfirmPassword { get; set; } = "";

    public bool SetupRequired => store.GetAccount().ChangeRequired;
    public string? Error { get; private set; }

    public void OnGet() { }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid || NewPassword != ConfirmPassword)
        {
            Error = "Enter a new password of at least 12 characters and confirm it.";
            return Page();
        }

        try
        {
            store.ChangePassword(CurrentPassword, NewPassword);
        }
        catch (InvalidOperationException ex)
        {
            Error = ex.Message;
            return Page();
        }

        await StaffLogin.SignInAsync(HttpContext, store.GetAccount());
        TempData["Message"] = "Password updated.";
        return RedirectToPage("/Index");
    }
}
