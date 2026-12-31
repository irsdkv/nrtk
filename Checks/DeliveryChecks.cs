namespace Nrtk;

static class DeliveryChecks
{
    public static void Run()
    {
        // One reader has no path. The other gets the report but loses its first acknowledgement.
        var sender = new ActorProfile("side", "a", "v", default, true, false, 1, false)
            { Addresses = [new("team"), new("c", false)] };
        var scenario = new Scenario(1, "map", 1, 30_000_000, 1_000_000, 3_000_000, [],
            [sender, sender with { Actor = "b", Vehicle = "w" }, sender with { Actor = "c", Vehicle = "x" }], [])
        {
            Mail = new(LifetimeUs: 7_000_000, MaxPending: 1),
            Groups = [new("team", ["b", "c"])]
        };
        Delivery.Validate(scenario);
        InitialCapacity(scenario);
        MixedGroup(scenario, false);
        MixedGroup(scenario, true);
        Check.That(IsolatedReader(scenario, true) == IsolatedReader(scenario, false),
            "Sender history cannot distinguish a disconnected receiver from an unbound address.");
        Check.That(VisibleTraffic(scenario, false) == VisibleTraffic(scenario, true),
            "Hidden traffic must not change a program input or actor journal, including after resume.");
        var journal = new Journal();
        long now = 0;
        bool offline = true, loseAck = true;
        var transport = new Transport([new("a", "", "", 8192), new("b", "", "", 8192), new("c", "", "", 8192)],
            [new("ab", "a", "b", ["out"], 512, 500_000), new("ac", "a", "c", ["out"], 512, 500_000),
                new("ba", "b", "a", ["back"], 512, 500_000), new("ca", "c", "a", ["back"], 512, 500_000)],
            [new("out", 512), new("back", 512)], n => offline && n == "c" ? TerminalState.Offline : TerminalState.Ready,
            link => new(512, loseAck && link.Id == "ba" ? 0 : 1), new Random(1), journal);
        List<string> inbox = [];
        List<ActionResult> replies = [];
        int actions = 0;
        var delivery = new Delivery(scenario, transport, journal, () => now, name => name == "v" ? "b" : name,
            (m, recipient) =>
            {
                if (m.Body.Command is { } command)
                {
                    var reason = Operators.Rejection(sender, command, now);
                    if (reason == null) actions++;
                    return new(new(command.Id, reason == null, reason ?? "OK", now));
                }
                inbox.Add(recipient);
                return new();
            }, (_, _, result) => { if (result.Action != null) replies.Add(result.Action); });

        void Until(long stop)
        {
            transport.Start();
            while (now < stop)
            {
                now = Math.Min(stop, Math.Min(transport.NextUs, delivery.NextUs));
                transport.Advance(now, delivery.Completed);
                transport.Settle(delivery.Completed, delivery.Receive);
                delivery.Advance();
                transport.Start();
            }
        }

        void Resume()
        {
            transport.Restore(Scenario.Read<Transport.State>(Scenario.Write(transport.Capture())));
            delivery.Restore(Scenario.Read<Delivery.State>(Scenario.Write(delivery.Capture())));
        }

        var admission = delivery.SubmitMail("a", "team", "report", confirm: true);
        long number = Message.Number(admission.Number!.Value);
        Check.That(delivery.SendMail("a", "b", "unknown") == null && delivery.SendMail("a", "c", "denied") == null &&
            admission.Accepted && !admission.Partial &&
            delivery.SendMail("a", "team", "full", confirm: true) == null, "Known addresses, send rights and pending limit differ.");
        Check.That(delivery.SenderMailEvidence("a", number) == new MailEvidence(true, false, false, false),
            "Admission shows the sender's queue, without claiming a remote delivery.");
        scenario.Groups[0].Members[1] = "a";
        Until(1_000_000);
        Check.That(transport.SentBytes == 512 && delivery.Capture().Waiting.Single().Message.Recipients.SequenceEqual(["b", "c"]),
            "One immutable group membership must survive a partial transfer.");
        Resume();
        Until(3_000_000);
        Check.That(inbox.SequenceEqual(["b"]) && transport.SentBytes == 1088 &&
            !journal.For("a").Any(e => e.Kind == "ack"), "A lost ack costs bytes but reveals no delivery.");
        Check.That(delivery.SenderMailEvidence("a", number) is { DeliveredLocally: false, Acknowledged: false },
            "An undelivered ACK cannot expose a remote inbox through sender evidence.");
        loseAck = false;
        Until(5_000_000);
        Resume();
        Until(7_000_000);
        Check.That(delivery.NextUs == long.MaxValue && delivery.Capture().Received.Single().ConfirmedUs == null,
            "The original deadline ends every retry before a delayed ack.");
        Until(8_000_000);
        Check.That(inbox.SequenceEqual(["b"]) && transport.SentBytes == 2176 &&
            delivery.Capture().Received.Single().ConfirmedUs == 7_125_000 && delivery.NextUs == long.MaxValue,
            "Two transmissions and two acks, one inbox entry, late confirmation without a new wait.");
        Check.That(delivery.SenderMailEvidence("a", number) == new MailEvidence(false, false, false, true),
            "Only the actual returned acknowledgement changes sender evidence, including a late ACK.");

        // Both routes now work. Only the unconfirmed address may retry after a revocation during flight.
        scenario.Groups[0].Members[1] = "c";
        offline = false;
        delivery.SendMail("a", "team", "second", confirm: true);
        Until(11_000_000);
        delivery.SetReceiveMail("c", false);
        Until(13_000_000);
        Resume();
        Check.That(delivery.Capture().Waiting.Single().RetryAt.Keys.SequenceEqual(["c"]) && inbox.SequenceEqual(["b", "b"]),
            "Revocation blocks a later handout. Another recipient's ack stops only its retries.");
        Until(15_000_000);
        Check.That(inbox.Count == 2 && transport.SentBytes == 2176 + 2048 + 64 + 512,
            "Only the blocked recipient retries, with no extension of the original deadline.");

        // The first admission is valid; a retry after command expiry must return the identical earlier result.
        loseAck = true;
        var drive = new Command(delivery.NextId("a"), "a", "v", FunctionKind.Drive, new(4, 2), now, now + 3_000_000);
        delivery.Send("a", "v", new(drive), 1024, 7_000_000, confirm: true);
        Until(18_000_000);
        Resume();
        var original = delivery.Capture().Waiting.Single().Message;
        delivery.Receive(original with { Body = new(drive with { Target = default }) }, "v");
        Check.That(actions == 1 && replies.Count == 1 && journal.Entries[^1].Kind == "conflict",
            "An altered duplicate receives no cached response and cannot execute.");
        loseAck = false;
        Until(23_000_000);
        Check.That(actions == 1 && replies.Count == 2 && replies[0] == replies[1] && replies[0].AtUs == 17_500_000,
            "A duplicate must preserve the exact admitted outcome across command expiry and restoration.");
        delivery.Send("a", "v", new(drive with { Id = delivery.NextId("a"), IssuedUs = now, ExpiresUs = now + 2_500_000 }),
            1024, 6_000_000);
        Until(26_000_000);
        Check.That(actions == 1 && !replies[^1].Accepted, "A newly received command expires at its exact admission boundary.");
    }

