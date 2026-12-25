using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Clm.Rr.Dashboard.Pages;

public sealed class IndexModel(DashboardStore store, AgentStatus status) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public Guid? Room { get; set; }

    public DashboardData Data { get; private set; } = null!;
    public RoomMap? SelectedRoom { get; private set; }
    public WorkstationOverview[] Workstations { get; private set; } = [];
    public MapMarker[] Markers { get; private set; } = [];
    public PrintJobSummary[] PrintJobs { get; private set; } = [];

    public IActionResult OnGet()
    {
        if (!ModelState.IsValid)
        {
            return BadRequest();
        }

        Data = store.GetSnapshot();
        PrintJobs = store.GetRecentPrintJobs();
        var rooms = (Data.Rooms ?? []).OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        SelectedRoom = Room is null ? rooms.FirstOrDefault() : rooms.FirstOrDefault(item => item.Id == Room);
        if (Room is not null && SelectedRoom is null)
        {
            return NotFound();
        }

        var sessions = (Data.PatronSessions ?? []).Where(item => item.Status == PatronSessionStatus.Active).ToArray();
        Workstations = Data.Workstations.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .Select((item, index) => new WorkstationOverview(item, index + 1, IsOnline(item.Id),
                sessions.FirstOrDefault(session => session.WorkstationId == item.Id)))
            .ToArray();
        Markers = Workstations.Select(item => new MapMarker(item.Workstation, item.Number, item.State)).ToArray();
        return Page();
    }

    public IActionResult OnGetPrintJobs()
    {
        Response.Headers["X-CLMRR-Print-Feed"] = "1";
        return Partial("_PrintJobs", store.GetRecentPrintJobs());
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

    public IActionResult OnPostDisconnect(Guid sessionId, Guid? room)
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

        return RedirectToPage(new { room });
    }

    public sealed record WorkstationOverview(Workstation Workstation, int Number, bool Online, PatronSession? Session)
    {
        public string State => !Online ? "disconnected" : Session is not null ? "inuse" : "available";
        public string Status => !Online ? "Disconnected" : Session is not null ? "In use" : "Connected / idle";
    }

    public sealed record WorkstationControls(WorkstationOverview Item, bool ExtensionPending, Guid? RoomId, string IdPrefix);
}
