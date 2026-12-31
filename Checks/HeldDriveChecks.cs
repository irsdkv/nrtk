namespace Nrtk;

static class HeldDriveChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        var scenario = Scenario.Read<Scenario>(Read("pass.json"));
        var build = Scenario.Read<Catalog>(Read("catalog.json")).Builds.First(b => b.Id == scenario.Vehicles[0].BuildId);
        var terrain = new Terrain();
        BattleUnit Unit(string id, double x, Build? fitted = null) =>
            new(scenario.Actors[0].Side, scenario.Vehicles[0] with { Vehicle = id }, fitted ?? build, terrain)
                { Position = new(x, 80, 0) };
        void Propose(BattleUnit u, Transform3 velocity, long us)
        {
            var end = u.Position with { X = u.Position.X + velocity.X * us / 1e6,
                Y = u.Position.Y + velocity.Y * us / 1e6, Yaw = u.Position.Yaw + velocity.Yaw * us / 1e6 };
            u.Path = new(u.Position, end, velocity, velocity, us);
            u.Motion = new(new(new(end.X, end.Y), end.Yaw), 200, false, false, us);
            u.Watts = 200;
        }
        Touch Key(BattleUnit u, BattleUnit other, string? part = null) =>
            new(u.Design.Root.Id, "body", other.Vehicle, part ?? other.Design.Root.Id, null);
        void Retain(BattleUnit u, params Touch[] keys) => u.Contact = new(Touches: keys);

        var a = Unit("held-a", 68);
        var b = Unit("held-b", 70);
        Retain(a, Key(a, b)); Retain(b, Key(b, a));
        Propose(a, new(1, 0, 0), 1000); Propose(b, new(-1, 0, 0), 1000);
        var known = new Dictionary<BattleUnit, Touch[]>();
        Check.That(Contacts.Limit([a, b], terrain, 1000, [], known) == 1000 && known.Count == 2,
            "A normal common-span pass records the actual retained relative supports of both held drives.");
        Propose(a, new(1, 0, 0), 100_000); Propose(b, new(-1, 0, 0), 100_000);
        Contacts.HoldShortDrives([a, b], terrain, 100_000, known);
        Check.That(a.Path.End == a.Position && b.Path.End == b.Position &&
            a.Path.After == default && b.Path.After == default &&
            a.Watts == build.Drive.IdleWatts && b.Watts == build.Drive.IdleWatts,
            "The same revalidated mutually pressing pair waits at idle over the reopened span.");

        // A front that accelerates away must prune the old support and expose
        // the follower's genuine short endpoint instead of freezing the pair.
        Propose(a, new(1, 0, 0), 3000);
        Propose(b, default, 100_000);
        b.Path = b.Path with { End = b.Position with { X = b.Position.X + .02 }, After = new(.4, 0, 0) };
        var aFree = a.Path; var bFree = b.Path;
        Contacts.HoldShortDrives([a, b], terrain, 100_000, known);
        Check.That(a.Path == aFree && b.Path == bFree && a.Path.IntervalUs == 3000 && a.Watts == 200,
            "An independently departing front prunes stale support and retains the follower's short endpoint.");
        Propose(a, new(1, 0, 0), 3000); Propose(b, new(0, 0, 0, 1), 100_000);
        aFree = a.Path; bFree = b.Path;
        Contacts.HoldShortDrives([a, b], terrain, 100_000, known);
        Check.That(a.Path == aFree && b.Path == bFree && b.Watts == 200,
            "A retained hull touch cannot freeze a free independent turn.");

        // Interleaving assemblies can each press a frozen peer at different
        // parts while their actual equal-velocity convoy has no relative hit.
        var root = build.Design.Root;
        var nose = PartTemplates.Create(PartKind.Cargo) with { MassKg = 1,
            LengthM = root.Profile.LengthM, WidthM = root.Profile.WidthM, HeightM = root.Profile.HeightM };
        var extendedRoot = root with { Profile = root.Profile with { Ports = [.. root.Profile.Ports,
            new("nose", "mount", [Service.Mount], PortDirection.Out, new(4, 0, 0), MaxKg: 20, MaxSizeM: 4)] } };
        var design = build.Design with { Parts = [.. build.Design.Parts.Select(p => p == root ? extendedRoot : p),
            new("nose", nose, root.Id, "nose", default, true)], Included = [.. build.Design.Included, "nose"] };
        a = Unit("convoy-a", 68, build with { Design = design }); b = Unit("convoy-b", 70);
        var follower = Unit("convoy-follower", 66);
        Retain(a, Key(a, b)); Retain(b, Key(b, a, "nose")); Retain(follower, Key(follower, a));
        known = new() { [a] = a.Contact.Touches!, [b] = b.Contact.Touches!, [follower] = follower.Contact.Touches! };
        Propose(a, new(1, 0, 0), 100_000); Propose(b, new(1, 0, 0), 100_000);
        Propose(follower, new(2, 0, 0), 100_000);
        aFree = a.Path; bFree = b.Path; var followerFree = follower.Path;
        Contacts.HoldShortDrives([follower, a, b], terrain, 100_000, known);
        Check.That(a.Path == aFree && b.Path == bFree && follower.Path == followerFree,
            "A clear moving convoy prunes a frozen-peer cycle and propagates unsupported removal to its follower.");
        Check.That(Contacts.Limit([follower, a, b], terrain, 100_000, []) == 100_000 &&
            a.Path == aFree && b.Path == bFree && follower.Path.End == follower.Position,
            "The ordinary collision pass still holds only the approaching follower while the convoy departs.");

        // A new collider reaches the retained group earlier than the span end.
        a = Unit("impact-a", 68); b = Unit("impact-b", 70); var incoming = Unit("incoming", 64);
        Retain(a, Key(a, b)); Retain(b, Key(b, a));
        known = new() { [a] = a.Contact.Touches!, [b] = b.Contact.Touches! };
        Propose(a, new(1, 0, 0), 2_000_000); Propose(b, new(-1, 0, 0), 2_000_000);
        Propose(incoming, new(2, 0, 0), 2_000_000);
        Contacts.HoldShortDrives([a, b, incoming], terrain, 2_000_000, known);
        Check.That(Contacts.Limit([a, b, incoming], terrain, 2_000_000, []) == 1_000_000 &&
            incoming.Hits.Any(h => h.Other == a) && incoming.Path.Before.X == 2,
            "A held chain never masks a bystander's earlier true impact or incoming velocity.");
    }
}
