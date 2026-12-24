using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Clm.Rr.Dashboard.Pages;

public sealed class IndexModel(DashboardStore store) : PageModel
{
    public DashboardData Data { get; private set; } = null!;

    public void OnGet()
    {
        Data = store.GetSnapshot();
    }

    public IActionResult OnPostClose(Guid sessionId)
    {
        try
        {
            store.EndSession(sessionId);
            TempData["Message"] = "Manual record closed. No computer was logged off.";
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToPage();
    }
}
