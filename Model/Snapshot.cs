using System.Text.Json.Serialization;

namespace Nrtk;

public sealed partial class Episode
{
    // The only legal checkpoint is after a complete group, before any next call.
    private sealed partial record SavedBattle(int Format, ProgramState[] Programs, Controls.State Authority,
        Staff.State People, Stock.State Inventory, Supply.State Supply, Works.State Works,
        Scenario Scenario, Catalog Catalog,
        long? CutReturnUs, long NowUs, int[] Random, SavedUnit[] Units, PendingEffect[] Effects,
        ActorView[] Knowledge, Outcome[] Results, FieldState Fields, TerminalSnapshot Terminals,
        Transport.State Transport, Delivery.State Delivery, Board.State Board, int[] FeedbackOffsets,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        FlagToken? Flag = null,
        string? ModelVersion = null, double GroupWaitSeconds = 0, byte[]? History = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        long? HeldSinceUs = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        Loss[]? Losses = null);
    private sealed record SavedUnit(bool Present, bool Ready, Pose Pose, Point? Target, ActionResult? Result, Assignments Control,
        string? SampleProblem, Dictionary<string, Dictionary<string, Signal>> Intercepts,
        SavedPart[] Parts, Connection[] Connections,
        EquipmentState Equipment, MechanicalState Mechanics, PayloadState Damage,
        double Z, Transform3 Velocity, ContactState Contact, LaunchState Launch, FlightState? Flight,
        InterruptedTransition? Interrupted = null, GroundOrder? Ground = null, int ComputeCursor = 0,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool LeftLoose = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Signal[]? Impacts = null);
    private sealed record SavedPart(string Id, string? Parent, string? Mount, Transform3 Local, bool Cargo, double Offset);

    public long? CutReturnUs => cutUs == long.MaxValue ? null : cutUs;

    // The stock ledger and machines share the same pinned vehicle and spare profiles.
    private Catalog Installed() => stock.Catalog;

    public Episode Restart() => new(Installed(), Scenario, CutReturnUs);

    // A different library may reuse a series name and version, including for a spare.
    public bool MatchesBuilds(Catalog library)
    {
        static string Profiles(Catalog catalog) => Scenario.Write(catalog.Builds
            .OrderBy(b => b.Id, StringComparer.Ordinal).ThenBy(b => b.Version).ToArray());
        try { return Profiles(Installed()) == Profiles(library.ForScenario(Scenario)); }
        catch (InvalidDataException) { return false; }
    }

    private SavedBattle Capture()
    {
        if (!CanSave) throw new InvalidOperationException("Дождитесь окончания текущего цикла.");
        var states = roster.Select(u => new SavedUnit(u.Present, u.Ready, u.Pose, u.Target, u.Result, u.Control,
            u.SampleProblem, u.Intercepts, u.Design.Parts.Select(p =>
                new SavedPart(p.Id, p.Parent, p.Mount, p.Local, p.Cargo, p.Offset)).ToArray(),
            u.Design.Connections, u.Equipment.Capture(), u.Mechanics.Capture(), u.Payload.Capture(),
            u.Z, u.Velocity, u.Contact, u.Launch, u.Flight, u.Interrupted, u.Ground, u.ComputeCursor, u.LeftLoose,
            u.Impacts.Count == 0 ? null : [.. u.Impacts])).ToArray();
        return new(6, Cycle.Capture(), controls.Capture(), staff.Capture(), stock.Save(), supply.Capture(), works.Capture(),
            Scenario, Installed(), CutReturnUs, NowUs,
            random.Capture(), states, [.. PendingDeliveries()],
            Scenario.Actors.Select(a => KnowledgeOf(a.Actor).View(NowUs)).ToArray(), actualResults, Fields.Capture(),
            terminals.Capture(), transport.Capture(), delivery.Capture(), board.Capture(),
            Scenario.Actors.Select(a => feedback.GetValueOrDefault(a.Actor)?.Committed ?? 0).ToArray(), flag,
            ModelVersion, GroupWaitSeconds, HeldSinceUs: heldSinceUs,
            Losses: Scenario.Budget == null ? null : [.. losses.Select(pair => new Loss(pair.Key, pair.Value))])
        {
            Detection = CaptureResearchDetection(),
            CommandIntroductions = Scenario.CommandModel ? [.. commandIntroductions] : null,
            CommandOrganization = CaptureCommandOrganization(),
            OperatorOrders = CaptureOperatorOrders(),
            CommandIntelligence = CaptureCommandIntelligence(),
            PlayerMessages = CapturePlayerMessages()
        };
    }

