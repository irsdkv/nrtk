namespace Nrtk;

static class MailViewChecks
{
    public static void Run()
    {
        var profile = new ActorProfile("A", "observer", "machine", default, false, false, 100, false);
        var knowledge = new Knowledge(profile);
        var mark = new Contact("source", 10, new(20, 30), 4) { AltitudeM = 10 };
        var message = new Message(1, "sender", ["observer", "unknown"], 50, 100, 64,
            new(Text: "Отметка", Forwarded: mark));
        var input = knowledge.View(55);
        knowledge.ReceiveMail(message, 60);
        var view = knowledge.View(65);
        Check.That(input.Inbox.Count == 0 && !input.Knows(mark) && view.Knows(mark) &&
            !view.Knows(mark with { ErrorM = .5 }) && !view.Knows(mark with { SampleUs = 60 }) &&
            view.Inbox is [{ Sender: "sender", ReceivedUs: 60, CreatedUs: 50 }] &&
            !Scenario.Write(view).Contains("unknown") && view.Contact == null,
            "An incoming estimate preserves provenance without leaking group members or altering old input.");
        var resumed = new Knowledge(profile);
        resumed.Restore(Scenario.Read<ActorView>(Scenario.Write(view)), 65);
        Check.That(resumed.View(65) == view && resumed.View(65).Knows(mark),
            "A saved report can be relayed again without a fresh observation.");
    }
}
