using Godot;

namespace Nrtk;

internal enum MapSignalKind { Shot, Loss, Impact }
internal sealed record MapSignal(MapSignalKind Kind, long ReceivedUs, long ObservedUs, long UntilUs,
    Point? At, double ErrorM = 0, double Heading = 0, int? Sector = null, bool Classified = false);
internal sealed record MapResearchSignal(BattleAction Action, long UntilUs);

// This UI cache consumes delivered values only. Changing the episode or viewpoint
// establishes a baseline, so opening a save or returning to an actor cannot replay cues.
internal sealed class MapSignalFeed
{
    private Episode? owner;
    private string? actor;
    private long lastUs, researchNumber;
    private readonly Dictionary<string, Telemetry> samples = [];
    private readonly Dictionary<string, long> streams = [];
    internal readonly List<MapSignal> Player = [];
    internal readonly List<MapResearchSignal> Research = [];

    private static long Hold(Episode run) => (long)(2_400_000 * Math.Clamp(run.Speed, 1, 4));

    internal void Read(Episode run, ActorView? view)
    {
        bool reset = !ReferenceEquals(owner, run) || actor != view?.Actor || run.NowUs < lastUs;
        owner = run;
        actor = view?.Actor;
        lastUs = run.NowUs;
        if (reset)
        {
            samples.Clear();
            streams.Clear();
            Player.Clear();
            Research.Clear();
            researchNumber = view == null ? run.ResearchActions.LastOrDefault()?.Number ?? 0 : 0;
        }
        Player.RemoveAll(c => run.NowUs >= c.UntilUs);
        Research.RemoveAll(c => run.NowUs >= c.UntilUs);
        if (view == null)
        {
            foreach (var action in run.ResearchActions)
                if (action.Number > researchNumber)
                {
                    Research.Add(new(action, run.NowUs + Hold(run)));
                    researchNumber = action.Number;
                }
            if (Research.Count > 128) Research.RemoveRange(0, Research.Count - 128);
            return;
        }
        foreach (var (sample, receivedUs) in view.Peers.Select(p => (p.State, p.ReceivedUs))
                     .Concat(view.Self is { } self ? [(self, view.SelfReceivedUs!.Value)] : []))
        {
            bool fresh = run.NowUs - sample.SampleUs < view.Assignment!.MaxAgeUs;
            if (!reset && fresh && samples.TryGetValue(sample.Vehicle, out var previous) && sample.Sequence > previous.Sequence)
            {
                if (BattlePresentation.ConfirmedRelease(previous, sample) is { } shot)
                    Player.Add(new(MapSignalKind.Shot, receivedUs, shot.TimeUs, receivedUs + Hold(run),
                        shot.Pose.Position, shot.ErrorM, shot.Pose.Heading));
                bool loss = previous.Drive && !sample.Drive && sample.Ground != GroundOrder.Off ||
                    previous.Camera && !sample.Camera || previous.Payload && !sample.Payload && sample.Charges > 0;
                if (loss && sample.NavigationAvailable)
                    Player.Add(new(MapSignalKind.Loss, receivedUs, sample.SampleUs, receivedUs + Hold(run),
                        sample.Pose.Position, sample.ErrorM));
            }
            samples[sample.Vehicle] = sample;
        }
        foreach (var stream in view.Streams)
        {
            var slice = stream.Slice;
            bool changed = !streams.TryGetValue(slice.Source, out long sequence) || sequence < slice.Sequence;
            streams[slice.Source] = slice.Sequence;
            if (reset || !changed || run.NowUs - stream.ReceivedUs >= Hold(run)) continue;
            foreach (var observation in slice.Observations.Where(o => o.Environmental &&
                         o.Channel is SensorChannel.Sound or SensorChannel.Vibration)
                         .DistinctBy(o => (o.SampleUs, o.Area, o.Sector)))
            {
                Point? at = observation.Area?.Estimate;
                if (at == null && observation.Sector != null && samples.TryGetValue(slice.Source, out var source) &&
                    source.NavigationAvailable && source.SampleUs == observation.SampleUs)
                    at = source.Pose.Position;
                Player.Add(new(MapSignalKind.Impact, stream.ReceivedUs, observation.SampleUs,
                    stream.ReceivedUs + Hold(run), at, observation.Area?.ErrorM ?? 0,
                    Sector: observation.Sector, Classified: observation.Type == "Удар"));
            }
        }
        if (Player.Count > 64) Player.RemoveRange(0, Player.Count - 64);
    }
}

public partial class Battle
{
    private readonly MapSignalFeed mapSignals = new();
    private readonly Dictionary<string, MachineCondition> mapConditions = [];
    private long conditionUs = -1;
    private Episode? conditionEpisode;
    private static readonly Color ShotGold = new("ffc654"), ImpactOrange = new("f39243"), OutageBlue = new("62ced4");

    private void DrawMapActionSignals()
    {
        mapSignals.Read(episode, view);
        if (view == null) DrawResearchSignals();
        else DrawReportedSignals();
    }