    private static Episode RestoreBattle(SavedBattle saved, Journal history)
    {
        if (saved.Format != 6 || saved.Programs == null || saved.Authority == null)
            throw new InvalidDataException("Откройте сохранение формата 6. Для прежних форматов используйте приложение, создавшее файл.");
        if (saved.ModelVersion != ModelVersion || saved.GroupWaitSeconds != GroupWaitSeconds)
            throw new InvalidDataException("Версия модели или предел ожидания группы не совпадает. Откройте бой в создавшей его версии приложения.");
        return new(saved.Catalog, saved.Scenario, saved.CutReturnUs, saved, history);
    }

    private void Restore(SavedBattle saved)
    {
        NowUs = saved.NowUs;
        RestoreResearchDetection(saved.Detection);
        bool ended = NowUs == Scenario.DurationUs || Scenario.EndWhen != null && saved.Results.Length > 0;
        if (NowUs < 0 || NowUs > Scenario.DurationUs || !ended && NowUs % Scenario.IntervalUs != 0 ||
            saved.FeedbackOffsets?.Length != actors.Count || saved.FeedbackOffsets.Any(offset => offset < 0) ||
            saved.Knowledge.Length != actors.Count || saved.Units.Length != roster.Length || saved.Results.Length != (ended ? Scenario.Goals.Length : 0) ||
            saved.Results.Zip(Scenario.Goals).Any(pair => pair.First?.Side != pair.Second.Side))
            throw new InvalidDataException("Нарушена граница цикла или состав сохранённого боя.");

        foreach (var (actor, offset) in Scenario.Actors.Zip(saved.FeedbackOffsets))
            feedback.Add(actor.Actor, new(offset));
        boundaryUs = NowUs;
        sampleUs = NowUs - NowUs % Second + Second;
        foreach (var (u, state) in roster.Zip(saved.Units))
        {
            int maxCursor = u.OnboardPrograms.Length > u.Build.ComputeSlots ? u.OnboardPrograms.Length - 1 : 0;
            if (state.ComputeCursor < 0 || state.ComputeCursor > maxCursor ||
                FunctionProfile.Kinds.Any(kind => state.Control.For(kind).Number <= 0) ||
                state.Parts.Length != u.Design.Parts.Length || !Terrain.Contains(state.Pose.Position) ||
                state.Connections.Except(u.Design.Connections).Any())
                throw new InvalidDataException($"Повреждено состояние машины «{u.Vehicle}».");

            // Rejoin mutable placement with the exact physical profiles stored
            // once in the embedded build. Loose coordinates are already world poses.
            var parts = state.Parts.Select((p, i) =>
            {
                var part = u.Design.Parts[i];
                if (part.Id != p.Id) throw new InvalidDataException("Изменён состав установленной техники.");
                return part with { Parent = p.Parent, Mount = p.Mount, Local = p.Local, Cargo = p.Cargo, Offset = p.Offset };
            }).ToArray();
            u.Assembly.Design = u.Design with { Parts = parts, Connections = state.Connections };
            u.Design.Validate();
            u.ComputeCursor = state.ComputeCursor;
            u.Present = state.Present;
            u.LeftLoose = state.LeftLoose;
            u.Ready = state.Ready;
            u.Pose = state.Pose;
            u.Z = state.Z;
            u.Velocity = state.Velocity;
            u.Launch = state.Launch;
            u.Contact = state.Contact;
            u.Flight = state.Flight;
            u.Interrupted = state.Interrupted;
            Contacts.Validate(u);
            Flight.Validate(u);
            // Older waypoint-only snapshots have no explicit direction.
            var ground = state.Ground ?? (state.Target != null ? GroundOrder.Go : u.Ground);
            if ((u.Ground == null) != (ground == null) ||
                (ground is GroundOrder.Go or GroundOrder.Reverse) != (state.Target != null) ||
                state.Target is Point target && !Terrain.Contains(target))
                throw new InvalidDataException("Проверьте режим и цель наземного движения.");
            u.Ground = ground;
            u.Target = state.Target;
            u.Result = state.Result;
            u.SampleProblem = state.SampleProblem;
            foreach (var (receiver, bursts) in state.Intercepts)
            {
                if (bursts == null || !u.Build.Sensors.Any(s => s.Channel == SensorChannel.Radio &&
                    u.Build.SensorPart(s) == receiver))
                    throw new InvalidDataException("Не найден приёмник сохранённого сигнала.");
                foreach (var (source, signal) in bursts)
                    if (!terminals.Contains(source) || terminals.Endpoint(source).Side == u.Side ||
                        signal is not { Channel: SensorChannel.Radio } || signal.Part != receiver ||
                        signal.SampleUs > NowUs || signal.SampleUs < sampleUs - Second)
                        throw new InvalidDataException("Проверьте источник, время и канал сохранённого сигнала.");
            }
            u.Intercepts = state.Intercepts;
            u.Control = state.Control;
            u.ValidateDropStock(state.Equipment);
            u.Equipment.Restore(state.Equipment);
            foreach (var pulse in state.Impacts ?? [])
            {
                if (!u.Present || !u.Ready || pulse is not { Environmental: true, Kind: "Удар", Part: { } receiver,
                        Channel: SensorChannel.Sound or SensorChannel.Vibration, Raw: > 0 and <= 1, ErrorM: > 0 } ||
                    pulse.SampleUs > NowUs || pulse.SampleUs < sampleUs - Second ||
                    !u.Equipment.SensorEnabled(receiver) || !u.Build.Sensors.Any(s =>
                        s.Channel == pulse.Channel && u.Build.SensorPart(s) == receiver))
                    throw new InvalidDataException("Неверный датчик, время или канал наблюдения удара.");
                u.Impacts.Add(pulse);
            }
            u.Payload.Restore(state.Damage, NowUs);
            if (u.Payload.CarrierSpent && !u.Equipment.Options.Any(o =>
                o.Effect.Delivery.Mode == DeliveryMode.SingleUse && u.Equipment.Stock(o) == 0))
                throw new InvalidDataException("Нет израсходованной нагрузки одноразового носителя.");
            u.Mechanics.Restore(state.Mechanics);
        }
        foreach (var (actor, view) in Scenario.Actors.Zip(saved.Knowledge))
            KnowledgeOf(actor.Actor).Restore(view, NowUs);
        RestorePlayerMessages(saved.PlayerMessages);
        units = roster.Where(u => u.Present).ToArray();
        foreach (var (u, placement) in roster.Zip(Scenario.Vehicles))
            if (u.Launch.Mount is { } mount && mount != placement.Mount && !Launches.FixedMount(mount, units))
                throw new InvalidDataException("Изменено крепление сохранённого аппарата.");
        Launches.Validate(units, Terrain);
        Fields.Restore(saved.Fields, NowUs);
        if (saved.Transport.NowUs != NowUs)
            throw new InvalidDataException("Время связи не совпадает со временем боя.");
        terminals.Restore(saved.Terminals);
        delivery.Restore(saved.Delivery);
        board.Restore(saved.Board, NowUs);
        controls.Restore(saved.Authority);
        staff.Restore(saved.People, saved.Authority.Preparations, saved.Knowledge, Unit);
        stock.Restore(saved.Inventory, saved.Supply.Trips);
        supply.Restore(saved.Supply);
        ValidatePresence();
        RestoreCommandOrganization(saved.CommandOrganization);
        RestoreCommandIntelligence(saved.CommandIntelligence);
        RestoreCommandContest(saved.CommandIntroductions);
        works.Restore(saved.Works);
        RestoreLosses(saved);
        // An active release keeps the payload unavailable even before a charge is spent.
        // Restore it before checking flag possession, capture and the final verdict.
        RestoreEffects(saved);
        SetResults(saved.Results);
        transport.Restore(saved.Transport);
        ValidateWork();
        RestoreFlag(saved.Flag);
        RestoreContest(saved.HeldSinceUs);
        if (EndedEarly && !actualResults.Any(r => r.Side == Scenario.EndWhen && r.Achieved) ||
            Finished && !actualResults.SequenceEqual(Scenario.Goals.Select(Evaluate)))
            throw new InvalidDataException("Итоги не соответствуют состоянию завершённого боя.");
    }

