using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Clm.Rr.Dashboard.Pages;

public sealed class RoomsModel(DashboardStore store) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public Guid? Room { get; set; }

    public DashboardData Data { get; private set; } = null!;
    public RoomMap? SelectedRoom { get; private set; }
    public MapMarker[] Markers { get; private set; } = [];

    public IActionResult OnGet()
    {
        if (!ModelState.IsValid)
        {
            return BadRequest();
        }

        Data = store.GetSnapshot();
        var rooms = (Data.Rooms ?? []).OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        SelectedRoom = Room is null ? rooms.FirstOrDefault() : rooms.FirstOrDefault(item => item.Id == Room);
        if (Room is not null && SelectedRoom is null)
        {
            return NotFound();
        }

        Markers = Data.Workstations.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .Select((item, index) => new MapMarker(item, index + 1, "neutral")).ToArray();
        return Page();
    }

    public IActionResult OnPostAdd(string? name)
    {
        try
        {
            var room = store.AddRoom(name ?? "");
            TempData["Message"] = "Room added. You can draw its map below.";
            return RedirectToPage(new { room });
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            TempData["Error"] = ex.Message;
            return RedirectToPage();
        }
    }

    public IActionResult OnPostRename(Guid roomId, int revision, string? name)
    {
        try
        {
            if (!ModelState.IsValid)
            {
                throw new ArgumentException("Enter a valid room and revision.");
            }

            store.RenameRoom(roomId, revision, name ?? "");
            TempData["Message"] = "Room renamed.";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToPage(new { room = roomId });
    }

    public IActionResult OnPostSaveMap(Guid roomId, int revision, string? cells)
    {
        try
        {
            if (!ModelState.IsValid)
            {
                throw new ArgumentException("The submitted map is invalid.");
            }

            store.SaveRoomMap(roomId, revision, cells);
            TempData["Message"] = "Room map saved.";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToPage(new { room = roomId });
    }

    public IActionResult OnPostDelete(Guid roomId, int revision, bool confirm)
    {
        try
        {
            if (!ModelState.IsValid || !confirm)
            {
                throw new ArgumentException("Confirm the room deletion.");
            }

            store.DeleteRoom(roomId, revision);
            TempData["Message"] = "Room deleted.";
            return RedirectToPage();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            TempData["Error"] = ex.Message;
            return RedirectToPage(new { room = roomId });
        }
    }

    public IActionResult OnPostLabel(Guid roomId, int revision, Guid? labelId, string? text,
        int? column, int? row, int width, int height)
    {
        try
        {
            if (!ModelState.IsValid || column is null || row is null)
            {
                throw new ArgumentException("Enter valid text block details and coordinates.");
            }

            store.SaveRoomLabel(roomId, revision, labelId, text ?? "", column.Value - 1, row.Value - 1, width, height);
            TempData["Message"] = "Text block saved.";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToPage(new { room = roomId });
    }

    public IActionResult OnPostRemoveLabel(Guid roomId, int revision, Guid labelId)
    {
        try
        {
            if (!ModelState.IsValid)
            {
                throw new ArgumentException("Choose a valid text block.");
            }

            store.RemoveRoomLabel(roomId, revision, labelId);
            TempData["Message"] = "Text block removed.";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToPage(new { room = roomId });
    }

    public IActionResult OnPostPlace(Guid roomId, Guid workstationId, int? column, int? row)
    {
        try
        {
            if (!ModelState.IsValid || column is null || row is null
                || column < 1 || column > RoomMapRules.Columns || row < 1 || row > RoomMapRules.Rows)
            {
                throw new ArgumentException("Choose a workstation and a valid map position.");
            }

            store.MoveWorkstation(workstationId, roomId, column.Value - 1, row.Value - 1);
            TempData["Message"] = "Workstation placed on the map.";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToPage(new { room = roomId });
    }

    public IActionResult OnPostRemove(Guid roomId, Guid workstationId)
    {
        try
        {
            if (!ModelState.IsValid)
            {
                throw new ArgumentException("Choose a valid workstation.");
            }

            store.RemoveWorkstationFromRoom(workstationId, roomId);
            TempData["Message"] = "Workstation removed from the room.";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            TempData["Error"] = ex.Message;
        }

        return RedirectToPage(new { room = roomId });
    }
}
