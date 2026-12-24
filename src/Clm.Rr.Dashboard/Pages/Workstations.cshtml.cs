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
        if (!User.IsInRole("Admin"))
        {
            return Forbid();
        }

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
        if (!User.IsInRole("Admin"))
        {
            return Forbid();
        }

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

    public IActionResult OnPostExtend(Guid sessionId, Guid operationId, int? minutes)
    {
        if (!ModelState.IsValid || minutes is null || minutes <= 0)
        {
            TempData["Error"] = "Enter a positive number of minutes.";
            return RedirectToPage();
        }

        try
        {
            var data = store.GetSnapshot();
            var session = data.PatronSessions?.FirstOrDefault(item => item.Id == sessionId)
                ?? throw new InvalidOperationException("Patron session not found.");
            var hash = data.AgentCredentials?.FirstOrDefault(item => item.WorkstationId == session.WorkstationId)?.KeyHash;
            if (!status.IsOnline(session.WorkstationId, hash))
            {
                throw new InvalidOperationException("The workstation is offline; extensions are unavailable.");
            }

            store.RequestPatronExtension(sessionId, operationId, minutes.Value);
            TempData["Message"] = "Extension requested. It takes effect only when the workstation checks in.";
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
}
