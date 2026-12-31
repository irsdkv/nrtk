namespace Nrtk;

internal static partial class Launches
{
    // Runtime recovery uses an actual fixed socket. Legacy authored plain mounts
    // and rails keep their original placement rules and cannot be invented here.
    public static bool FixedMount(LaunchMount mount, BattleUnit[] units) =>
        units.FirstOrDefault(c => c.Vehicle == mount.Carrier)?.Design.AirMounts(mount.Carrier).Contains(mount) == true;

    private static bool Fits(AssemblyDesign design, LaunchMount mount) =>
        double.IsFinite(mount.MaxMassKg + mount.MaxSizeM) &&
        design.ReferenceKg + design.LoadKg <= mount.MaxMassKg &&
        !design.Parts.Where(p => design.OnBoard(p.Id)).Any(p =>
        {
            var at = design.PoseOf(p.Id);
            return 2 * double.Hypot(at.X, at.Y) + double.Hypot(p.Profile.LengthM, p.Profile.WidthM)
                > mount.MaxSizeM || Math.Abs(at.Z) + p.Profile.HeightM / 2 > mount.MaxSizeM;
        });

    private static void BindRiders(BattleUnit[] units)
    {
        foreach (var carrier in units)
            // Guide and controller draws share this order after placement,
            // recovery and any re-proposal following contact.
            carrier.Riders = [.. units.Where(u => u.Launch.Mount?.Carrier == carrier.Vehicle)
                .OrderBy(r => r.Launch.Mount!.Priority).ThenBy(r => r.Vehicle, StringComparer.Ordinal)];
    }

    private static bool Stationary(BattleUnit u) =>
        u.Velocity == default && u.Target == null && !u.Contact.Falling && !u.Mechanics.RequiresStop &&
        u.Launch.Order == null && u.Launch.Speed == 0 && u.Flight?.Rolling != true &&
        (u.Flight?.Airborne != true || u.Flight is
            { Mode: AirMode.Hover, Passive: false, Progress: null, Order.Speed: 0, Order.Climb: 0 } &&
            Flight.CanRecover(u, AirMode.Hover, u.Allocate()));

    private static string? Receive(BattleUnit u, LaunchMount mount, BattleUnit[] units)
    {
        var carrier = units.FirstOrDefault(c => c.Vehicle == mount.Carrier);
        if (carrier == null || carrier == u || carrier.Side != u.Side || !u.Present || !u.Ready ||
            !carrier.Present || !carrier.Ready || carrier.Launch.Mount != null ||
            u.Launch.Mount != null || u.Riders.Any(r => r.Launch.Mount != null))
            return "Проверьте аппарат, сторону и носитель без вложенных креплений";
        if (!FixedMount(mount, units)) return "Выберите существующий фиксированный узел носителя";
        if (units.Any(c => c.Launch.Mount is { } occupied && occupied.Carrier == carrier.Vehicle &&
            occupied.Cradle == mount.Cradle)) return "Узел носителя уже занят";
        if (!Fits(u.Design, mount)) return "Аппарат превышает допустимую массу или габарит крепления";
        double mountedKg = units.Where(c => c.Launch.Mount?.Carrier == carrier.Vehicle).Sum(c => c.Mass);
        if (carrier.Design.LoadKg + mountedKg + u.Mass > carrier.Design.CapacityKg + 1e-9)
            return "Превышена грузоподъёмность носителя";
        if (!u.Payload.Operational(u.Design.Root.Id) || !carrier.CradleReady(mount.Cradle!))
            return "Аппарат или узел носителя недоступен";
        if (!Stationary(u) || !Stationary(carrier)) return "Для приёма остановите аппарат и носитель";
        var at = carrier.Position.Then(mount.Offset);
        if (u.Pose.Position.DistanceTo(new(at.X, at.Y)) > 1e-6 || Math.Abs(u.Z - at.Z) > 1e-6 ||
            Math.Abs(Math.IEEERemainder(u.Pose.Heading - at.Yaw, Math.Tau)) > 1e-6)
            return "Аппарат не совмещён с узлом носителя";

        // No movement or flight guidance: the accepted physical frame stays put.
        u.Launch.Mount = mount;
        u.Launch.Outcome = $"Аппарат принят на {carrier.Vehicle}";
        u.Flight = null;
        u.Interrupted = null;
        u.Contact = new();
        u.FeedCarrier = null;
        BindRiders(units);
        return null;
    }
}
