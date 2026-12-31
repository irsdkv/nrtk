namespace Nrtk;

// A bounded visual memory of confirmed fire. Targets come only from actual
// researcher releases or this actor's own typed, matched outgoing command.
internal sealed class MapShotDirections
{
    private const int Limit = 128, ReadLimit = 256;
    private readonly Dictionary<long, Command> requests = [];
    private readonly Dictionary<string, Dictionary<string, double>> angles = [];
    private readonly List<(string Vehicle, string Part, long UntilUs)> active = [];
    private readonly List<long> expired = [];
    private int cursor;

    public IReadOnlyDictionary<string, double>? For(string vehicle) => angles.GetValueOrDefault(vehicle);

    public void Read(Episode run, ActorView? view, bool reset)
    {
        if (reset)
        {
            requests.Clear(); angles.Clear(); active.Clear(); cursor = 0;
        }
        for (int i = active.Count - 1; i >= 0; i--)
            if (run.NowUs >= active[i].UntilUs) Remove(i);
        if (view == null) return;
        var events = run.EventsFor(view.Actor);
        // Opening a role examines only a short typed tail; subsequent reads
        // consume new entries once, including retries without rescanning history.
        cursor = Math.Max(cursor, events.Count - ReadLimit);
        for (; cursor < events.Count; cursor++)
        {
            if (events[cursor].Request is not { Function: FunctionKind.Payload,
                Mechanical: null, Remote: null, Sensor: null } command ||
                command.Actor != view.Actor || command.IssuedUs > run.NowUs) continue;
            requests[Message.Number(command.Id)] = command;
            if (requests.Count > Limit)
            {
                long oldest = 0, first = long.MaxValue;
                foreach (var pair in requests)
                    if (pair.Value.IssuedUs < first) { first = pair.Value.IssuedUs; oldest = pair.Key; }
                requests.Remove(oldest);
            }
        }
        expired.Clear();
        long maxAge = view.Assignment?.MaxAgeUs ?? Episode.ActionVisibilityUs;
        foreach (var pair in requests)
            if (run.NowUs - pair.Value.ExpiresUs > maxAge) expired.Add(pair.Key);
        foreach (long id in expired) requests.Remove(id);
    }

    public void Released(BattleAction action, long untilUs)
    {
        if (action.Kind != BattleActionKind.Release || action.Part == null) return;
        double x = action.Aim.X - action.Origin.X, y = action.Aim.Y - action.Origin.Y;
        if (x != 0 || y != 0) Set(action.Source, action.Part, Math.Atan2(y, x), untilUs);
    }

    public void Reported(Episode run, ActorView view, Telemetry before, Telemetry after, long untilUs)
    {
        if (untilUs <= run.NowUs || after.LastResult is not { } result || !requests.TryGetValue(result.CommandId, out var intent)) return;
        var drawing = run.KnownMapDrawing(view.Actor, after.Vehicle);
        if (drawing == null || !TryReported(view.Actor, intent, before, after, drawing, out double heading)) return;
        Set(after.Vehicle, result.Part!, heading, untilUs);
        requests.Remove(result.CommandId);
    }

    internal static bool TryReported(string actor, Command intent, Telemetry before, Telemetry after,
        MapDrawing drawing, out double heading)
    {
        heading = 0;
        if (BattlePresentation.ConfirmedRelease(before, after) is not { } shot ||
            after.LastResult is not { } result || intent.Actor != actor || intent.Vehicle != after.Vehicle ||
            intent.Function != FunctionKind.Payload || Message.Number(intent.Id) != result.CommandId ||
            intent.IssuedUs > shot.TimeUs || intent.ExpiresUs < shot.TimeUs ||
            intent.Part != null && intent.Part != shot.Part || intent.Load != null && intent.Load != shot.Load) return false;
        MapPart? part = null;
        foreach (var p in drawing.Parts) if (p.Id == shot.Part) { part = p; break; }
        if (part == null || !part.Installed ||
            (part.PayloadKinds & (MapPayloadKind.Point | MapPayloadKind.Area)) == 0 ||
            (part.PayloadKinds & (MapPayloadKind.SingleUse | MapPayloadKind.Drop | MapPayloadKind.Clearance |
                MapPayloadKind.Light | MapPayloadKind.Obscurant)) != 0) return false;
        var local = MapJointPose.Part(drawing, part, after.Mechanisms.AsSpan());
        var origin = new Transform3(shot.Pose.Position.X, shot.Pose.Position.Y, 0, shot.Pose.Heading).Then(local);
        double x = intent.Target.X - origin.X, y = intent.Target.Y - origin.Y;
        if (x == 0 && y == 0) return false;
        heading = Math.Atan2(y, x);
        return true;
    }

    private void Set(string vehicle, string part, double heading, long untilUs)
    {
        int index = active.FindIndex(a => a.Vehicle == vehicle && a.Part == part);
        if (index >= 0) active[index] = (vehicle, part, untilUs);
        else active.Add((vehicle, part, untilUs));
        if (!angles.TryGetValue(vehicle, out var parts)) angles[vehicle] = parts = [];
        parts[part] = heading;
        if (active.Count > Limit) Remove(0);
    }

    private void Remove(int index)
    {
        var old = active[index]; active.RemoveAt(index);
        var parts = angles[old.Vehicle]; parts.Remove(old.Part);
        if (parts.Count == 0) angles.Remove(old.Vehicle);
    }
}

internal static class MapJointPose
{
    public static Transform3 Part(MapDrawing drawing, MapPart part, ReadOnlySpan<MechanismStatus> mechanisms) =>
        part.Parent is { } parent ? Adjust(drawing, part.Pose, parent, mechanisms) : part.Pose;

    public static Transform3 Adjust(MapDrawing drawing, Transform3 frame, string ancestor,
        ReadOnlySpan<MechanismStatus> mechanisms)
    {
        // Innermost adjustment first. Outer pivots carry the complete branch.
        for (string? id = ancestor; id != null;)
        {
            MapPart? node = null;
            foreach (var part in drawing.Parts) if (part.Id == id) { node = part; break; }
            if (node == null) throw new ArgumentException($"Нет части «{id}».");
            if (node.JointAxis == JointAxis.Yaw)
                foreach (var state in mechanisms)
                {
                    if (state.Part != node.Id || state.Joint?.Axis != JointAxis.Yaw) continue;
                    double delta = state.Offset - node.JointOffset;
                    var (s, c) = Math.SinCos(delta);
                    double x = frame.X - node.Pose.X, y = frame.Y - node.Pose.Y;
                    frame = frame with { X = node.Pose.X + c * x - s * y,
                        Y = node.Pose.Y + s * x + c * y, Yaw = frame.Yaw + delta };
                    break;
                }
            id = node.Parent;
        }
        return frame;
    }
}