    private static void MixedGroup(Scenario setup, bool blocked)
    {
        var sender = setup.Actors[0] with { Local = true, Addresses = [new("team")] };
        var scenario = setup with
        {
            Actors = [sender, sender with { Actor = "b" }, sender with { Actor = "remote", Local = false }],
            Groups = [new("team", ["b", "remote"])]
        };
        using var journal = new Journal();
        var t = new Transport([new("v", "", "", 1024), new("remote", "", "", 1024)],
            [new("out", "v", "remote", ["radio"], 1024, 0), new("back", "remote", "v", ["radio"], 1024, 0)],
            [new("radio", 1024)], _ => TerminalState.Ready, l => new(l.BytesPerSecond, 1), new Random(1), journal);
        List<string> inbox = [];
        var d = new Delivery(scenario, t, journal, () => t.NowUs, a => a == "remote" ? "remote" : "v",
            (_, recipient) => { inbox.Add(recipient); return new(); }, (_, _, _) => { });
        d.SetReceiveMail("b", !blocked);
        long? id = d.SendMail("a", "team", "report", confirm: true);
        Check.That(id != null && inbox.SequenceEqual(blocked ? [] : ["b"]) &&
            d.Capture().Waiting.Single().RetryAt.Keys.SequenceEqual(["remote"]),
            "Only the remote group member needs a queue slot and acknowledgement.");
        Check.That(d.SenderMailEvidence("a", Message.Number(id!.Value)) == new MailEvidence(true, false, !blocked, false),
            "A shared-device handoff and a remote queue are separate from a returned acknowledgement.");
        scenario.Groups[0].Members[1] = "a";
        t.Start();
        t.Advance(500_000, d.Completed);
        t.Restore(Scenario.Read<Transport.State>(Scenario.Write(t.Capture())));
        d.Restore(Scenario.Read<Delivery.State>(Scenario.Write(d.Capture())));
        d.SetReceiveMail("b", true);
        t.Advance(1_000_000, d.Completed);
        t.Settle(d.Completed, d.Receive);
        t.Start();
        t.Advance(1_062_500, d.Completed);
        t.Settle(d.Completed, d.Receive);
        Check.That(inbox.SequenceEqual(blocked ? ["remote"] : ["b", "remote"]) && t.SentBytes == 1088 &&
            d.NextUs == long.MaxValue && d.Capture().Received.All(r =>
                r.Message.Id == id && r.Message.Recipients.SequenceEqual(["b", "remote"])) &&
            !journal.For("a").Single(e => e.Kind == "ack").Detail.Contains("remote"),
            "Resume preserves one frozen group, without replaying onboard mail or disclosing the remote name.");
    }

