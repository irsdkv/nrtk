namespace Nrtk;

static class TerminalProfileChecks
{
    public static void Run()
    {
        string file = Path.Combine(AppContext.BaseDirectory, "Scenario", "catalog.json");
        var first = Scenario.Read<Catalog>(File.ReadAllText(file)).Builds[0];
        var relay = first.StandaloneRelay();
        var kit = first.StandaloneRelay(kit: true);
        relay.Validate();
        kit.Validate();
        var design = kit.Design;
        var loose = design.Move("node-3", null, null, new(0, -2, .15));
        Check.That(relay.Design.Owner(FunctionKind.Radio) != null && loose.LoadKg == design.LoadKg - 1 &&
            loose.Connections.SequenceEqual(design.Connections),
            "A spare has real mass and retains the independent line on release.");

        void Reject(Build candidate)
        {
            try { candidate.Validate(); }
            catch (ArgumentException) { return; }
            throw new InvalidOperationException("A stowed or disconnected kit must fail at setup.");
        }
        Reject(kit with { RemoteNodes = kit.RemoteNodes! with { Selected = "node-3" } });
        Reject(kit with { Design = design with
        {
            Connections = [.. design.Connections.Select(c => c.To == "node-3" && c.Service == Service.Power
                ? c with { BreakOnDetach = true } : c)]
        } });
    }
}
