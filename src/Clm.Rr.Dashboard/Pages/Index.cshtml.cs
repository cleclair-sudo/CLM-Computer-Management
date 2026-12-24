using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Clm.Rr.Dashboard.Pages;

public sealed class IndexModel(DashboardStore store, AgentStatus status) : PageModel
{
    public DashboardData Data { get; private set; } = null!;

    public void OnGet()
    {
        Data = store.GetSnapshot();
    }

    public IActionResult OnPostClose(Guid sessionId)
    {
        if (!User.IsInRole("Admin"))
        {
            return Forbid();
        }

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

    public bool IsOnline(Guid id)
    {
        var hash = Data.AgentCredentials?.FirstOrDefault(item => item.WorkstationId == id)?.KeyHash;
        return status.IsOnline(id, hash);
    }

    public IActionResult OnPostDisconnect(Guid sessionId)
    {
        try
        {
            store.RequestPatronDisconnect(sessionId);
            TempData["Message"] = "Disconnect requested. The workstation must receive the request before it signs out.";
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToPage();
    }
}
