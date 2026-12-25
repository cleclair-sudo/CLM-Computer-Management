using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Clm.Rr.Dashboard.Pages;

public sealed class WorkstationsModel(DashboardStore store, AgentStatus status) : PageModel
{
    public DashboardData Data { get; private set; } = null!;
    public MapMarker[] Markers { get; private set; } = [];

    public IActionResult OnGet()
    {
        if (User.IsInRole("Operator"))
        {
            return RedirectToPage("/Index");
        }

        Data = store.GetSnapshot();
        Markers = Data.Workstations.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .Select((item, index) => new MapMarker(item, index + 1, "neutral")).ToArray();
        return Page();
    }

    public bool IsOnline(Guid id)
    {
        var hash = Data.AgentCredentials?.FirstOrDefault(item => item.WorkstationId == id)?.KeyHash;
        return status.IsOnline(id, hash);
    }

    public IActionResult OnPostAdd(string? name, Guid? roomId, int? column, int? row)
    {
        if (!User.IsInRole("Admin"))
        {
            return Forbid();
        }

        try
        {
            if (!ModelState.IsValid || (column is not null && (column < 1 || column > RoomMapRules.Columns))
                || (row is not null && (row < 1 || row > RoomMapRules.Rows)))
            {
                throw new ArgumentException("Enter a valid workstation and map position.");
            }

            store.AddWorkstation(name ?? "", roomId, column - 1, row - 1);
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

    public IActionResult OnPostDisconnect(Guid sessionId, bool overview = false, Guid? room = null)
    {
        try
        {
            if (!ModelState.IsValid)
            {
                throw new InvalidOperationException("Enter a valid session request.");
            }
            store.RequestPatronDisconnect(sessionId);
            TempData["Message"] = "Disconnect requested. The workstation must receive the request before it signs out.";
        }
        catch (InvalidOperationException ex)
        {
            TempData["Error"] = ex.Message;
        }

        return ReturnToDirectory(overview, room);
    }

    public IActionResult OnPostExtend(Guid sessionId, Guid operationId, int? minutes, bool overview = false, Guid? room = null)
    {
        if (!ModelState.IsValid || minutes is null || minutes <= 0)
        {
            TempData["Error"] = "Enter a positive number of minutes.";
            return ReturnToDirectory(overview, room);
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

        return ReturnToDirectory(overview, room);
    }

    private IActionResult ReturnToDirectory(bool overview, Guid? room)
    {
        if (!overview)
        {
            return RedirectToPage();
        }

        var fragment = User.IsInRole("Operator") ? "workstation-directory" : "workstation-map";
        return RedirectToPage("/Index", null, new { room }, fragment);
    }
}
