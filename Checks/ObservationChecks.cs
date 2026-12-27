namespace Nrtk;

static class ObservationChecks
{
    private sealed class HalfDraw : Random
    {
        public override double NextDouble() => 0.5;
    }

    public static void Run()
    {
        var terrain = new Terrain();
        var equipment = new Equipment(new AssemblyProfile(new BatteryProfile(1000, 100), 20, 10, 100, 1));
        var camera = new CameraProfile(100, 1, 0.5, 0.1);
        Reading Sample(int second, double y, double targetX) =>
            Camera.Sample("A", second, second * 1_000_000L, new Pose(new Point(20, y), 0),
                new Point(targetX, y), camera, equipment, null, terrain, new HalfDraw());

        var blocked = Sample(0, 40, 40);
        var visible = Sample(1, 80, 40);
        var weak = Sample(2, 80, 90);
        Check.That(blocked is { Raw: 0, Contact: null } && visible.Raw == 0.8 &&
            weak is { Raw: > 0 and < 0.5, Contact: null },
            "An obstruction blocks the camera and a weak signal can fail processing.");
        Check.That(visible.Contact is { Source: "A", ErrorM: 0.5 } contact &&
            contact.Estimate.DistanceTo(new Point(40, 80)) is > 0 and <= 0.5 &&
            visible.Self.Pose.Position.DistanceTo(new Point(20, 80)) is > 0 and <= 0.1,
            "Navigation and sightings must be estimates within their stated error bounds.");

        var knowledge = new Knowledge("operator", "A");
        equipment.Disable(FunctionKind.Camera);
        var damaged = Sample(3, 80, 40);
        Check.That(damaged is { Raw: 0, Contact: null, Self.Camera: false } &&
            knowledge.View(3_000_000) is { Self: null, Contact: null },
            "Nothing is known just because the vehicle was sampled or damaged.");

        Check.That(knowledge.Receive(visible, 3_500_000) && !knowledge.Receive(visible, 3_900_000),
            "A delayed snapshot must be accepted only once.");
        var first = knowledge.View(4_000_000);
        Check.That(first == knowledge.View(4_000_000) && first.Self is { Camera: true, EnergyUj: 980 } &&
            first.Contact is { SampleUs: 1_000_000 } && first.ContactReceivedUs == 3_500_000,
            "A delayed reading keeps its original state, sample time and first reception time.");
        Check.That(knowledge.Receive(damaged, 4_500_000) && !knowledge.Receive(visible, 5_000_000) &&
            !new Knowledge("other", "B").Receive(visible, 5_000_000),
            "An old or misrouted reading cannot replace current knowledge.");
        var last = knowledge.View(6_000_000);
        Check.That(last.Self == damaged.Self && last.SelfReceivedUs == 4_500_000 &&
            last.Contact == first.Contact && last.ContactReceivedUs == first.ContactReceivedUs,
            "New telemetry must not refresh a stale sighting.");
    }
}