    private static string IsolatedReader(Scenario setup, bool bound)
    {
        var scenario = setup with
        {
            Actors = [setup.Actors[0] with { Addresses = [new("team"), new("b")] }, .. setup.Actors.Skip(1)]
        };
        Delivery.Validate(scenario);
        var journal = new Journal();
        var t = new Transport([new("a", "", "", 3072), new("b", "", "", 1024), new("c", "", "", 1024)],
            [new("ac", "a", "c", ["out"], 1024, 0), new("ca", "c", "a", ["back"], 1024, 0)],
            [new("out", 1024), new("back", 1024)], _ => TerminalState.Ready, l => new(l.BytesPerSecond, 1),
            new Random(1), journal);
        var d = new Delivery(scenario, t, journal, () => t.NowUs, a => a == "b" && !bound ? null : a,
            (_, _) => new(), (_, _, _) => { });
        Check.That(d.SendMail("a", "b", "direct") != null &&
            d.SendMail("a", "team", "group", confirm: true) != null && d.SendMail("a", "b", "full") == null,
            "Unroutable personal and group copies each occupy a finite source queue slot.");
        void Advance(long stop)
        {
            t.Start();
            while (t.NowUs < stop)
            {
                t.Advance(Math.Min(stop, Math.Min(t.NextUs, d.NextUs)), d.Completed);
                t.Settle(d.Completed, d.Receive);
                d.Advance();
                t.Start();
            }
        }
        Advance(2_000_000);
        t.Restore(Scenario.Read<Transport.State>(Scenario.Write(t.Capture())));
        d.Restore(Scenario.Read<Delivery.State>(Scenario.Write(d.Capture())));
        Check.That(t.Capture().Waiting.Length == 2 && journal.For("a").Count(e => e.Kind == "ack") == 1 &&
            d.Capture().Waiting.Single().RetryAt.Keys.SequenceEqual(["b"]),
            "The reachable member's acknowledgement cannot release the missing member after restore.");
        Advance(scenario.Mail.LifetimeUs);
        Check.That(t.NextUs == long.MaxValue && d.NextUs == long.MaxValue && t.SentBytes == 1088 &&
            d.Capture().Received.Single().Recipient == "c" && journal.For("a").Last().Kind == "unconfirmed",
            "Only the reachable member and its acknowledgement transmit before the original expiry.");
        return Scenario.Write(journal.For("a"));
    }

