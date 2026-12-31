using Godot;
using System.Collections.Immutable;

namespace Nrtk;

// Identical installed drawings share textures. A vehicle retains only its current
// drawing; replacing it releases an obsolete shape rather than growing history.
internal sealed class MapModelCache : IDisposable
{
    private sealed class Shape(MapDrawing drawing)
    {
        public readonly MapDrawing Drawing = drawing;
        public readonly MapSprite Sprite = new(drawing);
        public int Users;
    }
    private readonly Dictionary<string, (MapDrawing Drawing, Shape Shape)> vehicles = [];
    private readonly List<Shape> shapes = [];
    private object? session;

    public MapSprite Get(object context, string vehicle, MapDrawing drawing)
    {
        if (!ReferenceEquals(session, context)) { Dispose(); session = context; }
        if (vehicles.TryGetValue(vehicle, out var previous))
        {
            if (ReferenceEquals(previous.Drawing, drawing)) return previous.Shape.Sprite;
            if (previous.Shape.Sprite.MatchesGeometry(drawing))
            {
                vehicles[vehicle] = (drawing, previous.Shape);
                return previous.Shape.Sprite;
            }
            if (--previous.Shape.Users == 0)
            {
                previous.Shape.Sprite.Dispose();
                shapes.Remove(previous.Shape);
            }
        }
        Shape? shape = null;
        foreach (var candidate in shapes)
            if (candidate.Sprite.MatchesGeometry(drawing)) { shape = candidate; break; }
        if (shape == null) { shape = new(drawing); shapes.Add(shape); }
        shape.Users++;
        vehicles[vehicle] = (drawing, shape);
        return shape.Sprite;
    }

    public void Dispose()
    {
        foreach (var shape in shapes) shape.Sprite.Dispose();
        shapes.Clear();
        vehicles.Clear();
        session = null;
    }
}

public partial class Battle
{
    private readonly MapModelCache mapModels = new();

    private readonly record struct ModelPick(MapSprite Sprite, Vector2 At, double Heading,
        float Scale, Vector2 Badge, TeamMarker Marker, MapDrawing Drawing, ImmutableArray<MechanismStatus> Mechanisms, IReadOnlyDictionary<string, double>? Bearings);
    private readonly Dictionary<string, ModelPick> modelPicks = [];
    private readonly Dictionary<string, Rect2> mapUnitBounds = [];
    private Episode? pickEpisode;
    private string? pickActor;

    private void BeginMapPicks()
    {
        modelPicks.Clear();
        mapUnitBounds.Clear();
        pickEpisode = episode;
        pickActor = view?.Actor;
    }

    // Full canvas-local envelope of paint from this map frame. Overlay consumers
    // can clamp their own plaques to MapBounds when a body is partially clipped.
    private bool TryMapUnitBounds(string vehicle, out Rect2 bounds)
    {
        bounds = default;
        return ReferenceEquals(pickEpisode, episode) && pickActor == view?.Actor &&
            !OverviewGrouped(vehicle) && mapUnitBounds.TryGetValue(vehicle, out bounds);
    }

    private void KeepMapUnitBounds(string vehicle, Rect2 bounds)
    {
        if (!MapBounds.Intersects(bounds)) return;
        mapUnitBounds[vehicle] = mapUnitBounds.TryGetValue(vehicle, out var previous)
            ? previous.Merge(bounds) : bounds;
    }

    private bool MapUnitHit(VehicleRow row, Vector2 pointer, float radius)
    {
        if (OverviewGrouped(row.Vehicle)) return false;
        if (row.Position is not { } at || !episode.Terrain.Contains(at)) return false;
        if (ReferenceEquals(pickEpisode, episode) && pickActor == view?.Actor &&
            modelPicks.TryGetValue(row.Vehicle, out var pick))
        {
            var p = (pointer - pick.Badge).Abs();
            bool badge = pick.Marker switch
            {
                TeamMarker.Circle => p.LengthSquared() <= 100,
                TeamMarker.Hexagon => p.Y <= 8.66f && p.X + p.Y * .57735f <= 10,
                _ => p.X + p.Y <= 10
            };
            if (badge || pick.Sprite.HitMounted(pointer, pick.At, pick.Heading, pick.Scale,
                pick.Drawing, pick.Mechanisms.AsSpan(), pick.Bearings)) return true;
        }
        // Preserve the familiar point target for overview symbols and small models.
        var point = MapPoint(at);
        return MapBounds.Grow(22).HasPoint(point) && point.DistanceTo(pointer) <= radius;
    }

    private MapDrawing? ModelDrawing(VehicleRow row) => view is { } actor
        ? episode.KnownMapDrawing(actor.Actor, row.Vehicle)
        : episode.PlayerSide == null ? episode.ResearchMapDrawing(row.Vehicle) : null;

