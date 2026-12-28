namespace Nrtk;

static class PlacementAssessmentChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var ready = Scenario.Read<Catalog>(Read("catalog.json")).Builds;
        var pass = Scenario.Read<Scenario>(Read("pass.json")).ExplicitControl() with { PlayerSide = "Север" };
        var atlas = pass.Vehicles[0];
        var second = ready.Single(b => b.Id == atlas.BuildId && b.Version == 2);
        var changed = PlacementAssessment.Inspect(pass, atlas, second, ready);
        Check.That(changed.Result is { } change && change.PlayerSide == pass.PlayerSide &&
            change.Vehicles[0] == atlas with { Version = 2 } && ReferenceEquals(change.Vehicles[1], pass.Vehicles[1]) &&
            ReferenceEquals(change.Functions, pass.Functions) && ReferenceEquals(change.Goals, pass.Goals) &&
            pass.Vehicles.All(v => v.Version == 1), "Change only the exact participant, even when both use one version.");
        Check.That(ReferenceEquals(PlacementAssessment.Inspect(pass, atlas, ready[0], ready).Result, pass),
            "Choosing the pinned version must not create an undo or an autosave.");
        Check.That(PlacementAssessment.Inspect(pass, atlas, second with { }, ready).Result == null &&
            PlacementAssessment.Inspect(pass, atlas with { }, second, ready).Result == null,
            "A same-key draft or stale participant cannot be substituted.");

        var device = ready.Single(b => b.Id == "Детектор шума");
        var staticRole = PlacementAssessment.Inspect(pass, atlas, device, ready);
        Check.That(staticRole.Result != null && staticRole.Warnings.Any(w => w.Contains("Цель стороны")) &&
            staticRole.Warnings.Any(w => w.Contains("Альфа")), "A legal stationary conversion warns about objectives and commands.");
        var mixed = Scenario.Read<Scenario>(Read("mixed.json")).ExplicitControl();
        var plane = mixed.Vehicles.Single(v => v.Vehicle == "Стриж");
        var air = ready.Single(b => b.Id == plane.BuildId);
        Check.That(PlacementAssessment.Inspect(mixed, plane, second, ready).Rejection?.Contains("План полёта") == true &&
            PlacementAssessment.Inspect(pass, atlas, air, ready).Warnings.Any(w => w.Contains("плана полёта")),
            "An incompatible flight order is structural. An absent one is advice.");
        var broken = atlas with { Conditions = [new("unknown")] };
        var damage = pass with { Vehicles = [broken, pass.Vehicles[1]] };
        Check.That(PlacementAssessment.Inspect(damage, broken, second, ready).Rejection?.Contains("Состояние техники") == true,
            "Do not drop a part's start condition to force a swap.");
        var wired = pass with { Terminals = [new("radio", atlas.Vehicle, "unknown", 200)] };
        Check.That(PlacementAssessment.Inspect(wired, atlas, second, ready).Rejection?.Contains("Терминалы") == true,
            "A selected assembly must preserve explicit terminal bindings.");
        var mounted = plane with { Mount = new(atlas.Vehicle, new(0, 0, 2), 100, 5) };
        var pair = pass with { Vehicles = [.. pass.Vehicles, mounted with { Side = pass.SideOf(atlas.Vehicle) }] };
        Check.That(PlacementAssessment.Inspect(pair, pair.Vehicles[^1], second, ready).Rejection?.Contains("Старт с носителя") == true &&
            PlacementAssessment.Inspect(pair, atlas, air, ready).Rejection?.Contains("Старт с носителя") == true,
            "Check both directions of the mount without validating unrelated machines.");
    }
}
