namespace Nrtk;

static class JournalChecks
{
    public static void Run()
    {
        var log = new Journal();
        log.Add(0, "start", "A", "first", audience: "A");
        log.Add(0, "private", "B", "secret", audience: "B");
        log.Add(1, "world", "B", "hidden");
        log.Add(1, "receive", "A", "second", audience: "A");

        Check.That(log.For("A") is [{ Order: 1, Detail: "first" }, { Order: 2, Detail: "second" }],
            "A participant must see only its own events and contiguous local numbers.");
        Check.That(log.Entries.Select(e => e.Order).SequenceEqual([1, 2, 3, 4]),
            "Filtering must preserve the researcher's order, including ties.");
    }
}
