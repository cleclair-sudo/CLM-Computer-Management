namespace Clm.Rr.Dashboard;

public sealed record RoomMap(Guid Id, string Name, string Cells, int Revision, RoomMapLabel[]? Labels = null);

public sealed record RoomMapLabel(Guid Id, string Text, int Column, int Row, int Width, int Height);

public sealed record MapTerrain(char Code, string Name, string CssClass, bool WorkstationAllowed);

public static class RoomMapRules
{
    public const int Columns = 20;
    public const int Rows = 12;
    public const int CellCount = Columns * Rows;
    public const int MaxRooms = 50;
    public const int MaxLabelText = 160;

    public static IReadOnlyList<MapTerrain> Terrains { get; } =
    [
        new('.', "Open space", "floor", true),
        new('w', "Wall", "wall", false),
        new('d', "Door", "door", false),
        new('f', "Furniture", "furniture", true),
        new('t', "Table", "table", true),
        new('r', "Round table", "round-table", true),
        new('k', "Service desk", "desk", true),
        new('c', "Chair", "chair", false),
        new('b', "Bench", "bench", false),
        new('s', "Bookshelf", "shelf", false),
        new('p', "Plant", "plant", false),
        new('g', "Window", "window", false),
        new('x', "Stairs", "stairs", false)
    ];

    public static bool IsValidCells(string? cells)
    {
        return cells is { Length: CellCount } && cells.All(cell => Terrains.Any(item => item.Code == cell));
    }

    public static bool CanPlace(char cell)
    {
        return Terrains.Any(item => item.Code == cell && item.WorkstationAllowed);
    }

    public static bool IsValidLabel(RoomMapLabel label)
    {
        return label.Id != Guid.Empty && !string.IsNullOrWhiteSpace(label.Text)
            && label.Text.Length <= MaxLabelText && !label.Text.Any(cell => char.IsControl(cell) && cell != '\n')
            && label.Column >= 0 && label.Column < Columns && label.Row >= 0 && label.Row < Rows
            && label.Width >= 1 && label.Width <= Columns && label.Height >= 1 && label.Height <= Rows
            && label.Column + label.Width <= Columns && label.Row + label.Height <= Rows;
    }

    public static bool LabelsOverlap(RoomMapLabel first, RoomMapLabel second)
    {
        return first.Column < second.Column + second.Width && second.Column < first.Column + first.Width
            && first.Row < second.Row + second.Height && second.Row < first.Row + first.Height;
    }

    public static bool IsValidLabels(RoomMapLabel[]? labels)
    {
        if (labels is null)
        {
            return true;
        }
        if (labels.Length > CellCount || labels.Any(label => label is null || !IsValidLabel(label))
            || labels.Select(label => label.Id).Distinct().Count() != labels.Length)
        {
            return false;
        }

        for (var index = 0; index < labels.Length; index++)
        {
            if (labels.Skip(index + 1).Any(other => LabelsOverlap(labels[index], other)))
            {
                return false;
            }
        }
        return true;
    }
}

public sealed partial class DashboardStore
{
    public Guid AddRoom(string name)
    {
        name = NormalizeRoomName(name);
        lock (gate)
        {
            var rooms = data.Rooms ?? [];
            if (rooms.Length >= RoomMapRules.MaxRooms)
            {
                throw new InvalidOperationException("The maximum number of rooms has been reached.");
            }

            EnsureRoomNameAvailable(rooms, name, null);
            var room = new RoomMap(Guid.NewGuid(), name, new string('.', RoomMapRules.CellCount), 1);
            Commit(data with { Rooms = [.. rooms, room] });
            return room.Id;
        }
    }

    public void RenameRoom(Guid roomId, int revision, string name)
    {
        name = NormalizeRoomName(name);
        lock (gate)
        {
            var room = FindRoom(roomId);
            EnsureRoomRevision(room, revision);
            EnsureRoomNameAvailable(data.Rooms ?? [], name, roomId);
            ReplaceRoom(room with { Name = name, Revision = checked(room.Revision + 1) });
        }
    }

