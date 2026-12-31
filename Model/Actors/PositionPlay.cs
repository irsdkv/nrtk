using System.Text.Json.Serialization;

namespace Nrtk;

internal enum PositionRole { None, Contest, Scout, Support }

public sealed partial class ReferenceProgram
{
    private sealed record SurveyMemory(Point Home, long EnergyUj, long SampleUs, bool Holding = false,
        bool Returning = false)
    {
        [JsonIgnore] public bool Valid => double.IsFinite(Home.X + Home.Y) && EnergyUj >= 0 && SampleUs >= 0;
    }

    // Only the opt-in program remembers its route progress. World state remains in the simulation.
    private sealed record PositionMemory(PositionRole Role, Point Sector, int Leg, Point Target,
        double BestM, long ProgressUs, long SampleUs, Report? Relayed = null, bool Detour = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SurveyMemory? Survey = null)
    {
        [JsonIgnore] public bool Valid => Enum.IsDefined(Role) && Role != PositionRole.None && Leg >= 0 &&
            double.IsFinite(Sector.X + Sector.Y + Target.X + Target.Y + BestM) && BestM >= 0 &&
            ProgressUs >= 0 && SampleUs >= 0 && (Survey == null || Survey.Valid);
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
        if (intent.PositionRoute && intent.Position == PositionRole.Scout && view.Settings?.Flight != null)
            return PrepareSurvey(view, intent, ref memory);
        if (!intent.PositionRoute || view.Objective is not { Contest.Kind: BattleKind.Position or BattleKind.Endurance } objective ||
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
                _ => .7
            });
            // Ground teammates keep their assigned arrival lanes, including a stalled-route retry.
            // Only reconnaissance sweeps through the other sectors of the public circle.
            double heading = angle + (intent.Position == PositionRole.Scout ? (leg - 1) * Math.PI / 2 :
                leg > 1 ? (leg % 2 == 0 ? .12 : -.12) : 0);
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
            PositionRole.Support => !self.Payload || self.Charges <= 0
                ? "Поддержка · воздействие недоступно, удерживаю свой сектор"
                : "Поддержка · занимаю свой сектор позиции",
            _ => leg == 0 ? "Позиция · выхожу в назначенный сектор" : "Позиция · занимаю и удерживаю круг"
        };
        // A report supplies a place to investigate, never a personal firing observation.
        // When it expires, the public role waypoint is selected again on this very call.
        if (leg > 0 && intent.Position != PositionRole.Scout && !state.Detour &&
            intent.UsePayload && self.Payload && self.Charges > 0 &&
            PositionContact(view, inboxOnly: intent.Position == PositionRole.Contest) is { } mark)
        {
            // A report changes the actor's local observation position, not a shared rendezvous.
            // Retain room for other assigned sectors instead of driving onto the reported machine.
            Point lane = Waypoint(1);
            double distance = mark.Estimate.DistanceTo(lane);
            double scale = distance == 0 ? 0 : Math.Min(1, objective.RadiusM * .05 / distance);
            target = new(lane.X + (mark.Estimate.X - lane.X) * scale,
                lane.Y + (mark.Estimate.Y - lane.Y) * scale);
            // Fresh estimates wander within their stated error. Keep a useful accepted approach.
            if (target.DistanceTo(state.Target) <= Math.Max(arrival, mark.ErrorM)) target = state.Target;
            purpose = intent.Position == PositionRole.Support
                ? "Поддержка · уточняю обзор отметки из своего сектора"
                : "Позиция · встречаю отмеченного соперника в своём секторе";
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

    private static string? PrepareSurvey(ActorView view, ReferenceIntent intent, ref Memory memory)
    {
        var self = view.Self;
        if (view.Brief.Role is not (ActorRole.Operator or ActorRole.Onboard) ||
            view.Settings?.Flight is not { Mode: AirMode.Hover } plan)
            return null;
        if (self?.Flight == null || !PositionFresh(view, self.SampleUs, view.SelfReceivedUs) ||
            !self.NavigationAvailable || self.AltitudeM == null)
            return "Воздушная разведка · ожидаю сведения о полёте";
        if (self.Flight.Landed || self.Flight.Mode == null && self.Flight.Outcome != null || !self.Drive)
            return "Воздушная разведка · полёт завершён или недоступен";

        var sector = view.Assignment!.Destination;
        var state = memory.Position;
        if (state?.Survey == null || state.Sector != sector)
            state = new(PositionRole.Scout, sector, 0, sector, self.Pose.Position.DistanceTo(sector),
                view.NowUs, self.SampleUs, Survey: new(self.Pose.Position, self.EnergyUj, self.SampleUs));
        var survey = state.Survey!;
        // Estimate only from this aircraft's delivered energy samples. No capacity or world lookup.
        bool returning = survey.Returning || !self.Camera;
        if (self.SampleUs > survey.SampleUs && self.EnergyUj < survey.EnergyUj)
        {
            double draw = (survey.EnergyUj - self.EnergyUj) * 1e6 / (self.SampleUs - survey.SampleUs);
            double returnSeconds = self.Pose.Position.DistanceTo(survey.Home) / Math.Max(1, plan.Speed) +
                Math.Max(0, self.AltitudeM.Value) / Math.Max(1, Math.Abs(plan.Climb)) +
                view.Assignment.MaxAgeUs / 1e6;
            returning |= self.EnergyUj <= draw * returnSeconds;
        }

        int leg = state.Leg;
        double arrival = Math.Max(2, plan.Speed * view.DecisionIntervalUs / 1e6 + self.ErrorM);
        bool useful = view.Contact is { Environmental: false } contact &&
            PositionFresh(view, contact.SampleUs, view.ContactReceivedUs);
        string purpose;
        Point target;
        if (returning)
        {
            target = survey.Home;
            purpose = self.Camera ? "Воздушная разведка · запас на возвращение, иду на посадку"
                : "Воздушная разведка · наблюдение недоступно, возвращаюсь";
        }
        else if (useful)
        {
            target = survey.Holding ? state.Target : self.Pose.Position;
            purpose = "Воздушная разведка · сохраняю обзор и передаю наблюдения";
        }
        else
        {
            bool reached = self.Pose.Position.DistanceTo(state.Target) <= arrival;
            if (survey.Holding || reached) leg++;
            double radius = Math.Max(8, sector.DistanceTo(survey.Home) / 4);
            double heading = Math.Atan2(sector.Y - survey.Home.Y, sector.X - survey.Home.X) +
                (leg - 1) * Math.PI / 2;
            target = leg == 0 ? sector : new(sector.X + radius * Math.Cos(heading),
                sector.Y + radius * Math.Sin(heading));
            purpose = leg == 0 ? "Воздушная разведка · выхожу к своему участку"
                : "Воздушная разведка · отметок нет, проверяю соседний обзор";
        }
        survey = survey with { EnergyUj = self.EnergyUj, SampleUs = self.SampleUs,
            Holding = useful && !returning, Returning = returning };
        memory = memory with { Position = state with { Target = target, Leg = leg, Survey = survey } };
        intent.PositionDestination(target);
        return purpose;
    }

    private static string? RelayPosition(ActorView view, ReferenceIntent intent, List<ActorAction> actions,
        ref Memory memory)
    {
        if (!intent.PositionRoute || intent.Position != PositionRole.Contest || memory.Position == null ||
            view.Objective?.Contest?.Kind is not (BattleKind.Position or BattleKind.Endurance) ||
            PositionContact(view, inboxOnly: true) is not { } mark)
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
