namespace Nrtk;

public sealed partial class Episode
{
    // The only legal checkpoint is after a complete group, before any next call.
    // Both built-in operators are stateless. Their inputs come from delivered
    // knowledge and the immutable assignments, not from re-reading the world.
    private const string ProgramId = "operators/1/stateless";
    private sealed record Header(int Format);
    private sealed record SavedBattle(int Format, string Program, Scenario Scenario, Catalog Catalog,
        long? CutReturnUs, long NowUs, int[] Random, SavedUnit[] Units, PendingEffect[] Effects,
        ActorView[] Knowledge, Entry[] History, Outcome[] Results, FieldState Fields, TerminalSnapshot Terminals,
        Transport.State Transport, Delivery.State Delivery, Board.State Board);
    private sealed record SavedUnit(Pose Pose, Point? Target, ActionResult? Result, Assignments Control,
        string? SampleProblem, Dictionary<string, Signal> Intercepts,
        SavedPart[] Parts, Connection[] Connections,
        EquipmentState Equipment, MechanicalState Mechanics, PayloadState Damage,
        double Z, Transform3 Velocity, ContactState Contact, LaunchState Launch, FlightState? Flight,
        InterruptedTransition? Interrupted = null);
    private sealed record SavedPart(string Id, string? Parent, string? Mount, Transform3 Local, bool Cargo, double Offset);

    public long? CutReturnUs => cutUs == long.MaxValue ? null : cutUs;

    // Retain only installed build versions. A later catalog edit must not be
    // consulted by either a continuation or a fresh start from these inputs.
    private Catalog Installed() =>
        new(2, units.Select(u => u.Build).DistinctBy(b => (b.Id, b.Version)).ToArray());

    public Episode Restart() => new(Installed(), Scenario, CutReturnUs);

    public string Snapshot()
    {
        if (!CanSave) throw new InvalidOperationException("Дождитесь окончания текущего цикла.");
        var states = units.Select(u => new SavedUnit(u.Pose, u.Target, u.Result, u.Control,
            u.SampleProblem, u.Intercepts, u.Design.Parts.Select(p =>
                new SavedPart(p.Id, p.Parent, p.Mount, p.Local, p.Cargo, p.Offset)).ToArray(),
            u.Design.Connections, u.Equipment.Capture(), u.Mechanics.Capture(), u.Payload.Capture(),
            u.Z, u.Velocity, u.Contact, u.Launch, u.Flight, u.Interrupted)).ToArray();
        return Scenario.Write(new SavedBattle(4, ProgramId, Scenario, Installed(), CutReturnUs, NowUs,
            random.Capture(), states, [.. effects],
            Scenario.Actors.Select(a => KnowledgeOf(a.Actor).View(NowUs)).ToArray(), [.. Events], [.. Results], Fields.Capture(),
            terminals.Capture(), transport.Capture(), delivery.Capture(), board.Capture()));
    }

    public static Episode Resume(string json)
    {
        // Read the version without retaining a second tree of the entire journal.
        if (System.Text.Json.JsonSerializer.Deserialize<Header>(json)?.Format != 4)
            throw new InvalidDataException("Откройте сохранение формата 4. Для прежних форматов используйте приложение, создавшее файл.");
        var saved = Scenario.Read<SavedBattle>(json);
        if (saved.Program != ProgramId)
            throw new InvalidDataException("Неизвестный формат сохранения или программа оператора.");
        return new(saved.Catalog, saved.Scenario, saved.CutReturnUs, saved);
    }

    private void Restore(SavedBattle saved)
    {
        NowUs = saved.NowUs;
        if (NowUs < 0 || NowUs > Scenario.DurationUs || !Finished && NowUs % Scenario.IntervalUs != 0 ||
            saved.Knowledge.Length != actors.Count || saved.Units.Length != units.Length || saved.Results.Length != (Finished ? Scenario.Goals.Length : 0) ||
            saved.Results.Zip(Scenario.Goals).Any(pair => pair.First?.Side != pair.Second.Side) ||
            saved.History.FirstOrDefault() is not { Kind: "start", TimeUs: 0 })
            throw new InvalidDataException("Нарушена граница цикла или состав сохранённого боя.");

        boundaryUs = NowUs;
        sampleUs = NowUs - NowUs % Second + Second;
        Results = saved.Results;
        journal.Restore(saved.History, NowUs);
        foreach (var (u, state) in units.Zip(saved.Units))
        {
            if (state.Control.Drive.Number <= 0 || state.Control.Payload.Number <= 0 || state.Control.Nodes.Number <= 0 ||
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
            u.Pose = state.Pose;
            u.Z = state.Z;
            u.Velocity = state.Velocity;
            if (state.Launch.Mount != null && state.Launch.Mount != u.Launch.Mount)
                throw new InvalidDataException("Изменено крепление сохранённого аппарата.");
            u.Launch = state.Launch;
            u.Contact = state.Contact;
            u.Flight = state.Flight;
            u.Interrupted = state.Interrupted;
            Contacts.Validate(u);
            Flight.Validate(u);
            u.Target = state.Target;
            u.Result = state.Result;
            u.SampleProblem = state.SampleProblem;
            foreach (var (source, signal) in state.Intercepts)
                if (!terminals.Contains(source) || terminals.Endpoint(source).Side == u.Side ||
                    signal is not { Channel: SensorChannel.Radio } || signal.SampleUs > NowUs ||
                    signal.SampleUs < sampleUs - Second)
                    throw new InvalidDataException("Проверьте источник, время и канал сохранённого сигнала.");
            u.Intercepts = state.Intercepts;
            u.Control = state.Control;
            u.Equipment.Restore(state.Equipment);
            u.Payload.Restore(state.Damage, NowUs);
            u.Mechanics.Restore(state.Mechanics);
        }
        foreach (var (actor, view) in Scenario.Actors.Zip(saved.Knowledge))
            KnowledgeOf(actor.Actor).Restore(view, NowUs);
        Launches.Validate(units, Terrain);
        Fields.Restore(saved.Fields, NowUs);
        if (saved.Transport.NowUs != NowUs)
            throw new InvalidDataException("Время связи не совпадает со временем боя.");
        terminals.Restore(saved.Terminals);
        delivery.Restore(saved.Delivery);
        board.Restore(saved.Board, NowUs);
        transport.Restore(saved.Transport);
        ValidateWork();
        foreach (var effect in saved.Effects)
        {
            if (effect.DueUs <= NowUs || !units.Any(u => u.Vehicle == effect.Command.Vehicle &&
                actors.GetValueOrDefault(effect.Command.Actor)?.Side == u.Side && u.Build.Effect == effect.Profile))
                throw new InvalidDataException("Неверный срок или источник ожидающего воздействия.");
            effects.Add(effect);
        }
    }
}