    private float SignalPhase(long since, long until) =>
        Mathf.Clamp((float)(episode.NowUs - since) / Math.Max(1, until - since), 0, 1);

    private void Gleam(Vector2 at, float heading, float phase, bool reported, Color tint)
    {
        float glow = 1 - phase;
        var tip = at + Vector2.FromAngle(heading) * 16;
        mapCanvas.DrawCircle(tip, 11 + 6 * phase, new Color(tint, .13f * glow), true, -1, true);
        for (int i = 0; i < 4; i++)
        {
            float angle = heading + Mathf.Pi / 2 * i;
            var ray = Vector2.FromAngle(angle);
            mapCanvas.DrawLine(tip + ray * 3, tip + ray * (9 - 4 * phase), new Color(tint, glow), 2, true);
        }
        mapCanvas.DrawCircle(tip, 2.5f, new Color("fff4d4", glow), true, -1, true);
        mapCanvas.DrawArc(at, 22 + phase * 9, heading - .7f, heading + .7f, 12,
            new Color(tint, glow * .8f), 2, true);
        if (reported && phase < .8f) SignalTag(at + new Vector2(0, -36), "выстрел · по снимку", tint, glow);
    }

    private void ImpactPulse(Vector2 at, float phase, Color tint, bool uncertain)
    {
        float alpha = 1 - phase;
        mapCanvas.DrawCircle(at, 9 + phase * 8, new Color(tint, .18f * alpha), true, -1, true);
        float radius = 12 + 24 * phase;
        if (uncertain)
            for (int i = 0; i < 8; i++)
                mapCanvas.DrawArc(at, radius, i * Mathf.Tau / 8, (i + .6f) * Mathf.Tau / 8, 6,
                    new Color(tint, alpha), 1.5f, true);
        else mapCanvas.DrawArc(at, radius, 0, Mathf.Tau, 32, new Color(tint, alpha), 2, true);
        for (int i = 0; !uncertain && i < 6; i++)
        {
            var ray = Vector2.FromAngle(i * Mathf.Tau / 6 + .3f);
            mapCanvas.DrawLine(at + ray * (3 + phase * 4), at + ray * (8 + phase * 12),
                new Color(tint, alpha * .8f), 1.5f, true);
        }
    }

    private void SignalTag(Vector2 center, string text, Color tint, float alpha = 1)
    {
        float width = AtlasUi.Bold.GetStringSize(text, fontSize: 12).X + 12;
        var box = new Rect2(center - new Vector2(width / 2, 10), new(width, 20));
        if (!MapBounds.Encloses(box) || labels.Any(r => r.Intersects(box))) return;
        mapCanvas.DrawRect(box, new Color(AtlasUi.Deep, .85f * alpha));
        mapCanvas.DrawString(AtlasUi.Bold, box.Position + new Vector2(6, 14), text, fontSize: 12,
            modulate: new Color(tint, alpha));
        labels.Add(box.Grow(2));
    }

    private void DrawReportedSignals()
    {
        bool unlocated = false, classified = false;
        foreach (var cue in mapSignals.Player)
        {
            float phase = SignalPhase(cue.ReceivedUs, cue.UntilUs);
            bool stale = Stale(cue.ObservedUs);
            Color tint = stale ? Muted : cue.Kind == MapSignalKind.Shot ? ShotGold : ImpactOrange;
            if (cue.At is not { } position)
            {
                unlocated = true;
                classified |= cue.Classified;
                continue;
            }
            if (!MapBounds.Grow(40).HasPoint(MapPoint(position))) continue;
            var at = MapPoint(position);
            if (cue.ErrorM > 0) Plane.Region(position, cue.ErrorM, new Color(tint, .08f * (1 - phase)));
            if (cue.Kind == MapSignalKind.Shot)
            {
                Gleam(at, (float)cue.Heading, phase, true, tint);
            }
            else if (cue.Kind == MapSignalKind.Loss)
            {
                ImpactPulse(at, phase, tint, true);
                SignalTag(at + new Vector2(0, -36), stale ? "архив состояния" : "система недоступна", tint, 1 - phase);
            }
            else if (cue.Sector is { } sector)
            {
                float angle = sector * Mathf.Tau / 8;
                mapCanvas.DrawArc(at, 26 + 17 * phase, angle - Mathf.Pi / 8, angle + Mathf.Pi / 8,
                    14, new Color(tint, 1 - phase), 3, true);
            }
            else
            {
                ImpactPulse(at, phase, tint, true);
                string kind = cue.Classified ? "удар" : "звук";
                SignalTag(at + new Vector2(0, -36), kind + (stale ? " · старый замер" : " · оценка района"), tint, 1 - phase);
            }
        }
        if (unlocated)
            SignalTag(new(MapBounds.Size.X / 2, MapBounds.Size.Y - 66),
                (classified ? "Удар" : "Звук") + " · место неизвестно", ImpactOrange);
        foreach (var row in roster)
        {
            if (row.Sample is not { } sample || !sample.NavigationAvailable || row.Position is not { } position ||
                !MapBounds.Grow(20).HasPoint(MapPoint(position))) continue;
            bool loss = sample.HasPayload && sample.Charges > 0 && !sample.Payload ||
                !sample.Drive && sample.Ground is not (null or GroundOrder.Off) ||
                !sample.Camera && sample.Devices.Any(d => d.Function == FunctionKind.Camera && d.Enabled);
            if (loss) ConditionMark(MapPoint(position), "!", Stale(sample.SampleUs) ? Muted : ImpactOrange);
        }
    }

