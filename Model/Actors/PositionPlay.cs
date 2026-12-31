using System.Text.Json.Serialization;

namespace Nrtk;

internal enum PositionRole { None, Contest, Scout, Support }

public sealed partial class ReferenceProgram
{
    // Only the opt-in program remembers its route progress. World state remains in the simulation.
    private sealed record PositionMemory(PositionRole Role, Point Sector, int Leg, Point Target,
        double BestM, long ProgressUs, long SampleUs, Report? Relayed = null, bool Detour = false)
    {
        [JsonIgnore] public bool Valid => Enum.IsDefined(Role) && Role != PositionRole.None && Leg >= 0 &&
            double.IsFinite(Sector.X + Sector.Y + Target.X + Target.Y + BestM) && BestM >= 0 &&
            ProgressUs >= 0 && SampleUs >= 0;
    }

    private static bool PositionFresh(ActorView view, long sample, long? received) =>
        sample <= received && received <= view.NowUs && view.NowUs - sample < view.Assignment!.MaxAgeUs;

    private static Contact? PositionContact(ActorView view, bool inboxOnly = false)
    {
        Contact? latest = null;
        void Consider(Contact? mark, long? received)
        {
            if (mark is { Environmental: false } && PositionFresh(view, mark.SampleUs, received) &&
                (latest == null || mark.SampleUs > latest.SampleUs)) latest = mark;
        }
        if (!inboxOnly)
        {
            Consider(view.Contact, view.ContactReceivedUs);
            foreach (var stream in view.Streams) Consider(stream.LastContact, stream.ContactReceivedUs);
        }
        foreach (var note in view.Inbox) Consider(note.Forwarded, note.ReceivedUs);
        return latest;
    }

    private static string? PreparePosition(ActorView view, ReferenceIntent intent, ref Memory memory)
    {
        if (!intent.PositionRoute || view.Objective is not { Contest.Kind: BattleKind.Position } objective ||
            view.Brief.Role is not (ActorRole.Operator or ActorRole.Onboard) || view.Settings?.Flight != null)
            return null;
        var sector = view.Assignment!.Destination;
        var self = view.Self;
        if (self == null || !PositionFresh(view, self.SampleUs, view.SelfReceivedUs) || !self.NavigationAvailable)
            return "Позиция · ожидаю сведения о своей машине";
        if (!self.Drive) return "Позиция · привод недоступен, маршрут сохраняется";

        var state = memory.Position;
        if (state == null || state.Role != intent.Position || state.Sector != sector)
            state = new(intent.Position, sector, 0, sector, self.Pose.Position.DistanceTo(sector),
                view.NowUs, self.SampleUs);

        double angle = Math.Atan2(sector.Y - objective.Center.Y, sector.X - objective.Center.X);
        Point Waypoint(int leg)
        {
            if (leg == 0) return sector;
            double radius = objective.RadiusM * (intent.Position switch
            {
                PositionRole.Scout => 1.15,
                PositionRole.Support => .75,
                _ => .4
            });
            double heading = angle + (leg - 1) * Math.PI / 2;
            return new(objective.Center.X + radius * Math.Cos(heading),
                objective.Center.Y + radius * Math.Sin(heading));
        }

        int leg = state.Leg;
        Point target = Waypoint(leg);
        double arrival = Math.Max(1, Math.Min(3, objective.RadiusM / 5));
        bool reached = self.Pose.Position.DistanceTo(target) <= arrival;
        if (reached && (leg == 0 || intent.Position == PositionRole.Scout)) target = Waypoint(++leg);
        if (reached && state.Detour) state = state with { Detour = false };

        string purpose = intent.Position switch
        {
            PositionRole.Scout => "Разведка · проверяю следующий сектор позиции",
            PositionRole.Support => "Поддержка · занимаю свой сектор позиции",
            _ => leg == 0 ? "Позиция · выхожу в назначенный сектор" : "Позиция · занимаю и удерживаю круг"
        };
        // A report supplies a place to investigate, never a personal firing observation.
        // When it expires, the public role waypoint is selected again on this very call.
        if (intent.Position != PositionRole.Scout && !state.Detour &&
            PositionContact(view, inboxOnly: intent.Position == PositionRole.Contest) is { } mark)
        {
            double distance = mark.Estimate.DistanceTo(objective.Center);
            double radius = objective.RadiusM * (intent.Position == PositionRole.Support ? 1.5 : .6);
            double scale = distance == 0 ? 1 : Math.Min(1, radius / distance);
            target = new(objective.Center.X + (mark.Estimate.X - objective.Center.X) * scale,
                objective.Center.Y + (mark.Estimate.Y - objective.Center.Y) * scale);
            // Fresh estimates wander within their stated error. Keep a useful accepted approach.
            if (target.DistanceTo(state.Target) <= Math.Max(arrival, mark.ErrorM)) target = state.Target;
            purpose = intent.Position == PositionRole.Support
                ? "Поддержка · проверяю свежую отметку, воздействую по своим наблюдениям"
                : "Позиция · встречаю отмеченного соперника внутри круга";
        }

        double remaining = self.Pose.Position.DistanceTo(target);
        bool changed = target != state.Target;
        bool telemetryGap = self.SampleUs - state.SampleUs >= view.Assignment.MaxAgeUs;
        if (changed || telemetryGap || remaining + 1 < state.BestM)
            state = state with { Target = target, BestM = remaining, ProgressUs = view.NowUs };
        // Missing telemetry or a disabled drive cannot prove that an ordinary route is obstructed.
        // Only successive fresh samples of an enabled machine can trigger another public approach.
        bool stalled = !changed && self.SampleUs > state.SampleUs && remaining > arrival &&
            view.NowUs - state.ProgressUs >= Math.Max(view.Assignment.MaxAgeUs * 2, view.DecisionIntervalUs * 6);
        if (stalled)
        {
            leg = Math.Max(2, leg + 1);
            target = Waypoint(leg);
            state = state with { Target = target, BestM = self.Pose.Position.DistanceTo(target),
                ProgressUs = view.NowUs, Detour = true };
            purpose = "Позиция · нет продвижения, проверяю другой подход к кругу";
        }
        else if (state.Detour) purpose = "Позиция · проверяю другой подход к кругу";
        state = state with { Leg = leg, SampleUs = self.SampleUs };
        memory = memory with { Position = state };
        intent.PositionDestination(target);
        return purpose;
    }

