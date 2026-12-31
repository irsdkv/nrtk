using Godot;

namespace Nrtk;

public partial class Battle
{
    private void ShowCommandJournal(string? preferredActor = null)
    {
        var allowed = episode.Scenario.Actors.Where(a => episode.PlayerSide == null || a.Side == episode.PlayerSide)
            .OrderBy(a => a.Role == ActorRole.Commander ? 0 : a.Role == ActorRole.Leader ? 1 : 2).ToArray();
        ShowSheet("Командование / путь решения");
        sheet!.Color = AtlasUi.Paper;
        CaptionAt("Выберите, чьи сведения читать. Время записи — когда этот участник узнал событие; замер может быть старше.",
            28, 88, 1104, 52, Ink, 16);
        var choice = Put(new OptionButton { Name = "CommandTraceActor", FitToLongestItem = false, ClipText = true }, 28, 145, 760, 40);
        AtlasUi.StyleChoice(choice);
        foreach (var actor in allowed)
            choice.AddItem($"{TeamPresentation.Name(actor.Side)} · {actor.Actor} · {Organization.RoleName(actor.Role)}");
        int selected = Array.FindIndex(allowed, a => a.Actor == (preferredActor ?? view?.Actor));
        choice.Select(Math.Max(0, selected));
        var position = CaptionAt("", 803, 145, 329, 40, Muted, 14);
        var scroll = Put(new ScrollContainer
        {
            Name = "CommandTraceScroll", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            FollowFocus = true
        }, 28, 202, 1104, 420);
        AtlasUi.StyleDetails(scroll, "История выбранного участника");
        var text = new RichTextLabel
        {
            Name = "CommandTraceText", FitContent = true, ScrollActive = false, SelectionEnabled = true,
            AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        text.AddThemeFontOverride("normal_font", AtlasUi.Body);
        text.AddThemeFontSizeOverride("normal_font_size", 16);
        text.AddThemeColorOverride("default_color", Ink);
        text.AddThemeConstantOverride("line_separation", 4);
        StyleTextSelection(text); scroll.AddChild(text);
        var previous = SheetButton("← Предыдущая страница", 28, 638, 272);
        var next = SheetButton("Следующая страница →", 318, 638, 272);
        SheetButton("← К поручениям", 840, 638, 292, () => { RemoveSheet(); ShowCommandTrace(); });
        CaptionAt("Пояснение командира — его оценка. Отправка, доставка, допуск, исполнение, событие мира и получение донесения подтверждаются раздельно.",
            28, 697, 810, 52, Muted, 14);
        if (episode.Finished) SheetButton("К итогам", 934, 703, 198, () => { RemoveSheet(); ShowResults(); });
        int after = 0, through = 0;
        int? continuation = null;
        var pages = new Stack<int>();
        void Line(string value) => text.AddText(value + "\n");
        void Heading(string value)
        {
            text.PushFont(AtlasUi.Bold); text.PushColor(Teal); Line(value); text.Pop(); text.Pop();
        }
        void Render()
        {
            if (allowed.Length == 0) return;
            var actor = allowed[choice.Selected];
            var page = episode.CommandHistory(actor.Actor, after, 128, through);
            continuation = page.Next;
            text.Clear();
            Heading($"{actor.Actor} · записи {after + (page.Items.IsEmpty ? 0 : 1)}–{page.Next ?? through} из {through}");
            if (after == 0)
            {
                foreach (var message in episode.PlayerMessages(actor.Actor))
                {
                    Line($"{Episode.PlayerMessageLabel(message.Kind)} №{message.Number} · {Author(message.Author)} · редакция {message.Revision} · {DebriefText.Clock(message.SubmittedUs)}");
                    Line(message.Text);
                    Line(message.State == PlayerMessageState.Cancelled ? $"Отменено автором в {DebriefText.Clock(message.AnsweredUs!.Value)}." :
                        message.Response == null ? "Ответ командира не подтверждён." :
                        $"Ответ в {DebriefText.Clock(message.AnsweredUs!.Value)} · {message.Response}");
                }
                Line("");
            }
            foreach (var entry in page.Items)
            {
                Heading($"{DebriefText.Clock(entry.TimeUs)} · {entry.Source} · {TraceStage(entry.Kind)}");
                Line(entry.Detail);
                if (entry.Report is { } report)
                {
                    Line($"Источник: {report.Source} · замер №{report.Sequence} в {DebriefText.Clock(report.SampleUs)}");
                    Line("Путь донесения: " + string.Join(" → ", report.Receipts.Select(r =>
                        $"{r.Actor} ({DebriefText.Clock(r.ReceivedUs)})")));
                    if (report.Fact is { } fact) Line("Сообщённый факт: " + fact.Detail);
                }
                if (entry.Task is { } order)
                    Line($"Задача {order.Id} · {order.Operation} · получатель {order.Recipient}");
                if (entry.Decision?.Reply is { } reply)
                {
                    Line($"Ответ программы: {reply.Reason} · запросов {reply.Actions.Length}");
                    foreach (var issued in reply.Actions.Where(a => a.OperatorOrder != null).Select(a => a.OperatorOrder!))
                        Line($"Поручение {issued.Id} · редакция {issued.Revision} → {issued.Recipient} · {issued.Operation}" +
                            (issued.Program == null ? "" : " · " + issued.Program.Kind));
                }
                Line("");
            }
            if (page.Items.IsEmpty) Line("На этой странице доступных записей нет.");
            position.Text = $"Граница журнала · {through}";
            previous.Disabled = pages.Count == 0;
            next.Disabled = continuation == null;
            scroll.ScrollVertical = 0;
        }
        void Reset()
        {
            after = 0; pages.Clear();
            through = allowed.Length == 0 ? 0 : episode.EventsFor(allowed[choice.Selected].Actor).Count;
            Render();
        }
        choice.ItemSelected += _ => Reset();
        previous.Pressed += () => { if (pages.Count > 0) { after = pages.Pop(); Render(); } };
        next.Pressed += () => { if (continuation is { } value) { pages.Push(after); after = value; Render(); } };
        Reset();
    }

    private static string TraceStage(string kind) => kind switch
    {
        "intervention" => "Обращение игрока или исследователя",
        "player-response" => "Ответ командира",
        "decision" => "Решение программы",
        "command" => "Выдача запроса функции",
        "sent" => "Отправка по связи",
        "received" => "Доставка",
        "ack" => "Подтверждение получено",
        "action-refused" => "Запрос отклонён",
        "command-report" => "Донесение получено",
        "operator-order-admitted" => "Допуск поручения оператору",
        "operator-order-status" => "Состояние исполнения поручения",
        "operator-order-report" => "Ответ оператора получен",
        "operator-order-sent" => "Поручение оператору отправлено",
        "operator-order-received" => "Поручение доставлено оператору",
        "task-request" => "Задача отправлена по связи",
        "task" => "Задача получена",
        "command-parent" => "Изменение подчинения доставлено",
        "command-vehicle" => "Закрепление машины",
        "reinforcement-request" => "Заявка на пополнение",
        "reinforcement-decision" => "Решение по заявке",
        "reinforcement-approved" => "Пополнение одобрено",
        "reinforcement-received" => "Решение по пополнению получено",
        "reinforcement-report" => "Доклад о пополнении",
        "assignment-notice" => "Назначение управляющего подтверждено",
        "permission-notice" => "Разрешение получено",
        "control-answer" => "Ответ контроллера получен",
        _ => kind
    };
}