    public void SaveRoomMap(Guid roomId, int revision, string? cells)
    {
        if (!RoomMapRules.IsValidCells(cells))
        {
            throw new ArgumentException("The room map contains invalid cells.");
        }

        lock (gate)
        {
            var room = FindRoom(roomId);
            EnsureRoomRevision(room, revision);
            if (data.Workstations.Any(item => item.RoomId == roomId && item.Column is not null
                && item.Row is not null
                && !RoomMapRules.CanPlace(cells![item.Row.Value * RoomMapRules.Columns + item.Column.Value])))
            {
                throw new InvalidOperationException("Move workstations before drawing fixtures or furniture that cannot hold a workstation.");
            }

            ReplaceRoom(room with { Cells = cells!, Revision = checked(room.Revision + 1) });
        }
    }

    public void SaveRoomLabel(Guid roomId, int revision, Guid? labelId, string text,
        int column, int row, int width, int height)
    {
        var label = new RoomMapLabel(labelId ?? Guid.NewGuid(), text.Replace("\r\n", "\n").Trim(),
            column, row, width, height);
        if (!RoomMapRules.IsValidLabel(label))
        {
            throw new ArgumentException("Enter text of 1 to 160 characters and a text block that fits within the map.");
        }

        lock (gate)
        {
            var room = FindRoom(roomId);
            EnsureRoomRevision(room, revision);
            var labels = room.Labels ?? [];
            if (labelId is not null && !labels.Any(item => item.Id == labelId))
            {
                throw new InvalidOperationException("Text block not found. Reload the room before editing.");
            }
            if (labels.Any(item => item.Id != label.Id && RoomMapRules.LabelsOverlap(item, label)))
            {
                throw new InvalidOperationException("Text blocks cannot overlap. Choose a different position or size.");
            }

            RoomMapLabel[] updated = labelId is null
                ? [.. labels, label]
                : labels.Select(item => item.Id == labelId ? label : item).ToArray();
            ReplaceRoom(room with { Labels = updated, Revision = checked(room.Revision + 1) });
        }
    }

    public void RemoveRoomLabel(Guid roomId, int revision, Guid labelId)
    {
        lock (gate)
        {
            var room = FindRoom(roomId);
            EnsureRoomRevision(room, revision);
            var labels = room.Labels ?? [];
            if (!labels.Any(item => item.Id == labelId))
            {
                throw new InvalidOperationException("Text block not found. Reload the room before removing it.");
            }

            var updated = labels.Where(item => item.Id != labelId).ToArray();
            ReplaceRoom(room with { Labels = updated, Revision = checked(room.Revision + 1) });
        }
    }

    public void DeleteRoom(Guid roomId, int revision)
    {
        lock (gate)
        {
            var room = FindRoom(roomId);
            EnsureRoomRevision(room, revision);
            if (data.Workstations.Any(item => item.RoomId == roomId))
            {
                throw new InvalidOperationException("Move or remove the room's workstations before deleting it.");
            }

            Commit(data with { Rooms = (data.Rooms ?? []).Where(item => item.Id != roomId).ToArray() });
        }
    }

    public void MoveWorkstation(Guid workstationId, Guid? roomId, int? column, int? row)
    {
        lock (gate)
        {
            var workstation = data.Workstations.FirstOrDefault(item => item.Id == workstationId)
                ?? throw new InvalidOperationException("Workstation not found.");
            ValidateLocation(data, workstationId, roomId, column, row);
            var updated = workstation with { RoomId = roomId, Column = column, Row = row };
            Commit(data with
            {
                Workstations = data.Workstations.Select(item => item.Id == workstationId ? updated : item).ToArray()
            });
        }
    }

