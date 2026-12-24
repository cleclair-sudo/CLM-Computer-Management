using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Clm.Rr.Dashboard.Pages;

public sealed class LoginModel(DashboardStore store) : PageModel
{
    [BindProperty, Required, StringLength(100)]
    public string Username { get; set; } = "";

    [BindProperty, Required, StringLength(1024)]
    public string Password { get; set; } = "";

    public string? Error { get; private set; }

    public IActionResult OnGet()
    {
        return User.Identity?.IsAuthenticated == true ? RedirectToPage("/Index") : Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
        {
            Error = "Enter your username and password.";
            return Page();
        }

        var account = store.GetAccount();
        if (account.ChangeRequired && Username.Equals("admin", StringComparison.OrdinalIgnoreCase)
            && !NetworkAddress.IsLocal(HttpContext.Connection.RemoteIpAddress))
        {
            Error = "Initial setup must be completed on the dashboard host.";
            return Page();
        }

        var authenticated = store.Authenticate(Username, Password);
        if (authenticated is null)
        {
            Error = "Incorrect username or password.";
            return Page();
        }

        await StaffLogin.SignInAsync(HttpContext, authenticated);
        return RedirectToPage(authenticated.ChangeRequired ? "/ChangePassword" : "/Index");
    }
}
