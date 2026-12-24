using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Clm.Rr.Dashboard.Pages;

public sealed class WorkstationsModel(DashboardStore store, AgentStatus status) : PageModel
{
    public DashboardData Data { get; private set; } = null!;

    public void OnGet()
    {
        Data = store.GetSnapshot();
    }

    public bool IsOnline(Guid id)
    {
        var hash = Data.AgentCredentials?.FirstOrDefault(item => item.WorkstationId == id)?.KeyHash;
        return status.IsOnline(id, hash);
    }

    public IActionResult OnPostAdd(string? name)
    {
        try
        {
            store.AddWorkstation(name ?? "");
            TempData["Message"] = "Workstation added.";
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

    public IActionResult OnPostStart(Guid workstationId)
    {
        try
        {
            store.StartSession(workstationId);
            TempData["Message"] = "Manual record opened. No computer session was started.";
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToPage();
    }
}
