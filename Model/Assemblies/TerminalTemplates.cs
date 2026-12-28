namespace Nrtk;

public sealed record RemoteSet(string[] Parts, string? Selected, long SwitchUs = 1_000_000,
    long DeployUs = 3_000_000, int WorkWatts = 5);

public sealed partial record Build
{
    public RemoteSet? RemoteNodes { get; init; }

    public void ValidateTerminals()
    {
        if (RemoteNodes is not { } kit) return;
        if (kit.Parts.Length == 0 || kit.Parts.Distinct().Count() != kit.Parts.Length ||
            kit.SwitchUs <= 0 || kit.DeployUs <= 0 || kit.WorkWatts <= 0 ||
            kit.Selected != null && !kit.Parts.Contains(kit.Selected) ||
            Design.Owner(FunctionKind.Controller) is not { } controller || !Design.Installed(controller.Id))
            throw new ArgumentException("Проверьте состав комплекта, выбранный узел, контроллер, время и мощность операции.");

        foreach (var id in kit.Parts)
        {
            var part = Design.Get(id);
            // A spare has its own pre-wired harness, separate from the cargo mount.
            // A cut cable must never be recreated by deployment.
            if (part.Profile.Kind != PartKind.Module || part.Profile.Functions.Length != 0 ||
                Design.Parts.Any(p => p.Parent == id) || part.Profile.Power is { DemandWatts: > 0 } ||
                part.Parent != null && (!part.Cargo || !Design.OnBoard(id) || id == kit.Selected ||
                    !Design.PortOf(part.Parent, part.Mount!).Releasable) ||
                !Design.Connections.Any(c => c.Service == Service.Power && c.To == id) ||
                !Design.Connections.Any(c => c.Service == Service.Data && c.Line != null &&
                    (c.From == id && c.To == controller.Id || c.From == controller.Id && c.To == id)))
                throw new ArgumentException($"Проверьте размещение, питание и провод данных узла «{id}».");
            if (part.Cargo && Design.Move(id, null, null, default).Connections.Length != Design.Connections.Length)
                throw new ArgumentException($"При размещении «{id}» разрывается провод. Проверьте крепление и разъёмы.");
        }
    }

    // Fictional stationary profiles, with the same battery and ports as a vehicle.
    public Build StandaloneRelay(bool kit = false)
    {
        var source = AssemblyDesign.Standard();
        var parts = source.Parts.Where(p => p.Id is "hull" or "controller" or "battery" ||
            !kit && p.Id == "radio").ToList();
        bool Keep(string id) => parts.Any(p => p.Id == id);
        var connections = source.Connections.Where(c => Keep(c.From) && Keep(c.To)).ToList();
        RemoteSet? set = null;
        if (kit)
        {
            set = new(["node-1", "node-2", "node-3"], "node-1");
            var profile = PartTemplates.Create(PartKind.Module) with { Name = "Выносной узел" };
            parts.Add(new("node-1", profile, null, null, new(-2, 0, .15)));
            parts.Add(new("node-2", profile, null, null, new(2, 0, .15)));
            parts.Add(new("node-3", profile, "hull", "deck", new(0, -.8, 0), Cargo: true));
            foreach (string id in set.Parts)
            {
                connections.Add(new("battery", "out", id, "in", Service.Power, false, id));
                connections.Add(new("controller", "bus", id, "bus", Service.Data, false, id));
                connections.Add(new(id, "bus", "controller", "bus", Service.Data, false, id));
            }
        }
        return this with
        {
            Id = kit ? "Комплект выносных узлов" : "Ретранслятор",
            Version = 1, Flight = null, Launch = null, RemoteNodes = set,
            Assembly = Assembly with { Charges = 0 }, Payloads = [], Sensors = [new(SensorChannel.Visual)],
            Design = new([.. parts], [.. connections], ["hull", "controller"], 13, 20)
        };
    }
}