    public void RemoveWorkstationFromRoom(Guid workstationId, Guid roomId)
    {
        lock (gate)
        {
            var workstation = data.Workstations.FirstOrDefault(item => item.Id == workstationId)
                ?? throw new InvalidOperationException("Workstation not found.");
            if (workstation.RoomId != roomId)
            {
                throw new InvalidOperationException("The workstation is no longer assigned to this room.");
            }

            var updated = workstation with { RoomId = null, Column = null, Row = null };
            Commit(data with
            {
                Workstations = data.Workstations.Select(item => item.Id == workstationId ? updated : item).ToArray()
            });
        }
    }

    private RoomMap FindRoom(Guid roomId)
    {
        return (data.Rooms ?? []).FirstOrDefault(item => item.Id == roomId)
            ?? throw new InvalidOperationException("Room not found.");
    }

    private void ReplaceRoom(RoomMap room)
    {
        Commit(data with { Rooms = (data.Rooms ?? []).Select(item => item.Id == room.Id ? room : item).ToArray() });
    }

    private static void EnsureRoomRevision(RoomMap room, int revision)
    {
        if (room.Revision != revision)
        {
            throw new InvalidOperationException("The room changed while you were editing. Reload before saving.");
        }

        if (room.Revision == int.MaxValue)
        {
            throw new InvalidOperationException("This room can no longer be updated.");
        }
    }

    private static string NormalizeRoomName(string name)
    {
        name = name.Trim();
        if (name.Length is < 1 or > 80 || name.Any(char.IsControl))
        {
            throw new ArgumentException("Enter a room name of 1 to 80 characters without control characters.");
        }

        return name;
    }

    private static void EnsureRoomNameAvailable(RoomMap[] rooms, string name, Guid? except)
    {
        if (rooms.Any(item => item.Id != except && string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("A room with that name already exists.");
        }
    }

    private static void ValidateLocation(DashboardData value, Guid? workstationId,
        Guid? roomId, int? column, int? row)
    {
        if (roomId is null)
        {
            if (column is not null || row is not null)
            {
                throw new ArgumentException("Choose a room before setting a map position.");
            }

            return;
        }

        var room = (value.Rooms ?? []).FirstOrDefault(item => item.Id == roomId)
            ?? throw new ArgumentException("Choose an existing room.");
        if (column is null && row is null)
        {
            return;
        }

        if (column is null || row is null || column < 0 || column >= RoomMapRules.Columns
            || row < 0 || row >= RoomMapRules.Rows)
        {
            throw new ArgumentException("Choose a valid map column and row.");
        }

        if (!RoomMapRules.CanPlace(room.Cells[row.Value * RoomMapRules.Columns + column.Value]))
        {
            throw new ArgumentException("Place workstations on open space, generic furniture, tables, or service desks.");
        }

        if (value.Workstations.Any(item => item.Id != workstationId && item.RoomId == roomId
            && item.Column == column && item.Row == row))
        {
            throw new InvalidOperationException("Another workstation is already at that map position.");
        }
    }

    private static void ValidateRoomMaps(DashboardData value)
    {
        var rooms = value.Rooms ?? [];
        if (rooms.Length > RoomMapRules.MaxRooms
            || rooms.Any(room => room is null || room.Id == Guid.Empty || string.IsNullOrWhiteSpace(room.Name)
                || room.Name.Length > 80 || room.Name.Any(char.IsControl) || room.Revision < 1
                || !RoomMapRules.IsValidCells(room.Cells) || !RoomMapRules.IsValidLabels(room.Labels))
            || rooms.Select(room => room.Id).Distinct().Count() != rooms.Length
            || rooms.Select(room => room.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != rooms.Length)
        {
            throw new InvalidDataException("The dashboard data file contains invalid room maps.");
        }

        try
        {
            foreach (var workstation in value.Workstations)
            {
                ValidateLocation(value, workstation.Id, workstation.RoomId, workstation.Column, workstation.Row);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            throw new InvalidDataException("The dashboard data file contains invalid workstation locations.", ex);
        }
    }
}
