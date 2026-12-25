namespace Clm.Rr.Dashboard;

public sealed record MapMarker(Workstation Workstation, int Number, string State);

public sealed record RoomMapView(RoomMap Room, MapMarker[] Markers, string Mode);
