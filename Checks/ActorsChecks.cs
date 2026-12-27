namespace Nrtk;

static class ActorsChecks
{
    public static void Run()
    {
        var profile = new ActorProfile("A", "op", "car", new(50, 30), true, true, 3_000_000, false);
        var command = new Command(1, "op", "car", FunctionKind.Payload, new(80, 30), 10, 20);
        Check.That(Operators.Rejection(profile, command, 19) is null &&
            Operators.Rejection(profile, command, 20) is not null &&
            Operators.Rejection(profile, command with { Actor = "other" }, 19) is not null &&
            Operators.Rejection(profile, command with { Vehicle = "other" }, 19) is not null &&
            Operators.Rejection(profile, command with { Function = FunctionKind.Radio }, 19) is not null &&
            Operators.Rejection(profile with { CanUsePayload = false }, command, 19) is not null,
            "On arrival, reject expired, misaddressed and unauthorized commands.");

        var self = new Telemetry("car", 1, 1_000_000, new(profile.Destination, 0), 100, 2, true, true, true, null);
        var contact = new Contact("car", 1_000_000, new(81, 32), 1);
        var view = new ActorView("op", 2_000_000, self, 1_700_000, contact, 1_700_000);
        var action = new Request(FunctionKind.Payload, contact.Estimate);
        Check.That(Operators.Decide(profile, view).Request == action &&
            Operators.Decide(profile, view with { ContactReceivedUs = null }).Request is null &&
            Operators.Decide(profile, view with { Actor = "other" }).Request is null &&
            Operators.Decide(profile, view with { Self = null }).Request is null,
            "Only a personal, delivered observation can supply an action point.");

        var moving = view with { Self = self with { Pose = new(new(10, 30), 0) } };
        Check.That(Operators.Decide(profile, moving).Request == new Request(FunctionKind.Drive, profile.Destination) &&
            Operators.Decide(profile, moving with { NowUs = 4_000_000 }).Request is null &&
            Operators.Decide(profile, view with { NowUs = 4_000_000, Self = self with { SampleUs = 3_000_000 },
                SelfReceivedUs = 3_700_000 }).Request is null,
            "Stale telemetry stops new orders. New telemetry cannot refresh an old contact.");

        var damaged = view with { Self = self with { Payload = false } };
        var depleted = view with { Self = self with { Payload = false, Charges = 0 } };
        Check.That(Operators.Decide(profile, damaged) == new Decision(null, "Нагрузка недоступна") &&
            Operators.Decide(profile, depleted) == new Decision(null, "Заряды закончились") &&
            Operators.Decide(profile, view).Request == action,
            "Distinguish delivered depletion from other failures without changing a frozen earlier view.");
    }
}