    private void DrawResearchSignals()
    {
        var impacts = new HashSet<(long Command, Transform3? At)>();
        foreach (var cue in mapSignals.Research)
        {
            var action = cue.Action;
            float phase = SignalPhase(action.TimeUs, cue.UntilUs);
            var from = MapPoint(new(action.Origin.X, action.Origin.Y));
            if (action.Kind == BattleActionKind.Release)
            {
                if (action.DueUs > action.TimeUs)
                {
                    var to = MapPoint(action.Aim);
                    float progress = Mathf.Clamp((float)(episode.NowUs - action.TimeUs) /
                        (action.DueUs - action.TimeUs), 0, 1);
                    var head = from.Lerp(to, progress);
                    if (from.DistanceTo(head) > 20)
                        mapCanvas.DrawLine(from.MoveToward(head, 16), head,
                            new Color(ShotGold, .55f * (1 - phase)), 2, true);
                    if (progress < 1) mapCanvas.DrawCircle(head, 3, ShotGold, true, -1, true);
                }
                if (MapBounds.Grow(30).HasPoint(from)) Gleam(from,
                    (MapPoint(action.Aim) - from).Angle(), phase, false, ShotGold);
                continue;
            }
            var effect = action.Effect!;
            if (!impacts.Add((action.CommandId, effect.At))) continue;
            if (effect.At is { } location)
            {
                var at = MapPoint(new(location.X, location.Y));
                if (!MapBounds.Grow(40).HasPoint(at)) continue;
                bool outage = effect.After is { Durability: > 0 } after &&
                    after.OutageUntilUs > (effect.Before?.OutageUntilUs ?? 0);
                bool miss = action.Kind == BattleActionKind.Miss;
                Color tint = outage || action.Kind == BattleActionKind.Area ? OutageBlue : miss ? ShotGold : ImpactOrange;
                ImpactPulse(at, phase, tint, miss);
                if (outage) SignalTag(at + new Vector2(0, -36), "временный отказ", tint, 1 - phase);
                else if (miss) SignalTag(at + new Vector2(0, -36), "пустая точка", tint, 1 - phase);
            }
            else if (action.Kind == BattleActionKind.Miss)
                SignalTag(from + new Vector2(0, -36), effect.Miss == EffectMiss.Obstructed ? "преграда" : "промах", ShotGold, 1 - phase);
        }
        if (!ReferenceEquals(conditionEpisode, episode) || conditionUs != episode.NowUs)
        {
            mapConditions.Clear();
            conditionEpisode = episode;
            conditionUs = episode.NowUs;
        }
        foreach (var machine in machines)
        {
            var at = MapPoint(machine.Pose.Position);
            if (!MapBounds.Grow(24).HasPoint(at)) continue;
            if (!mapConditions.TryGetValue(machine.Vehicle, out var state))
                mapConditions[machine.Vehicle] = state = episode.ResearchCondition(machine.Vehicle);
            if (state.Destroyed) ConditionMark(at, "×", Red);
            else
            {
                if (state.DamagedParts > 0) ConditionMark(at, "!", Red);
                if (state.OutageUntilUs > episode.NowUs)
                    ConditionMark(at, "ϟ", OutageBlue, state.DamagedParts > 0 ? new(-18, 16) : null);
            }
            if (state.HullFraction is > 0 and < 1)
            {
                var bar = new Rect2(at + new Vector2(-14, 22), new(28, 4));
                mapCanvas.DrawRect(bar.Grow(1), AtlasUi.Deep);
                mapCanvas.DrawRect(bar, new Color("e4d2c0"));
                mapCanvas.DrawRect(new(bar.Position, new(28 * (float)state.HullFraction, 4)), Red);
            }
        }
    }

    private void ConditionMark(Vector2 at, string text, Color tint, Vector2? offset = null)
    {
        var badge = at + (offset ?? new Vector2(18, 16));
        mapCanvas.DrawCircle(badge, 8, AtlasUi.Deep, true, -1, true);
        mapCanvas.DrawArc(badge, 8, 0, Mathf.Tau, 24, tint, 1.5f, true);
        mapCanvas.DrawString(AtlasUi.Bold, badge + new Vector2(-5, 5), text,
            HorizontalAlignment.Center, 10, 14, tint);
    }
}
