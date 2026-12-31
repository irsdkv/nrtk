using System.Text.Json.Serialization;

namespace Nrtk;

internal enum MissionRole { None, Courier, Escort, Interceptor }

public sealed partial class ReferenceProgram
{
    private sealed record MissionMemory(MissionRole Role, Point Target)
    {
        [JsonIgnore] public bool Valid => Enum.IsDefined(Role) && Role != MissionRole.None &&
            double.IsFinite(Target.X) && double.IsFinite(Target.Y);
    }

    private static string? PrepareMission(ActorView view, ReferenceIntent intent, ref Memory memory)
    {
        if (!intent.MissionRoute || view.Brief.Role is not (ActorRole.Operator or ActorRole.Onboard) ||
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
}
