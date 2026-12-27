namespace Nrtk;

static class BoardChecks
{
    public static void Run()
    {
        var rights = new BoardGrant("b", "roads", true, true, true);
        var scenario = new Scenario(1, "", 1, 20_000_000, 1_000_000, 1_000_000, [],
            [new("red", "a", "v1", default, false, false, 1, false),
             new("red", "b", "v2", default, false, false, 1, false)], [])
        {
            Mail = new(MessageBytes: 100, RetryUs: 400_000, AckBytes: 50),
            Boards = [new("red", "service", [rights, rights with { Actor = "a" },
                new("a", "private", true, true, true)], [new("b", "roads", 2_000_000)])]
        };
        Board.Validate(scenario);
        var journal = new Journal();
        long now = 0;
        TerminalProfile[] nodes = [new("a", "", "", 1000), new("b", "", "", 1000), new("service", "", "", 1000)];
        TransportLink[] links = [new("a", "a", "service", ["a"], 1000, 0),
            new("b", "b", "service", ["b"], 1000, 0), new("ack", "service", "a", ["out"], 1000, 0),
            new("slow", "service", "b", ["out"], 1000, 3_000_000), new("fast", "service", "b", ["out"], 1000, 0)];
        // Drop both first return messages. Later, one old reply takes a slower path.
        LinkCondition Condition(TransportLink link) => link.Id switch
        {
            "ack" when now < 500_000 => new(1000, 0),
            "fast" when now is >= 3_000_000 and < 3_300_000 or >= 7_000_000 and < 7_200_000 => default,
            _ => new(1000, 1)
        };
        Transport network = null!;
        Delivery delivery = null!;
        Board board = null!;
        void Connect()
        {
            network = new(nodes, links, [new("a", 1000), new("b", 1000), new("out", 1000)],
                _ => TerminalState.Ready, Condition, new Random(1), journal);
            delivery = new(scenario, network, journal, () => now, id => id,
                (m, actor) => board.Receive(m, actor, now), (m, _, result) => board.Reply(m, result));
            board = new(scenario, journal, delivery);
        }
        void Resume()
        {
            var links = Scenario.Read<Transport.State>(Scenario.Write(network.Capture()));
            var messages = Scenario.Read<Delivery.State>(Scenario.Write(delivery.Capture()));
            var copies = Scenario.Read<Board.State>(Scenario.Write(board.Capture()));
            var history = Scenario.Read<Entry[]>(Scenario.Write(journal.Entries));
            journal = new();
            journal.Restore(history, now);
            Connect();
            network.Restore(links);
            delivery.Restore(messages);
            board.Restore(copies, now);
        }
        void Advance(long end)
        {
            network.Start();
            while (now < end)
            {
                now = Math.Min(Math.Min(end, network.NextUs), Math.Min(board.NextUs, delivery.NextUs));
                network.Advance(now, delivery.Completed);
                network.Settle(delivery.Completed, delivery.Receive);
                delivery.Advance();
                board.RunDue(now);
                network.Start();
            }
        }
        ActorView View(string actor) => board.Project(new(actor, now, null, null, null, null));

        Connect();
        Check.That(View("b").Permissions.Length == 3 && View("b").Permissions.All(p =>
                p.Key.Actor == "b" && p.Key.Scope == "roads" && p.Key.Endpoint == "service" && p.Allowed),
            "The reader knows its own three permissions before any publication, but no private section.");
        var mark = new BoardEdit("roads", "bridge", 0, new(10, 20), "Закрыт", 0, 7);
        Check.That(board.Edit("a", mark, now), "Send the initial publication through the link.");
        Advance(300_000);
        Check.That(board.Publications("red").Single().Version == 1 && View("a").BoardReplies.IsEmpty &&
            View("b").Marks.IsEmpty, "Neither a sender nor a reader can consult service truth.");
        Resume();
        Advance(800_000);
        Check.That(View("a").BoardReplies.Single() is { AppliedVersion: 1, Error: null } &&
            journal.Entries.Count(e => e.Kind == "board-edit") == 1 && network.SentBytes == 500,
            "A repeated write costs bandwidth and returns the original result before checking the version.");

        board.Edit("a", mark with { ExpectedVersion = 1, Text = "Открыт" }, now);
        board.Edit("b", mark with { ExpectedVersion = 1 }, now);
        Advance(1_300_000);
        var replies = new[] { View("a").BoardReplies.Single(), View("b").BoardReplies.Single() };
        Check.That(replies.Count(r => r.AppliedVersion == 2) == 1 && replies.Count(r => r.Error != null) == 1,
            "Two competing writers get one new version and one conflict.");
        board.Edit("a", mark with { Id = "road" }, now);
        board.Edit("a", mark with { Scope = "private" }, now);
        Advance(2_250_000);
        board.SetGrant(rights with { Read = false });
        Resume();
        Advance(2_400_000);
        Check.That(View("b").Marks.Single().Mark is { Id: "bridge", Version: 2, ErrorM: 7, ObservedUs: 0 } &&
            !board.Read("b", "private"), "Revoking access blocks the remaining response, retaining prior knowledge.");
        Check.That(!board.Read("b", "roads"), "Read grants are preserved on restore.");
        board.SetGrant(rights);
        board.Read("b", "roads");
        Advance(2_700_000);
        Check.That(View("b").Marks.Length == 2 && View("b").Marks.All(m => m.Mark.Scope == "roads"),
            "A partial subscription is completed only by a later authorized read.");

        board.Edit("a", mark with { ExpectedVersion = 2 }, now);
        Advance(3_000_000);
        board.Read("b", "roads");
        Advance(3_500_000);
        board.Edit("a", mark with { ExpectedVersion = 3, Delete = true }, now);
        Advance(4_150_000);
        Check.That(board.Publications("red").All(m => m.Scope != "roads" || m.Id != "bridge") &&
            View("b").Marks.Single(m => m.Mark.Id == "bridge").Mark.Version == 2,
            "Deletion at the service does not silently erase a reader's older copy.");
        Advance(4_300_000);
        Check.That(View("b").Marks.Single().Mark.Id == "road" &&
            network.Capture().Sent.Any(f => f.Batch.Message.Body.Revision?.Version == 3),
            "The tombstone arrives while an old revision is still in flight.");
        Resume();
        Advance(6_500_000);
        Check.That(View("b").Marks.Single().Mark.Id == "road" && board.NextUs == 8_000_000,
            "After resume an old revision cannot undo a delivered deletion.");

        Check.That(board.Edit("b", mark with { Id = "road", ExpectedVersion = 1, Delete = true }, now),
            "The writer has permission at submission.");
        board.SetGrant(rights with { Edit = false });
        Advance(7_000_000);
        Check.That(board.Publications("red").Any(m => m.Id == "road") &&
            View("b").BoardReplies.All(r => r.Id != "road"),
            "The service must check current write permission at application.");

        // The first success and ACK take the slow route. The second write conflicts,
        // then a retry brings the success before its original reply arrives.
        var detour = mark with { Id = "detour" };
        board.Edit("b", detour, now);
        board.Edit("b", detour, now);
        Advance(7_450_000);
        BoardReply Latest() => View("b").BoardReplies.Single(r => r.Id == detour.Id);
        var conflict = Latest();
        Check.That(conflict.Error != null, "The later write's conflict arrives first.");
        Advance(7_800_000);
        Entry[] Outcomes() => journal.For("b").Where(e => e.Kind == "board-reply" && e.TimeUs >= 7_000_000).ToArray();
        var outcomes = Outcomes();
        Check.That(network.Capture().Sent.Any(f => f.Batch.Message.Body.Reply is { Id: "detour", AppliedVersion: 1 }),
            "The first response is still in flight when its retry arrives.");
        Check.That(outcomes.Length == 2 && outcomes[0].CommandId == conflict.OperationId &&
            outcomes[1].CommandId == conflict.OperationId - 1 && outcomes[1].Detail.Contains("версия 1") &&
            conflict.OperationId <= uint.MaxValue && Latest() == conflict,
            "The authorized journal retains both operations, while the latest reply stays current.");
        Resume();
        Advance(10_500_000);
        Check.That(Outcomes().SequenceEqual(outcomes) && Latest() == conflict &&
            View("b").Marks.Single(m => m.Mark.Id == detour.Id).Mark.Version == 1,
            "The delayed original cannot repeat the journal entry or roll the view back after restore.");
    }
}