    private static string ModelRole(MapDrawing drawing) => drawing.Appearance?.Kit switch
    {
        KitKind.Scout => "разведка", KitKind.Cargo => "груз", KitKind.Rescue => "эвакуация",
        KitKind.Tow => "буксир", KitKind.Engineer => "инженерная", KitKind.Direct => "орудие",
        KitKind.Area => "по площади", KitKind.Drop => "сброс", KitKind.Carrier => "носитель",
        KitKind.Relay => "связь", KitKind.Detector => "датчик", KitKind.Jammer => "подавление",
        KitKind.Combined => "наблюдение и подавление", _ => ""
    };

    private string ModelCaption(MapDrawing drawing)
    {
        string role = ModelRole(drawing);
        return MapSprite.Caption(drawing) + (role.Length > 0 ? " · " + role : "");
    }

    private string ModelHoverDetail(VehicleRow row)
    {
        var drawing = ModelDrawing(row);
        if (drawing == null) return "";
        return "\n" + ModelCaption(drawing) + (view == null ? "" :
            "\nМодель на старте. Состояние — по полученным сведениям.");
    }

    private bool DrawModel(int index, Pose pose, bool stale, float spacing,
        out Rect2 bounds, out string caption)
    {
        bounds = default;
        caption = "";
        var point = MapPoint(pose.Position);
        // Overview remains symbolic; approach drawings are intentionally enlarged.
        // Their position, navigation, range and line of sight use the true model.
        if (zoom < 1.45f || !MapBounds.Grow(180).HasPoint(point)) return false;
        var row = roster[index];
        var drawing = ModelDrawing(row);
        if (drawing == null) return false;
        var sprite = mapModels.Get(episode, row.Vehicle, drawing);
        float longest = Math.Max(sprite.BoundsMetres.Size.X, sprite.BoundsMetres.Size.Y);
        float readable = Mathf.Lerp(34, 44, Math.Clamp((zoom - 1.45f) / 3, 0, 1)) * spacing;
        float pixelsPerMetre = Math.Max(ScaleM, readable / longest);
        var tint = stale ? Muted : Team(index);
        var mechanisms = view == null ? ImmutableArray<MechanismStatus>.Empty : row.Sample?.Mechanisms ?? [];
        var bearings = mapSignals.Directions.For(row.Vehicle);
        bounds = sprite.DrawMounted(mapCanvas, point, pose.Heading, pixelsPerMetre, drawing,
            mechanisms.AsSpan(), bearings, stale ? .58f : 1);

        // The team sign sits outside the paint. It stays north-up while the hull
        // turns, so circle/hexagon identity cannot be confused with a component.
        var badge = bounds.Position + new Vector2(3, 3);
        var marker = TeamPresentation.For(row.Side, TeamSides).Marker;
        TeamSymbols.Draw(mapCanvas, badge, 10, marker, AtlasUi.White);
        TeamSymbols.Draw(mapCanvas, badge, 8.5f, marker, tint);
        bounds = bounds.Merge(new Rect2(badge - Vector2.One * 10, Vector2.One * 20));
        modelPicks[row.Vehicle] = new(sprite, point, pose.Heading, pixelsPerMetre, badge, marker, drawing, mechanisms, bearings);

        float nose = sprite.BoundsMetres.End.X * pixelsPerMetre + 5;
        mapCanvas.DrawSetTransform(point, (float)pose.Heading);
        mapCanvas.DrawColoredPolygon([new(nose - 1, -4), new(nose + 8, 0), new(nose - 1, 4)], AtlasUi.White);
        mapCanvas.DrawColoredPolygon([new(nose, -2.5f), new(nose + 5.5f, 0), new(nose, 2.5f)], tint);
        mapCanvas.DrawSetTransform(Vector2.Zero);
        if (index == selected || stale)
        {
            float radius = Math.Max(22, Math.Max(bounds.Size.X, bounds.Size.Y) / 2 + 5);
            Ring(mapCanvas, point, radius, tint, stale);
            bounds = bounds.Merge(new Rect2(point - Vector2.One * radius, Vector2.One * radius * 2));
        }
        var envelope = bounds;
        foreach (var corner in new Vector2[] { new(nose - 1,-4),new(nose + 8,0),new(nose - 1,4) })
            envelope = envelope.Expand(point + corner.Rotated((float)pose.Heading));
        KeepMapUnitBounds(row.Vehicle, envelope);
        labels.Add(bounds);
        string name = drawing.Id.StartsWith("Парк · ", StringComparison.Ordinal) ? drawing.Id[7..] : drawing.Id;
        caption = (zoom < 4 ? name : MapSprite.Caption(drawing)) + (view == null ? "" : " · на старте");
        return true;
    }
}
