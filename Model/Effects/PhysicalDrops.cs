namespace Nrtk;

public sealed partial record Build
{
    // A mount carries the objects directly or through one powered slide.
    // The authored order identifies each object even after it has separated.
    public IEnumerable<Part> DropParts(PayloadProfile option)
    {
        if (option.Effect.Delivery.Mode != DeliveryMode.Drop) return [];
        var mounted = Design.Parts.Where(p => p.Parent == option.Part &&
            p.Mount == option.Effect.Delivery.ReleaseMount).ToArray();
        return mounted is [{ Profile.Joint.Axis: JointAxis.Slide } slide]
            ? Design.Parts.Where(p => p.Parent == slide.Id) : mounted;
    }

    public bool IsDropPart(string id) => PayloadOptions().SelectMany(DropParts).Any(p => p.Id == id);
}

internal sealed partial class BattleUnit
{
    internal PendingEffect? Drop;

    internal bool DropBusy(PayloadProfile option) => Drop != null &&
        (Drop.Command.Part == option.Part || option.Effect.Delivery.Mode == DeliveryMode.Drop);

    internal bool CarriesDrop(string partId) => Equipment.Options.Any(o => o.Effect.Delivery.Mode == DeliveryMode.Drop) &&
        Design.Parts.Any(p => p.Id == partId) && Mechanics.Subtree(partId).Any(p => Build.IsDropPart(p.Id));

    // Partial initial stock leaves the last objects physically present but inert.
    internal IEnumerable<Part> ArmedDrops(PayloadProfile option) => Build.DropParts(option)
        .Where(p => Design.Get(p.Id).Parent != null).Take(Equipment.Stock(option));

    internal void ValidateDropStock(EquipmentState saved)
    {
        foreach (var option in Equipment.Options.Where(p => p.Effect.Delivery.Mode == DeliveryMode.Drop))
        {
            var current = saved.Stocks?.FirstOrDefault(s => s?.Part == option.Part && s.Load == option.Effect.Load.Name)
                ?? throw new InvalidDataException("Нет запаса сбрасываемой нагрузки.");
            int released = Equipment.Stock(option) - current.Charges;
            foreach (var (index, body) in Build.DropParts(option).Index())
            {
                var part = Design.Get(body.Id);
                bool attached = part.Cargo && part.Parent == body.Parent && part.Mount == body.Mount && part.Local == body.Local;
                if (released < 0 || (index < released ? part.Parent != null : !attached))
                    throw new InvalidDataException("Запас сбросов не совпадает с размещением груза.");
            }
        }
    }
}

public sealed partial class Episode
{
    private IEnumerable<PendingEffect> PendingDeliveries() =>
        effects.Concat(roster.Select(u => u.Drop).OfType<PendingEffect>());

    private void StartDrop(PendingEffect effect)
    {
        var c = effect.Command;
        var u = Unit(c.Vehicle);
        var option = u.Equipment.SelectPayload(c.Part, c.Load)!;
        var part = u.ArmedDrops(option).FirstOrDefault();
        string? problem = u.DeviceProblem(FunctionKind.Payload, u.Allocate(), option.Part, option);
        if (u.Drop != null || u.Mechanics.Capture().Active != null) problem = "Механизм занят";
        if (part == null || !u.Payload.Operational(part.Id)) problem = "Груз недоступен";
        if (problem == null)
        {
            u.Drop = effect with { DropPart = part!.Id };
            problem = AdmitMechanical(u, new(part.Id, MechanicalAction.Release));
            if (problem == null)
            {
                CheckDrop(u);
                return;
            }
            u.Drop = null;
        }
        Interrupted(effect, problem);
    }

    // The slide may have spent time and power moving since admission. No part
    // changes ownership unless the actual release can be paid for at this instant.
    private string? PayDrop(BattleUnit u, Part part, Transform3 at)
    {
        if (u.Drop is not { } effect || effect.DropPart != part.Id)
            return u.Build.IsDropPart(part.Id) ? "Не назначен сброс груза" : null;
        var option = u.Equipment.SelectPayload(effect.Command.Part, effect.Command.Load)!;
        if (u.DeviceProblem(FunctionKind.Payload, u.Allocate(), option.Part, option) is { } problem)
            return problem;
        if (!u.Payload.Operational(part.Id) || !u.Equipment.TryFire(option))
            return "Нет доступного груза или ресурса для сброса";
        u.Drop = effect with { Origin = new(at.X, at.Y), OriginZ = at.Z };
        PresentRelease(u.Drop);
        journal.Add(NowUs, "drop.release", u.Vehicle,
            $"Отделён груз «{part.Id}» · осталось зарядов {u.Equipment.Stock(option)}", effect.Command.Id);
        return null;
    }

    private void CancelDrop(BattleUnit u, string reason)
    {
        var drop = u.Drop!;
        u.Mechanics.Request(new(drop.DropPart!, MechanicalAction.Cancel), u.Pose, true, []);
        u.Drop = null;
        Interrupted(drop, reason);
    }

    private void CheckDrop(BattleUnit u)
    {
        var effect = u.Drop!;
        var part = u.Design.Get(effect.DropPart!);
        bool active = u.Mechanics.Capture().Active is { Action: MechanicalAction.Release } operation &&
            operation.PartId == part.Id;
        if (part.Parent != null)
        {
            var option = u.Equipment.SelectPayload(effect.Command.Part, effect.Command.Load)!;
            string? reason = u.DeviceProblem(FunctionKind.Payload, u.Allocate(), option.Part, option);
            if (!active || !u.Payload.Operational(part.Id) || !u.Payload.Operational(part.Parent) || reason != null)
                CancelDrop(u, reason ?? "Сброс остановлен до отделения груза");
            return;
        }
        if (active) return;

        // Already supported at release. A later loss of support cannot fire it twice.
        var body = u.Mechanics.LooseBody(part);
        var at = part.Local with { Z = body.Bottom(Terrain) };
        foreach (var target in ImpactTargets())
        foreach (var other in target.Parts)
            if ((target.Id != u.Vehicle || other.Id != part.Id) &&
                Contacts.RestsOn(body, Obstacle.From(target.World(other.Id), other.Profile), Terrain))
            {
                OnLoadImpact(u.Vehicle, part.Id, at, NowUs, target.Id, other.Id);
                return;
            }
        OnLoadImpact(u.Vehicle, part.Id, at, NowUs, null, null);
    }

    partial void OnLoadImpact(string vehicle, string part, Transform3 position, long timeUs,
        string? receiver, string? receiverPart, bool contactObserved)
    {
        var u = Unit(vehicle);
        if (u.Drop is not { } drop || drop.DropPart != part) return;
        u.Drop = null;
        ResolveImpact(drop with
        {
            Command = drop.Command with { Target = new(position.X, position.Y), TargetZ = position.Z },
            DueUs = timeUs, Surface = receiver != null && receiverPart != null ? (receiver, receiverPart) : null
        }, contactObserved);
    }
}
