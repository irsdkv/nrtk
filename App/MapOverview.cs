using Godot;

namespace Nrtk;

public partial class Battle
{
    // A presentation of nearby identified teammates, never a fused observation.
    private sealed class OverviewGroup(string side, string[] vehicles, Vector2 at, TeamMarker marker)
    {
        public readonly string Side = side;
        public readonly string[] Vehicles = vehicles;
        public readonly Vector2 At = at;
        public readonly TeamMarker Marker = marker;
        public readonly string Count = $"×{vehicles.Length}";
        public readonly float Radius = Math.Max(16,
            AtlasUi.Bold.GetStringSize($"×{vehicles.Length}", fontSize: 13).X / 2 + 7);
        public bool Hit(Vector2 pointer)
        {
            var p = (pointer - At).Abs();
            float r = Radius + 2; // The visible white surround belongs to the marker.
            return Marker switch
            {
                TeamMarker.Circle => p.LengthSquared() <= r * r,
                TeamMarker.Hexagon => p.Y <= .866f * r && p.X + p.Y * .57735f <= r,
                _ => p.X + p.Y <= r
            };
        }
    }

    private readonly List<OverviewGroup> overviewGroups = [];
    private readonly HashSet<string> overviewVehicles = [];
    private Episode? overviewEpisode;
    private string? overviewActor;
    private bool HasOverviewGroups => zoom < 1.45f && ReferenceEquals(overviewEpisode, episode) &&
        overviewActor == view?.Actor;
    private bool OverviewGrouped(string vehicle) => HasOverviewGroups && overviewVehicles.Contains(vehicle);

    private bool OverviewEligible(VehicleRow row)
    {
        if (row.Vehicle == Selected.Vehicle || !row.Access || !row.Known ||
            row.Position is not { } p || !episode.Terrain.Contains(p)) return false;
        if (view == null) return row.World != null;
        return row.Sample is { NavigationAvailable: true } sample &&
            PositionTime(sample) is { } time && !Stale(time) && !Stale(sample.SampleUs) &&
            sample.ErrorM * ScaleM <= IconRadius / 2;
    }

    private void BuildMapOverview()
    {
        overviewGroups.Clear();
        overviewVehicles.Clear();
        overviewEpisode = episode;
        overviewActor = view?.Actor;
        if (zoom >= 1.45f || view == null && contours) return;
        var candidates = roster.Where(OverviewEligible)
            .Where(row => MapBounds.HasPoint(MapPoint(row.Position!.Value)))
            .OrderBy(row => row.Vehicle, StringComparer.Ordinal).ToArray();
        foreach (var seed in candidates)
        {
            if (overviewVehicles.Contains(seed.Vehicle)) continue;
            var at = MapPoint(seed.Position!.Value);
            var members = candidates.Where(row => row.Side == seed.Side &&
                !overviewVehicles.Contains(row.Vehicle) &&
                MapPoint(row.Position!.Value).DistanceTo(at) <= 26).ToArray();
            if (members.Length < 2) continue;
            var center = members.Aggregate(Vector2.Zero, (sum, row) => sum + MapPoint(row.Position!.Value)) / members.Length;
            var vehicles = members.Select(row => row.Vehicle).ToArray();
            overviewGroups.Add(new(seed.Side, vehicles, center, TeamPresentation.For(seed.Side, TeamSides).Marker));
            foreach (string vehicle in vehicles) overviewVehicles.Add(vehicle);
        }
    }

    private void DrawMapOverview()
    {
        foreach (var group in overviewGroups)
        {
            Color tint = TeamSymbols.Color(group.Side, TeamSides);
            TeamSymbols.Draw(mapCanvas, group.At, group.Radius + 2, group.Marker, AtlasUi.White);
            TeamSymbols.Draw(mapCanvas, group.At, group.Radius, group.Marker, tint);
            mapCanvas.DrawString(AtlasUi.Bold, group.At + new Vector2(-group.Radius, 5), group.Count,
                HorizontalAlignment.Center, group.Radius * 2, 13, AtlasUi.White);
            labels.Add(new Rect2(group.At - Vector2.One * (group.Radius + 2), Vector2.One * (group.Radius + 2) * 2));
        }
    }

    private string OverviewHint(Vector2 pointer)
    {
        if (!HasOverviewGroups) return "";
        var group = overviewGroups.FirstOrDefault(group => group.Hit(pointer));
        if (group == null) return "";
        string names = string.Join(", ", group.Vehicles.Take(12));
        if (group.Vehicles.Length > 12) names += $" · ещё {group.Vehicles.Length - 12} в списке техники";
        return $"\n{TeamPresentation.For(group.Side, TeamSides).Name} · {group.Vehicles.Length} машин\n{names}\nНажмите, чтобы приблизить группу";
    }

    private bool TryFrameOverviewGroup(Vector2 pointer)
    {
        if (!HasOverviewGroups) return false;
        var group = overviewGroups.FirstOrDefault(group => group.Hit(pointer));
        if (group == null) return false;
        // Revalidate the delivered rows; a tooltip or frame can outlive its drawing.
        var points = roster.Where(row => group.Vehicles.Contains(row.Vehicle) && OverviewEligible(row))
            .Select(row => row.Position!.Value).ToArray();
        if (points.Length < 2) return false;
        double minX = points.Min(p => p.X), maxX = points.Max(p => p.X);
        double minY = points.Min(p => p.Y), maxY = points.Max(p => p.Y);
        float fit = Math.Min((mapCanvas.Size.X - 100) / (float)(maxX - minX + 12),
            (mapCanvas.Size.Y - 100) / (float)(maxY - minY + 12));
        initialCamera = true;
        targetZoom = Math.Clamp(fit / BaseScale, 1.45f, MaxZoom);
        float scale = BaseScale * targetZoom;
        targetOffset = ClampMapOffset(new Vector2((float)((minX + maxX) / 2),
            (float)((minY + maxY) / 2)) * scale - MapBounds.GetCenter(), targetZoom);
        return true;
    }
}
