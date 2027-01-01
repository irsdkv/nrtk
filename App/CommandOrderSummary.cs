using Godot;

namespace Nrtk;

public partial class Battle
{
    private sealed record CommandOrderRow(ActorProfile Issuer, OperatorTransmission Sent,
        OperatorProgram? Program, OperatorOrderReport? Confirmed, string Headquarters, CommandReport? Learned);

    private void ShowCommandTrace()
    {
        var commanders = episode.Scenario.Actors.Where(a =>
            (episode.PlayerSide == null || a.Side == episode.PlayerSide) && a.Role is ActorRole.Commander or ActorRole.Leader)
            .OrderBy(a => a.Role == ActorRole.Commander ? 0 : 1).ToArray();
        ShowSheet("Разбор командования / поручения и результат");
        sheet!.Color = AtlasUi.Paper;
        CaptionAt("Поручения своей стороны. Результат машины и время его получения штабом показаны отдельно.",
            28, 88, 1104, 48, Ink, 16);
        var choice = Put(new OptionButton { Name = "CommandTraceActor", FitToLongestItem = false, ClipText = true }, 28, 145, 760, 40);
        AtlasUi.StyleChoice(choice);
        foreach (var actor in commanders)
            choice.AddItem($"{TeamPresentation.Name(actor.Side)} · {actor.Actor}" + (actor.Role == ActorRole.Commander ? " · вся сторона" : " · свой отряд"));
        int selected = Array.FindIndex(commanders, a => a.Actor == view?.Actor);
        choice.Select(Math.Max(0, selected));
        var count = CaptionAt("", 803, 145, 329, 40, Muted, 14);
        var scroll = Put(new ScrollContainer
        {
            Name = "CommandOrderScroll", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            FollowFocus = true
        }, 28, 202, 1104, 420);
        AtlasUi.StyleDetails(scroll, "Поручения и подтверждённые результаты");
        var content = new VBoxContainer { Name = "CommandOrderList", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        content.AddThemeConstantOverride("separation", 12); scroll.AddChild(content);
        var previous = SheetButton("← Предыдущие поручения", 28, 638, 280);
        var next = SheetButton("Следующие поручения →", 326, 638, 280);
        var journal = SheetButton("Полный журнал участника", 782, 638, 350);
        CaptionAt("Нет подтверждения — результат неизвестен. Доставка и приём поручения сами по себе не подтверждают выполнение. Источники и промежуточные события — в полном журнале.",
            28, 697, 810, 52, Muted, 14);
        if (episode.Finished) SheetButton("К итогам", 934, 703, 198, () => { RemoveSheet(); ShowResults(); });
        var snapshots = new Dictionary<string, CommandOrderRow[]>();
        var headquartersReports = new Dictionary<string, Dictionary<(long Id, string Source), CommandReport>>();
        const int pageSize = 12;
        int page = 0;

        Dictionary<(long Id, string Source), CommandReport> Reports(string headquarters)
        {
            if (headquartersReports.TryGetValue(headquarters, out var known)) return known;
            var reports = new Dictionary<(long Id, string Source), CommandReport>();
            int after = 0;
            int through = episode.EventsFor(headquarters).Count;
            while (true)
            {
                var history = episode.CommandHistory(headquarters, after, 512, through);
                foreach (var entry in history.Items)
                    if (entry.Report is { Fact: { Kind: "operator-order-status", CommandId: { } id } } report &&
                        report.Receipts[^1].Actor == headquarters)
                    {
                        var key = (Message.Number(id), report.Source);
                        if (!reports.TryGetValue(key, out var previous) || report.SampleUs > previous.SampleUs ||
                            report.SampleUs == previous.SampleUs && report.Receipts[^1].ReceivedUs > previous.Receipts[^1].ReceivedUs)
                            reports[key] = report;
                    }
                if (history.Next is not { } continuation) break;
                after = continuation;
            }
            return headquartersReports[headquarters] = reports;
        }

        CommandOrderRow[] Rows(ActorProfile commander)
        {
            if (snapshots.TryGetValue(commander.Actor, out var rows)) return rows;
            string headquarters = episode.Scenario.Actors.Single(a => a.Side == commander.Side && a.Role == ActorRole.Commander).Actor;
            var issuers = commanders.Where(a => a.Side == commander.Side &&
                (commander.Role == ActorRole.Commander || a.Actor == commander.Actor));
            var result = new List<CommandOrderRow>();
            foreach (var issuer in issuers)
            {
                var known = episode.View(issuer.Actor);
                if (known.SentOperatorOrders.IsEmpty) continue;
                var reports = Reports(headquarters);
                var confirmations = known.OperatorReports.Where(r => r.Sender == issuer.Actor && r.Stage != OperatorOrderStage.Sent)
                    .GroupBy(r => (r.Recipient, r.Id, r.Revision, r.Sequence))
                    .ToDictionary(g => g.Key, g => g.MaxBy(r => (r.StatusVersion, r.AtUs))!);
                foreach (var sent in known.SentOperatorOrders.DistinctBy(s => (s.Packet.Order.Recipient, s.Packet.Order.Id, s.Packet.Order.Revision)))
                {
                    var order = sent.Packet.Order;
                    var confirmed = confirmations.GetValueOrDefault((order.Recipient, order.Id, order.Revision, sent.Packet.Sequence));
                    var learned = sent.MessageId is not { } number ? null : reports.GetValueOrDefault((Message.Number(number), order.Recipient));
                    var program = order.Program ?? known.SentOperatorOrders.Where(s => s.Packet.Order.Recipient == order.Recipient &&
                        s.Packet.Order.Id == order.Id && s.Packet.Order.Revision < order.Revision && s.Packet.Order.Program != null)
                        .MaxBy(s => s.Packet.Order.Revision)?.Packet.Order.Program;
                    result.Add(new(issuer, sent, program, confirmed, headquarters, learned));
                }
            }
            return snapshots[commander.Actor] = [.. result.OrderByDescending(r => r.Sent.SentUs)
                .ThenBy(r => r.Issuer.Actor, StringComparer.Ordinal).ThenByDescending(r => r.Sent.Packet.Sequence)];
        }

        void Note(Control host, string text, Color color, bool strong = false, string? name = null)
        {
            var label = AtlasUi.Text(text, strong ? 16 : 15, color, strong);
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            if (name != null) label.Name = name;
            host.AddChild(label);
        }
        void Render()
        {
            foreach (var child in content.GetChildren()) { content.RemoveChild(child); child.QueueFree(); }
            if (commanders.Length == 0) { Note(content, "В этой стороне нет командования.", Muted); return; }
            var commander = commanders[choice.Selected];
            var rows = Rows(commander);
            int first = page * pageSize;
            count.Text = rows.Length == 0 ? "Поручений нет" : $"{first + 1}–{Math.Min(first + pageSize, rows.Length)} из {rows.Length}";
            previous.Disabled = page == 0;
            next.Disabled = first + pageSize >= rows.Length;
            if (page == 0 && episode.PlayerMessages(commander.Actor).LastOrDefault() is { } message)
            {
                Note(content, $"{Episode.PlayerMessageLabel(message.Kind)} №{message.Number} · редакция {message.Revision} · {Author(message.Author)}", Teal, true);
                Note(content, "«" + message.Text + "»", Ink);
                Note(content, message.Response == null ? "Ответ командира не подтверждён." :
                    message.State == PlayerMessageState.Cancelled ? "Отменено автором." : "Ответ командира: " + message.Response, Muted);
            }
            if (rows.Length == 0)
                Note(content, "Отправленных поручений операторам в этих сведениях нет. Решения, вопросы и донесения доступны в полном журнале.", Muted);
            foreach (var row in rows.Skip(first).Take(pageSize)) RenderOrder(row);
            scroll.ScrollVertical = 0;
        }

        void RenderOrder(CommandOrderRow row)
        {
            var order = row.Sent.Packet.Order;
            var card = new VBoxContainer { Name = "CommandOrder",
                SizeFlagsHorizontal = SizeFlags.ExpandFill };
            card.AddThemeConstantOverride("separation", 4); content.AddChild(card);
            Note(card, $"{DebriefText.Clock(row.Sent.SentUs)} · {row.Issuer.Actor} → {order.Recipient} · {order.Id}, ред. {order.Revision}", Teal, true);
            Note(card, DescribeOrder(row), Ink, true, "CommandOrderProgram");
            Note(card, row.Sent.MessageId == null ? "Не отправлено. Результат у получателя неизвестен." :
                row.Confirmed == null ? row.Learned == null
                    ? "Отправлено. Результат неизвестен: подтверждение оператора не получено."
                    : "Прямой ответ оператора не получен. Доступный результат — в донесении штабу ниже." :
                $"Подтверждено: {OrderStage(row.Confirmed.Stage)} в {DebriefText.Clock(row.Confirmed.AtUs)} · {row.Confirmed.Reason}" +
                (row.Confirmed.Stage is OperatorOrderStage.Accepted or OperatorOrderStage.Delivered or OperatorOrderStage.Running
                    ? " Завершение ещё не подтверждено." : ""), Ink, false, "CommandOrderResult");
            string learned = row.Issuer.Actor == row.Headquarters && row.Confirmed?.ReceivedUs is { } received
                ? $"Штаб узнал этот результат в {DebriefText.Clock(received)} по ответу оператора."
                : row.Learned is { } report
                    ? $"Штаб получил донесение в {DebriefText.Clock(report.Receipts[^1].ReceivedUs)} · " + ReadableOrderFact(report.Fact!.Detail)
                    : "Когда штаб узнал результат: неизвестно. В его журнале нет сопоставленного подтверждения этого поручения.";
            Note(card, learned, Muted, false, "CommandOrderHeadquartersReceipt");
            var details = AtlasUi.ActionButton("Источники и промежуточные события →", () =>
            { RemoveSheet(); ShowCommandJournal(row.Issuer.Actor); }, AtlasAction.Link);
            details.AddThemeFontSizeOverride("font_size", 14); card.AddChild(details);
            card.AddChild(new ColorRect { Color = Rule, CustomMinimumSize = new(0, 1) });
        }
        choice.ItemSelected += _ => { page = 0; Render(); };
        previous.Pressed += () => { if (page > 0) { page--; Render(); } };
        next.Pressed += () => { if ((page + 1) * pageSize < Rows(commanders[choice.Selected]).Length) { page++; Render(); } };
        journal.Pressed += () => { RemoveSheet(); ShowCommandJournal(commanders[choice.Selected].Actor); };
        Render();
    }

    private string DescribeOrder(CommandOrderRow row)
    {
        var order = row.Sent.Packet.Order;
        if (order.Operation == OperatorOrderOperation.Cancel)
            return "Отмена поручения" + (row.Program == null ? "" : " машине «" + row.Program.Vehicle + "»");
        if (row.Program is not { } program) return "Программа и машина в поручении не указаны.";
        return DescribeProgram(program);
    }

    private string DescribeProgram(OperatorProgram program)
    {
        string action = OperatorPrograms.Descriptions.Single(d => d.Kind == program.Kind).Name;
        string PointName(Point p) => (GameGrid.For(episode.Terrain).At(p)?.Address is { } cell ? cell + " · " : "") + PositionText(p);
        string parameters = program.Destination is { } point ? " → " + PointName(point) : "";
        if (program.Route.Length > 0) parameters += " · маршрут: " + string.Join(" → ", program.Route.Select(PointName));
        if (program.TargetVehicle is { } target) parameters += " · объект «" + target + "»";
        if (program.Part is { } part) parameters += " · устройство «" + part + "»";
        return $"«{program.Vehicle}» · {action}{parameters}";
    }

    private static string OrderStage(OperatorOrderStage stage) => BattleFeedText.OperatorStage(stage);

    private static string ReadableOrderFact(string detail)
    {
        foreach (var stage in Enum.GetValues<OperatorOrderStage>())
            detail = detail.Replace(" · " + stage + " · ", " · " + OrderStage(stage) + " · ", StringComparison.Ordinal);
        return detail;
    }
}