    private static void InitialCapacity(Scenario scenario)
    {
        var journal = new Journal();
        var t = new Transport([new("a", "", "", 1024), new("b", "", "", 1024), new("c", "", "", 1024)],
            [new("ab", "a", "b", ["out"], 1024, 0), new("ac", "a", "c", ["out"], 1024, 0)],
            [new("out", 1024)], _ => TerminalState.Ready, l => new(l.BytesPerSecond, 1), new Random(1), journal);
        var d = new Delivery(scenario, t, journal, () => t.NowUs, name => name, (_, _) => new(), (_, _, _) => { });
        d.Send("a", "b", new(Text: "occupy"), 1024, 7_000_000);
        long? rejected = d.SendMail("a", "team", "full", confirm: true);
        t.Start();
        t.Advance(1_000_000, d.Completed);
        t.Settle(d.Completed, d.Receive);
        t.Advance(2_000_000, d.Completed);
        d.Advance();
        Check.That(rejected == null && d.NextUs == long.MaxValue && t.NextUs == long.MaxValue,
            "Freeing a full queue before the retry interval must not revive a rejected request.");
        var partial = d.SubmitMail("a", "team", "partial", confirm: true);
        Check.That(partial is { Accepted: true, Partial: true } &&
            d.Capture().Waiting.Single().RetryAt.Keys.SequenceEqual(["b"]),
            "Only the initially admitted group copy may wait for acknowledgement or retry.");
        string visible = Scenario.Write(partial) + Scenario.Write(d.SenderMailEvidence("a", Message.Number(partial.Number!.Value)));
        Check.That(!visible.Contains("\"b\"") && !visible.Contains("\"c\""),
            "Partial admission evidence must not disclose a group roster.");
    }

    private static string VisibleTraffic(Scenario scenario, bool extra)
    {
        var journal = new Journal();
        var actor = new Knowledge(scenario.Actors[1] with { Feeds = [new("x")] });
        var t = new Transport([new("a", "", "", 8192), new("b", "", "", 8192),
                new("c", "", "", 8192), new("w", "", "", 8192)],
            [new("cb", "c", "b", ["mail"], 1024, 0), new("ca", "c", "a", ["other"], 1024, 0),
                new("bw", "b", "w", ["command"], 1024, 0)],
            [new("mail", 1024), new("other", 1024), new("command", 1024)],
            _ => TerminalState.Ready, l => new(l.BytesPerSecond, 1), new Random(1), journal);
        var d = new Delivery(scenario, t, journal, () => t.NowUs, name => name, (m, recipient) =>
        {
            if (recipient == "b") actor.ReceiveMail(m, t.NowUs);
            return new();
        }, (_, _, _) => { });
        for (int i = 1; i <= 2; i++)
        {
            if (extra)
            {
                d.Send("c", "a", new(Text: "private"), 1024, 2_000_000);
                d.Send("b", "a", new(Ack: 1), 64, 2_000_000);
            }
            long mail = d.Send("c", "b", new(Text: "report"), 1024, 2_000_000)!.Value;
            var command = new Command(d.NextId("b"), "b", "w", FunctionKind.Drive, default, t.NowUs, t.NowUs + 2_000_000);
            journal.Add(t.NowUs, "decision", "b", "input", command.Id, "b", actor.View(t.NowUs), command);
            d.Send("b", "w", new(command), 1024, 2_000_000);
            t.Start();
            t.Advance(i * 1_000_000, d.Completed);
            t.Settle(d.Completed, d.Receive);
            var state = new Telemetry("w", i, t.NowUs, default, 100, 1, true, true, true,
                new(command.Id, true, "ok", t.NowUs));
            actor.Receive(new(state, null, 0), t.NowUs);
            actor.Receive(new(state with { Vehicle = "x", LastResult = new(mail, false, "private", t.NowUs) },
                null, 0), t.NowUs);
            var view = actor.View(t.NowUs);
            Check.That(mail != command.Id && view.Inbox[^1].Id == i && view.Self!.LastResult!.CommandId == i &&
                view.Peers.Single().State.LastResult == null && journal.For("b").Last().CommandId == i &&
                journal.For("b").Last().Detail.Contains($"№{i} ·"),
                "Internal IDs remain distinct, with only local sequence numbers in public records.");
            d.Restore(Scenario.Read<Delivery.State>(Scenario.Write(d.Capture())));
            actor.Restore(Scenario.Read<ActorView>(Scenario.Write(view)), t.NowUs);
        }
        return Scenario.Write(journal.For("b")) + Scenario.Write(actor.View(t.NowUs));
    }
}
