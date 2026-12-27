namespace Nrtk;

static class JournalChecks
{
    public static void Run()
    {
        using var log = new Journal();
        log.Add(0, "start", "A", "first", audience: "A");
        log.Add(0, "private", "B", "secret", audience: "B");
        log.Add(1, "world", "B", "hidden");
        log.Add(1, "receive", "A", "second", audience: "A");

        Check.That(log.For("A") is [{ Order: 1, Detail: "first" }, { Order: 2, Detail: "second" }],
            "A participant must see only its own events and contiguous local numbers.");
        Check.That(log.Entries.Select(e => e.Order).SequenceEqual([1, 2, 3, 4]),
            "Filtering must preserve the researcher's order, including ties.");

        var view = new ActorView("A", 1, null, null, null, null);
        for (int i = 1; i <= 2 * Journal.Capacity; ++i)
        {
            view = view with
            {
                Inbox = view.Inbox.Add(new(i, "B", i, i, $"mail-{i}", null)),
                NowUs = i, Contact = new("A", i, new(i, i), 1), ContactReceivedUs = i,
                Assignment = new("side", "unit", new(i / 100, 1), false, 10)
            };
            var reply = i == 101 ? null : new ProgramReply([new()], "read", "after");
            log.Add(i, "decision", "A", "read", 1L << 32 | (uint)i, "A", view,
                decision: new(i, 1, i == 1 ? "" : "after", reply));
            log.Add(i, "world", "B", "hidden");
        }
        var visible = log.For("A");
        foreach (int i in new[] { 1, 101, Journal.Capacity + 1, 2 * Journal.Capacity, 99 })
        {
            var e = visible[i + 1];
            var expected = new DecisionEvidence(i, 1, i == 1 ? "" : "after",
                i == 101 ? null : new ProgramReply([new()], "read", "after"));
            Check.That(e.Decision == expected && e.Order == i + 2 && e.CommandId == i && log.Entries[e.Order * 2 - 2].Input == e.Input &&
                e.Input!.NowUs == i && e.Input.Contact?.SampleUs == i && e.Input.Inbox.Count == i &&
                e.Input.Inbox[^1].Text == $"mail-{i}" && e.Input.Assignment?.Destination.X == i / 100,
                "Reading another page must recover only the actor's inbox prefix, latest sample and actual task.");
        }
    }
}
