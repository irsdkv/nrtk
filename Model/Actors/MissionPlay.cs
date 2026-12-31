using System.Text.Json.Serialization;

namespace Nrtk;

internal enum MissionRole { None, Courier, Escort, Interceptor, Hunter, Survivor }

public sealed partial class ReferenceProgram
{
    private sealed record MissionMemory(MissionRole Role, Point Target,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Contact? Searched = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Searching = false)
    {
        [JsonIgnore] public bool Valid => Enum.IsDefined(Role) && Role != MissionRole.None &&
            double.IsFinite(Target.X) && double.IsFinite(Target.Y) && (!Searching || Searched != null) &&
            (Searched == null || !string.IsNullOrWhiteSpace(Searched.Source) && Searched.SampleUs >= 0 &&
                double.IsFinite(Searched.Estimate.X) && double.IsFinite(Searched.Estimate.Y) &&
                double.IsFinite(Searched.ErrorM) && Searched.ErrorM >= 0);
    }

    private static string? PrepareMission(ActorView view, ReferenceIntent intent, ref Memory memory)
    {
        if (!intent.MissionRoute || intent.Mission is not (MissionRole.Courier or MissionRole.Escort or MissionRole.Interceptor) ||
            view.Brief.Role is not (ActorRole.Operator or ActorRole.Onboard) ||
            view.Settings?.Flight != null)
            return null;
        if (view.Objective == null) return "Флаг · вводные задачи не получены";
        if (view.Objective is not { Contest.Kind: BattleKind.Flag } goal) return null;
        var self = view.Self;
        if (self == null || !PositionFresh(view, self.SampleUs, view.SelfReceivedUs) || !self.NavigationAvailable)
            return "Флаг · ожидаю сведения о своей машине";
        if (!self.Drive) return "Флаг · привод недоступен";
        var flag = goal.Contest!;
        Point sector = view.Assignment!.Destination;
        Point target = sector;
        string purpose;
        if (intent.Mission == MissionRole.Courier)
        {
            bool eligible = flag.Attacking && goal.Vehicles.Contains(view.Assignment.Vehicle);
            if (eligible && flag.Carrying && flag.Home is { } home)
            {
                target = home;
                purpose = "Доставка · получен свой сигнал флага, возвращаюсь на базу";
            }
            else if (eligible && flag.Progress.DroppedAt is { } drop)
            {
                // Keep the courier's authored approach side while entering the public recovery circle.
                double distance = sector.DistanceTo(goal.Center);
                double scale = distance == 0 ? 0 : Math.Min(1, goal.RadiusM * .5 / distance);
                target = new(drop.X + (sector.X - goal.Center.X) * scale,
                    drop.Y + (sector.Y - goal.Center.Y) * scale);
                purpose = "Доставка · подбираю флаг в известном месте потери";
            }
            else purpose = !eligible ? "Доставка · машина не назначена получателем флага"
                : flag.Progress.Flag == FlagState.Carried ? "Доставка · держу свой подход, флаг у другого носителя"
                : "Доставка · выхожу по своему подходу к флагу";
        }
        else
        {
            string role = intent.Mission == MissionRole.Escort ? "Сопровождение" : "Перехват";
            Point? observed = flag.Progress.DroppedAt;
            var mark = intent.UsePayload && self.Payload && self.Charges > 0 ? PositionContact(view) : null;
            observed ??= mark?.Estimate;
            if (observed is { } point)
            {
                double distance = sector.DistanceTo(point);
                double scale = distance == 0 ? 0 : Math.Min(1, goal.RadiusM / distance);
                target = new(sector.X + (point.X - sector.X) * scale, sector.Y + (point.Y - sector.Y) * scale);
                if (memory.Mission is { } prior && prior.Role == intent.Mission &&
                    prior.Target.DistanceTo(target) <= Math.Max(2, mark?.ErrorM ?? self.ErrorM)) target = prior.Target;
                purpose = observed == flag.Progress.DroppedAt ? $"{role} · прикрываю открытое место потери из своего сектора"
                    : $"{role} · проверяю полученную отметку из своего сектора";
            }
            else purpose = flag.Progress.Flag == FlagState.Carried
                ? $"{role} · держу свой участок, положение носителя неизвестно"
                : $"{role} · держу заданный участок пути";
        }
        memory = memory with { Mission = new(intent.Mission, target) };
        intent.PositionDestination(target);
        return purpose;
    }

