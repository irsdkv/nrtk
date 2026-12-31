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
        CheckGoalHint(pass, ready);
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
        FitKit(pass, ready);
        CheckMechanisms(pass, ready);
        var mounted = plane with { Mount = new(atlas.Vehicle, new(0, 0, 2), 100, 5) };
        var pair = pass with { Vehicles = [.. pass.Vehicles, mounted with { Side = pass.SideOf(atlas.Vehicle) }] };
        Check.That(PlacementAssessment.Inspect(pair, pair.Vehicles[^1], second, ready).Rejection?.Contains("Старт с носителя") == true &&
            PlacementAssessment.Inspect(pair, atlas, air, ready).Rejection?.Contains("Старт с носителя") == true,
            "Check both directions of the mount without validating unrelated machines.");
    }

    private static void CheckGoalHint(Scenario pass, Build[] ready)
    {
        var maars = FieldCatalog.Create(FieldCatalog.All.Single(p => p.SourceId == "maars"));
        var target = pass.Vehicles[0];
        ready = [.. ready, maars];
        PlacementAssessment Inspect(Placement at, Goal goal) => PlacementAssessment.Inspect(
            pass with { Vehicles = [at, pass.Vehicles[1]], Goals = [goal, pass.Goals[1]] }, at, maars, ready);
        var goal = pass.Goals[0];
        var normal = Inspect(target, goal);
        var empty = Inspect(target with { Charges = 0 }, goal);
        Check.That(normal.GoalHint!.Contains("«Нагрузка»") && normal.GoalHint.Contains(" доступна") &&
            normal.Startup!.Contains("Зарядов 10") && empty.GoalHint!.Contains("недоступна") &&
            empty.Startup!.Contains("Зарядов 0") && empty.Warnings.Any(w => w.Contains("Заряды закончились")),
            "Preview the fitted machine's initial stock. An exhausted payload is advice, not a launch veto.");
        Check.That(normal.GoalAvailableAtStart == true && empty.GoalAvailableAtStart == false &&
            normal.GoalFunction == FunctionKind.Payload && empty.GoalFunction == FunctionKind.Payload,
            "Expose the existing typed requirement and local availability without predicting future success.");
        Check.That(normal.EquipmentAtStart?.Functions.Any(f => f.Function == FunctionKind.Payload &&
                f.Charges == 10 && f.Problem == null) == true &&
            empty.EquipmentAtStart?.Functions.Any(f => f.Function == FunctionKind.Payload &&
                f.Charges == 0 && f.Problem != null) == true &&
            Inspect(target, goal with { Vehicles = ["Другая"] }).EquipmentAtStart != null,
            "Equipment identity and use receive actual local startup stock even when the machine does not score the objective.");
        using var battle = Episode.Load(Scenario.Write(new Catalog(2, ready).ForScenario(empty.Result!)), Scenario.Write(empty.Result!));
        var radio = goal with { Function = FunctionKind.Radio };
        var outage = target with { Conditions = [new(maars.Design.Owner(FunctionKind.Radio)!.Id, OutageUntilUs: 1000)] };
        var link = Inspect(target, radio);
        Check.That(link.GoalHint!.Contains("«Связь»") && link.GoalHint.Contains(" доступна") &&
            Inspect(outage, radio).GoalHint!.Contains("недоступна"), "Check the required radio on this machine at start.");
        var reserve = pass with { Stock = [new(target.Vehicle, "Склад", "тыл", StockKind.Equipment)] };
        var elimination = pass with { EndWhen = goal.Side, Contest = new(BattleKind.Elimination) };
        Check.That(Inspect(target, goal with { Vehicles = ["Другая"] }).GoalHint!.Contains("не указана") &&
            PlacementAssessment.Inspect(elimination, target, maars, ready).GoalHint!.Contains("нет обязательной") &&
            PlacementAssessment.Inspect(reserve, target, maars, ready).Startup == null,
            "Match the active goal and named participants. Do not claim readiness for a reserve.");
        Check.That(Inspect(target, goal with { Vehicles = ["Другая"] }).GoalAvailableAtStart == null &&
            PlacementAssessment.Inspect(elimination, target, maars, ready).GoalAvailableAtStart == null &&
            PlacementAssessment.Inspect(reserve, target, maars, ready).GoalAvailableAtStart == null &&
            Inspect(outage, radio).GoalAvailableAtStart == false &&
            Inspect(outage, radio).GoalFunction == FunctionKind.Radio &&
            Inspect(outage, radio).EquipmentAtStart?.Functions.Any(f =>
                f.Function == FunctionKind.Radio && f.Problem != null) == true &&
            PlacementAssessment.Inspect(reserve, target, maars, ready).EquipmentAtStart == null &&
            PlacementAssessment.Inspect(elimination, target, maars, ready).GoalFunction == null,
            "Unknown or inapplicable readiness stays unknown, while a temporary startup outage stays a startup fact.");
    }

    private static void CheckMechanisms(Scenario pass, Build[] ready)
    {
        var target = pass.Vehicles[0];
        string actor = pass.Actors[0].Actor;
        const FunctionKind kind = FunctionKind.Mechanics;
        var plan = pass with
        {
            Functions = [.. pass.Functions.Select(f => f.Vehicle == target.Vehicle && f.Function == kind
                ? f with { Actor = actor } : f)],
            Permissions = [.. pass.Permissions, new(new(actor, PermissionKind.Candidate, target.Vehicle, kind))]
        };
        string prefix = $"{actor} · {FunctionProfile.Label(kind)} · ";
        string[] Preview(Build build, params PartCondition[] conditions)
        {
            var at = target with { Conditions = conditions };
            var result = PlacementAssessment.Inspect(plan with { Vehicles = [at, pass.Vehicles[1]] }, at, build, [.. ready, build]);
            return result.Result != null ? result.Warnings : throw new Exception(result.Rejection);
        }

        var cargo = FieldCatalog.Create(FieldCatalog.All.Single(p => p.SourceId == "gnom" && p.Variant == "Грузовой"));
        var warnings = Preview(cargo);
        Check.That(warnings.Any(w => w.Contains("Цель стороны")) && warnings.All(w => !w.StartsWith(prefix)),
            "The cargo slide is controllable. The missing payload required by the goal still warrants a warning.");
        Check.That(Preview(cargo, new PartCondition("controller", OutageUntilUs: 1_000_000))
            .Any(w => w.StartsWith(prefix + "Контроллер")), "Report a controller outage separately from missing hardware.");

        var kit = ready[0].StandaloneRelay(kit: true);
        var fixedKit = kit with { Design = kit.Design with
        {
            Included = [.. kit.Design.Included, "battery"],
            ReferenceKg = kit.Design.ReferenceKg + kit.Design.Get("battery").Profile.MassKg
        } };
        Check.That(Preview(kit).All(w => !w.StartsWith(prefix)) && Preview(fixedKit).Any(w => w.StartsWith(prefix)),
            "A detachable battery alone qualifies. The stowed node still belongs to the separate node assignment.");
    }

    private sealed class DelegateNodes(string machine, string actor) : IActorProgram
    {
        public ValueTask<ProgramReply> DecideAsync(ProgramCall call, CancellationToken token) =>
            ValueTask.FromResult(new ProgramReply(call.Id.Cycle == 1
                ? [new() { Handover = new(machine, FunctionKind.Controller, 1, actor) }] : [], "Передача узлов"));
    }

    private static void FitKit(Scenario original, Build[] ready)
    {
        var target = original.Vehicles[0];
        var kit = ready[0].StandaloneRelay(kit: true);
        ready = [.. ready, kit];
        var initial = original.ExplicitNetwork(ready);
        Check.That(PlacementAssessment.Inspect(initial, target, kit, ready).Rejection?.Contains("Сеть связи") == true,
            "A retrofit never removes existing bindings.");
        var free = initial with
        {
            Terminals = [.. initial.Terminals.Where(t => t.Vehicle != target.Vehicle)],
            Links = [.. initial.Links.Where(l => l.From != target.Vehicle && l.To != target.Vehicle)]
        };
        var taken = free with { Terminals = [.. free.Terminals, new($"{target.Vehicle}/node-1", "", "", 100)] };
        Check.That(PlacementAssessment.Inspect(taken, target, kit, ready).Result == null,
            "A kit must not hijack an existing terminal name.");
        var swap = PlacementAssessment.Inspect(free, target, kit, ready);
        var plan = swap.Result ?? throw new Exception(swap.Rejection);
        var added = plan.Terminals.Skip(free.Terminals.Length).ToArray();
        Check.That(added.Length == 4 && added.All(t => t.Vehicle == target.Vehicle) &&
            added[0].Addresses!.SequenceEqual([target.Vehicle]) && added.Skip(1).All(t => t.Relay) &&
            ReferenceEquals(plan.Links, free.Links) && ReferenceEquals(plan.Functions, free.Functions) &&
            ReferenceEquals(plan.Goals, free.Goals) && ReferenceEquals(plan.Permissions, free.Permissions) &&
            ReferenceEquals(plan.Actors, free.Actors) && swap.Warnings.Any(w => w.Contains("проводные")),
            "Only install the selected machine's terminals. Never add routes, management rights or operators.");
        var json = Scenario.Write(new Catalog(2, ready).ForScenario(plan));
        using var plain = Episode.Load(json, Scenario.Write(plan));
        Check.That(!plain.Connection(original.Actors[0].Actor, target.Vehicle) &&
            plain.AssignmentsFor(target.Vehicle).Nodes.Actor == null, "Kit alone grants no remote path or control.");

        var lead = original.Actors[0] with { Actor = "Старший", Local = true, CanDrive = false, CanUsePayload = false,
            Program = new("handover", "1", External: true, AcceptsText: true) };
        var next = lead with { Actor = "Борт", Program = ProgramSpec.Reference };
        var assigned = plan with
        {
            Actors = [.. plan.Actors, lead, next],
            Permissions = [.. plan.Permissions,
                new(new(lead.Actor, PermissionKind.ManageFunction, target.Vehicle, FunctionKind.Controller)),
                new(new(next.Actor, PermissionKind.Candidate, target.Vehicle, FunctionKind.Controller))]
        };
        using var episode = Episode.Load(json, Scenario.Write(assigned));
        episode.Bind(lead.Actor, new DelegateNodes(target.Vehicle, next.Actor));
        episode.Advance(2);
        Check.That(episode.AssignmentsFor(target.Vehicle).Nodes.Actor == next.Actor &&
            episode.RequestNode(next.Actor, new("node-2", false)) != null, "Transfer node control to an explicit candidate.");
        episode.Advance(2);
        Check.That(episode.Nodes(target.Vehicle)[1].Selected, "Operate the retrofitted kit after handover.");
    }
}