    private static string? RelayPosition(ActorView view, ReferenceIntent intent, List<ActorAction> actions,
        ref Memory memory)
    {
        if (!intent.PositionRoute || intent.Position != PositionRole.Contest || memory.Position == null ||
            view.Objective?.Contest?.Kind != BattleKind.Position || PositionContact(view, inboxOnly: true) is not { } mark)
            return null;

        // The lead knows teammates through delivered telemetry and ordinary function notices.
        // A broken or exhausted first candidate does not prevent another teammate responding.
        var candidates = from peer in view.Peers
            let state = peer.State
            where state.Drive && state.Payload && state.Charges > 0 && state.NavigationAvailable &&
                PositionFresh(view, state.SampleUs, peer.ReceivedUs)
            from drive in view.Controls
            where drive.Vehicle == state.Vehicle && drive.Function == FunctionKind.Drive &&
                drive.Actor != null && drive.Actor != view.Actor && CanSend(view, drive.Actor) &&
                view.Controls.Any(c => c.Vehicle == state.Vehicle && c.Function == FunctionKind.Payload && c.Actor == drive.Actor)
            orderby state.Pose.Position.DistanceTo(mark.Estimate), drive.Actor
            select drive.Actor;
        string? to = candidates.FirstOrDefault();
        if (to == null) return "Координация · нет свежих сведений о готовом напарнике";
        if (memory.Position.Relayed is { } sent && sent.Address == to && sent.Contact.Source == mark.Source &&
            mark.SampleUs - sent.Contact.SampleUs < view.Assignment!.MaxAgeUs / 2)
            return null;
        actions.Add(new() { Send = new(to, "Поддержка позиции · свежая отметка разведки", mark) });
        memory = memory with { Position = memory.Position with { Relayed = new(to, mark) } };
        return $"Координация · передаю отметку готовому напарнику {to}";
    }
}