    private static string? PrepareElimination(ActorView view, ReferenceIntent intent, ref Memory memory)
    {
        if (!intent.MissionRoute || intent.Mission is not (MissionRole.Hunter or MissionRole.Survivor) ||
            view.Brief.Role is not (ActorRole.Operator or ActorRole.Onboard) || view.Settings?.Flight != null ||
            view.Objective?.Contest?.Kind != BattleKind.Elimination)
            return null;
        string role = intent.Mission == MissionRole.Hunter ? "Поиск" : "Сохранение";
        var self = view.Self;
        if (self == null || !PositionFresh(view, self.SampleUs, view.SelfReceivedUs) || !self.NavigationAvailable)
            return $"{role} · ожидаю сведения о своей машине";
        if (!self.Drive) return $"{role} · привод недоступен";
        Point route = intent.Destination;
        intent.MissionDestination(route);
        if (intent.Mission == MissionRole.Survivor)
            return "Сохранение · иду по заданному маршруту, чужие отметки его не меняют";

        var state = memory.Mission is { Role: MissionRole.Hunter } prior ? prior : new(MissionRole.Hunter, route);
        bool ready = intent.UsePayload && self.Payload && self.Charges > 0 &&
            view.Controls.Any(c => c.Vehicle == view.Assignment!.Vehicle && c.Function == FunctionKind.Payload &&
                c.Actor == view.Actor) &&
            Allowed(view, new(view.Actor, PermissionKind.Candidate, view.Assignment!.Vehicle, FunctionKind.Payload));
        var mark = ready ? PositionContact(view) : null;
        Point own = self.Pose.Position;
        if (ready && view.Contact is { Environmental: false } personal && personal.Source == view.Assignment!.Vehicle &&
            PositionFresh(view, personal.SampleUs, view.ContactReceivedUs))
        {
            intent.MissionDestination(own);
            return "Поиск · наблюдаю соперника сам, применяю доступную нагрузку";
        }
        bool reached = own.DistanceTo(state.Target) <= Math.Max(1, self.ErrorM);
        // Finish one local investigation. New samples of the same place cannot hold the search forever.
        if (state.Searching && (reached || mark == null || state.Searched == null ||
            view.NowUs - state.Searched.SampleUs >= view.Assignment!.MaxAgeUs))
            state = state with { Searching = false };
        bool newPlace = mark != null && (state.Searched == null ||
            mark.SampleUs > state.Searched.SampleUs &&
            mark.Estimate.DistanceTo(state.Searched.Estimate) > Math.Max(5, mark.ErrorM + state.Searched.ErrorM));
        // A report may interrupt only the current local leg, never summon the actor across the map.
        if (!state.Searching && newPlace && own.DistanceTo(mark!.Estimate) <= own.DistanceTo(route))
        {
            double distance = own.DistanceTo(mark.Estimate);
            double clearance = Math.Max(5, self.ErrorM + mark.ErrorM + 1);
            double scale = distance == 0 ? 0 : Math.Max(0, (distance - clearance) / distance);
            Point target = new(own.X + (mark.Estimate.X - own.X) * scale,
                own.Y + (mark.Estimate.Y - own.Y) * scale);
            state = new(MissionRole.Hunter, target, mark, true);
        }
        memory = memory with { Mission = state };
        if (!state.Searching)
            return "Поиск · продолжаю заданный маршрут";
        intent.MissionDestination(state.Target);
        return "Поиск · проверяю свежую полученную отметку, затем продолжу маршрут";
    }
}