    private void RestoreEffects(SavedBattle saved)
    {
        // A receipt proves admission. A timed delivery has already spent its load,
        // whereas a prepared operation still needs its device and stock.
        var pending = new HashSet<long>();
        foreach (var effect in saved.Effects)
        {
            if (effect?.Command is not { Function: FunctionKind.Payload } command || !pending.Add(command.Id) ||
                losses.ContainsValue(command.Id) || (effect.DropPart == null) != (effect.DueUs > NowUs) ||
                !machines.TryGetValue(command.Vehicle, out var unit) || actors.GetValueOrDefault(command.Actor)?.Side != unit.Side)
                throw new InvalidDataException("Неверная или повторная команда ожидающего воздействия.");

            var receipt = saved.Delivery.Received.FirstOrDefault(r => r.Message.Id == command.Id);
            if (receipt?.Message.Body.Command is not { } issued || receipt.Result.Action is not { Accepted: true } paid ||
                paid.AtUs != receipt.ReceivedUs || paid.AtUs < issued.IssuedUs || paid.AtUs >= issued.ExpiresUs ||
                unit.Equipment.SelectPayload(issued.Part, issued.Load) is not { } option ||
                paid.Part != option.Part || paid.Load != option.Effect.Load.Name ||
                command != (issued with { Part = paid.Part, Load = paid.Load }) ||
                effect.Profile != option.Effect || effect.Profile.Impact.WorkReachM > 0 ||
                effect.DueUs - paid.AtUs != option.Effect.Delivery.DelayUs)
                throw new InvalidDataException("Ожидающее воздействие не соответствует принятой команде или сроку доставки.");
            if (effect.DropPart is { } body)
            {
                if (!unit.Present || unit.Drop != null || effect.Profile.Delivery.Mode != DeliveryMode.Drop ||
                    !unit.Build.DropParts(option).Any(p => p.Id == body) ||
                    unit.Mechanics.Capture().Active is not { Action: MechanicalAction.Release, PartId: var id } || id != body)
                    throw new InvalidDataException("Нет механизма или груза для сохранённого сброса.");
                var part = unit.Design.Get(body);
                if (part.Parent == null
                    ? effect.Origin != new Point(part.Local.X, part.Local.Y) || effect.OriginZ is not double z ||
                      !double.IsFinite(z) || z < part.Local.Z
                    : unit.ArmedDrops(option).FirstOrDefault()?.Id != body)
                    throw new InvalidDataException("Неверное положение или состояние сбрасываемого груза.");
                unit.Drop = effect;
                continue;
            }
            if (effect.Profile.Delivery.Mode != DeliveryMode.Timed &&
                (!unit.Present || unit.Payload.CarrierSpent || unit.Equipment.Stock(option) == 0 ||
                 unit.Payload.BusyUntil(option.Part) != paid.AtUs + option.Effect.Delivery.BusyUs ||
                 effects.Any(e => e.Command.Vehicle == unit.Vehicle && e.Command.Part == option.Part &&
                     e.Profile.Delivery.Mode != DeliveryMode.Timed)))
                throw new InvalidDataException("Неверное состояние подготовки нагрузки.");
            effects.Add(effect);
        }
        foreach (var unit in roster)
            if (unit.Drop == null && unit.Mechanics.Capture().Active is { Action: MechanicalAction.Release } op &&
                unit.Build.IsDropPart(op.PartId))
                throw new InvalidDataException("Для сбрасываемого груза не найдена команда.");
    }
}
