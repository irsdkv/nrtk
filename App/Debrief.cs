using Godot;

namespace Nrtk;

public partial class Battle
{
    private void ShowResults()
    {
        if (!episode.Finished) return;
        var actor = perspectives[role];
        var known = actor == null ? null : episode.View(actor.Actor);
        var report = actor == null ? null : episode.ActorResult(actor.Actor);
        var research = actor == null ? episode.ResearchResults() : null;
        IReadOnlyList<Outcome> outcomes = report == null ? episode.Results : [report.Outcome];
        var contest = episode.Scenario.Contest;
        var current = workshop?.QuickDefenseResult(episode);
        bool repeatPersonal = DebriefText.RepeatPersonalDirective(report?.Objective, known?.Brief, current != null);
        ShowSheet("");
        sheet!.Color = AtlasUi.Paper;
        Put(AtlasUi.Brand(() => { CloseSheet(); ShowHome(); }), 20, 11, 128, 54);
        Put(new ColorRect { Color = new("59706a") }, 164, 25, 1, 26);
        Put(AtlasUi.Text("Разбор боя", 20, Colors.White, true), 189, 18, 260, 40);

        Label Text(string value, int x, int y, int w, int h, int size = 16, Color? tint = null, bool strong = false)
        {
            var label = AtlasUi.Text(value, size, tint ?? Ink, strong);
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            label.ClipText = true;
            label.MouseFilter = MouseFilterEnum.Pass;
            label.TooltipText = value;
            return Put(label, x, y, w, h);
        }
        Text(episode.Terrain.Name, 28, 88, 250, 40, 23, Ink, true);
        if (roles.ItemCount > 1)
        {
            var choice = Put(new OptionButton
            {
                Name = "ResultRole", FitToLongestItem = false, ClipText = true,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
            }, 285, 88, 246, 40);
            AtlasUi.StyleChoice(choice);
            for (int i = 0; i < roles.ItemCount; i++) choice.AddItem(roles.GetItemText(i));
            choice.Select(role);
            choice.TooltipText = "Чьи сведения · " + choice.Text;
            choice.ItemSelected += index =>
            {
                RemoveSheet();
                ChangeRole((int)index);
                ShowResults();
                sheet!.GetNode<OptionButton>("ResultRole").GrabFocus();
            };
        }
        else Text(roles.GetItemText(role), 286, 88, 245, 40, 15, Muted, true)
            .HorizontalAlignment = HorizontalAlignment.Right;

        var size = new Vector2I(535, 503);
        string mapNote;
        if (actor != null)
        {
            var marks = ActorSymbols(known!, TeamSides).ToList();
            Put(SummaryMap(size, known!.Map!, known.NowUs, marks), 12, 151, size.X, size.Y);
            mapNote = marks.Any(m => m.Kind == SummaryKind.Unit)
                ? "Последние известные позиции · значок не подтверждает сохранность машины"
                : "Позиции машин не получены · видны только доступные отметки";
        }
        else
        {
            var destroyed = research!.Equipment.Where(e => e.Destroyed).Select(e => e.Vehicle).ToHashSet();
            Put(CreateResearchMap(size, destroyed), 12, 151, size.X, size.Y);
            mapNote = "Состояние мира на финише · доступ исследователя";
        }
        Text(actor == null ? "КАРТА НА ФИНИШЕ" : "СВЕДЕНИЯ УЧАСТНИКА", 28, 126, 503, 25, 12, Muted, true);
        Text(mapNote, 28, 655, 503, 36, 13, Muted);

        const int left = 573, width = 559;
        string side = actor == null ? "Исследователь" : TeamPresentation.Name(actor.Side);
        string mode = actor != null && report?.Objective == null ? "Результат стороны" : Workshop.BattleTitle(contest?.Kind);
        if (report?.Objective?.Contest is { } task) mode += " · " + ContestRole(task);
        Text($"{side}  /  {mode}".ToUpperInvariant(), left, 86, width, 29, 13, Muted, true);
        string verdict = DebriefText.Verdict(outcomes, contest != null);
        int titleSize = AtlasUi.Display.GetStringSize(verdict, fontSize: 37).X <= width ? 37 : 29;
        var heading = Put(AtlasUi.Heading(verdict, titleSize), left, 119, width, 65);
        heading.Name = "DebriefVerdict";
        heading.ClipText = true;
        heading.TooltipText = verdict;
        heading.AddThemeColorOverride("font_color", outcomes.Any(o => o.Achieved) ? Teal : Red);
        Text("РЕШЕНИЕ СУДЬИ", left, 187, width, 23, 12, Muted, true);
        var objective = report?.Objective ?? (actor == null ? episode.ResearchSide(outcomes[0].Side).Objective : null);
        string reason = contest != null ? DebriefText.Referee(outcomes[0], objective, TeamSides) : report != null ? report.Outcome.Reason :
            string.Join(" · ", outcomes.Select(o => $"{TeamPresentation.Name(o.Side)}: {(o.Achieved ? "цель достигнута" : "цель не достигнута")}"));
        string? captureStory = objective?.Contest?.Kind is BattleKind.Position or BattleKind.Endurance
            ? DebriefText.CaptureStory(episode.CaptureHistory(actor?.Actor)) : null;
        Text(reason, left, 210, width, 62, 17, Ink, true).Name = "DebriefReason";
        Put(new ColorRect { Color = Rule }, left, 280, width, 1);

        if (captureStory != null)
        {
            Text("КАК ШЁЛ ЗАХВАТ", left, 292, 240, 22, 12, Muted, true);
            Text($"{DebriefText.Clock(episode.NowUs)} из {DebriefText.Clock(episode.Scenario.DurationUs)}", left + 290, 292,
                width - 290, 22, 14, Muted).HorizontalAlignment = HorizontalAlignment.Right;
            Text(captureStory, left, 316, width, 62, 14).Name = "DebriefStory";
        }
        else
        {
            Text(contest?.Kind == BattleKind.Endurance ? "ВРЕМЯ СОПРОТИВЛЕНИЯ" : "МОДЕЛЬНОЕ ВРЕМЯ", left, 292, 224, 22, 12, Muted, true);
            Text(DebriefText.Clock(episode.NowUs), left, 313, 220, 34, 24, Ink, true).Name = "DebriefElapsed";
            Text("из " + DebriefText.Clock(episode.Scenario.DurationUs), left, 346, 220, 24, 14, Muted);
            Text("УСЛОВИЕ ЦЕЛИ", left + 240, 292, width - 240, 22, 12, Muted, true);
            Text(DebriefObjective(report?.Objective, actor == null), left + 240, 315, width - 240, 60, 15);
        }

        string evidenceTitle, evidence, boundary;
        if (episode.PlayerScore is { } score && contest?.Kind == BattleKind.Endurance)
        {
            evidenceTitle = "ПОТЕРИ ТЕХНИКИ · ОБОРОНА " + TeamPresentation.Name(score.Side).ToUpperInvariant();
            evidence = $"У атаки — {score.Destroyed} кр.     У обороны — {score.Lost} кр.";
            boundary = current == null ? "Стоимость выведенных противником деталей. Она не определяет победу."
                : $"Смета на старте: {current.Cost} из {current.Limit} кр. Стоимость потерь не определяет победу.";
        }
        else if (report != null && actor != null)
        {
            var sample = DebriefText.Observation(report, actor.Vehicle);
            evidenceTitle = sample == null ? "ЧТО ИЗВЕСТНО УЧАСТНИКУ" : $"ПОСЛЕДНИЙ СНИМОК · {sample.Vehicle}".ToUpperInvariant();
            if (known!.Brief.Directive is { Author: TextAuthor.Player } order)
            {
                string instruction = string.Join(" ", order.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                if (instruction.Length > 64) instruction = instruction[..61] + "…";
                evidenceTitle = $"ВАШЕ УКАЗАНИЕ · {DebriefText.Clock(order.ChangedUs)} · {instruction}";
            }
            evidence = sample != null && report.Objective is { } observed
                ? DebriefText.HistoricalReading(sample, observed.Function, known.Brief.Directive?.Author == TextAuthor.Player)
                : report.Objective == null ? "Условия цели этому участнику неизвестны."
                : LastContestSample(known, compact: true);
            boundary = sample == null ? "Журнал содержит полученные сведения и решения этого участника."
                : $"Замер {DebriefText.Clock(sample.SampleUs!.Value)} → получен {DebriefText.Clock(sample.ReceivedUs!.Value)} " +
                    $"(доставка {(sample.ReceivedUs.Value - sample.SampleUs.Value) / 100_000 / 10m:0.#} с).";
            if (sample != null && episode.NowUs - sample.SampleUs >= actor.MaxAgeUs)
            {
                evidence += " · снимок устарел";
                boundary += " На финише состояние неизвестно.";
            }
            if (sample?.Vehicle == actor.Vehicle && DebriefText.EmptyCaptureWeapon(report.Objective, actor.Vehicle,
                known.Self, known.SelfReceivedUs))
            {
                evidence += " · зарядов нет";
                boundary += " В круге нужен исправный привод и опора на сушу. Заряды для захвата не нужны.";
            }
        }
        else if (research!.Candidates.Length > 0)
        {
            var candidate = research.Candidates.FirstOrDefault(c => !c.Achieved);
            if (candidate.Vehicle == null) candidate = research.Candidates[0];
            evidenceTitle = $"ПРОВЕРКА НА ФИНИШЕ · {TeamPresentation.Name(candidate.Side)}".ToUpperInvariant();
            evidence = candidate.Vehicle + " · " + (candidate.Problem ?? "в зоне, нужная функция доступна");
            boundary = "Это состояние на финише. Последовательность событий и причины отказов проверяйте в подробном разборе.";
        }
        else
        {
            evidenceTitle = "ПОТЕРИ И НАГРУЗКА · РАЗДЕЛЬНО";
            evidence = string.Join("   ·   ", research!.Sides.Select(s =>
                $"{TeamPresentation.Name(s.Side)}: машин разрушено {s.Destroyed}, людей потеряно {s.OnMapLosses}"));
            boundary = "Игровые потери людей учитываются на карте. Трудозатраты и ресурсы — в подробном разборе.";
        }
        Put(new ColorRect { Color = AtlasUi.Pale }, left, 386, width, 122);
        var evidenceHeading = Text(evidenceTitle, left + 14, 392, width - 28, 22, 11, Muted, true);
        if (known?.Brief.Directive is { Author: TextAuthor.Player } personal)
            evidenceHeading.TooltipText = $"Ваше указание в {AtlasUi.ElapsedClock(personal.ChangedUs)} · {personal.Text}";
        int evidenceSize = 16;
        while (evidenceSize > 14 && AtlasUi.Bold.GetMultilineStringSize(evidence, width: width - 28, fontSize: evidenceSize,
            brkFlags: TextServer.LineBreakFlag.Mandatory | TextServer.LineBreakFlag.WordBound | TextServer.LineBreakFlag.Adaptive).Y > 39)
            evidenceSize--;
        Text(evidence, left + 14, 416, width - 28, 39, evidenceSize, Ink, true).Name = "DebriefEvidence";
        var evidenceNote = Text(boundary, left + 14, 456, width - 28, 46, 13, Muted);
        if (report != null && actor != null)
        {
            var sample = DebriefText.Observation(report, actor.Vehicle);
            evidenceNote.TooltipText = sample?.SampleUs is { } at && sample.ReceivedUs is { } received
                ? $"{actor.Actor} · {sample!.Vehicle} · замер {AtlasUi.ElapsedClock(at)} → получен {AtlasUi.ElapsedClock(received)}.\n{boundary}"
                : boundary;
        }

        string suggestion = DebriefSuggestion(report, actor, current, research);
        Put(new ColorRect { Color = AtlasUi.Sage }, left, 512, width, 141);
        Put(new ColorRect { Color = AtlasUi.Teal }, left, 512, 3, 141);
        Text("ОДНА ПРАВКА ДЛЯ СЛЕДУЮЩЕГО БОЯ", left + 16, 518, width - 32, 24, 12, Muted, true);
        Text(suggestion, left + 16, 543, width - 32, 55, 15).Name = "DebriefSuggestion";
        void PrepareNext()
        {
            CloseSheet();
            if (current != null && workshop is { } panel)
            {
                EnterWorkshop(AtlasPage.Modes);
                panel.ChangeDefense(episode.Scenario, ShowResults, next =>
                {
                    if (episode == next) previousDefense = current;
                });
            }
            else EnterWorkshop(AtlasPage.Setup, episode);
        }
        void RepeatStart() { CloseSheet(); Restart(); }
        Action primaryAction = repeatPersonal ? RepeatStart : PrepareNext;
        Put(AtlasUi.ActionButton(repeatPersonal ? "Повторить без изменений  →" :
            current == null ? "Изменить исходную подготовку  →" : "Изменить состав обороны  →",
            primaryAction, AtlasAction.Primary), left + 16, 604, width - 32, 39)
            .Name = repeatPersonal ? "DebriefRetry" : "DebriefPrepare";
        Put(AtlasUi.ActionButton(episode.Scenario.CommandModel ? "Решения, поручения и донесения  ›" : "Сведения, события и границы вывода  ›", () =>
        {
            RemoveSheet();
            if (episode.Scenario.CommandModel) ShowCommandTrace();
            else ShowResultEvidence();
        }, AtlasAction.Link), left, 656, width, 32).Name = "DebriefDetails";

        Put(new ColorRect { Color = Rule }, 24, 695, 1112, 1);
        Put(AtlasUi.ActionButton("←  К началу", () => { CloseSheet(); ShowHome(); }, AtlasAction.Link), 24, 707, 143, 39);
        Text("Подготовка открывает исходные условия обеих сторон. Бой на диске не изменяется.",
            185, 703, 618, 47, 14, Muted);
        Action secondaryAction = repeatPersonal ? PrepareNext : RepeatStart;
        var secondary = Put(AtlasUi.ActionButton(repeatPersonal ? "Изменить исходную подготовку" : "Повторить без изменений", secondaryAction, AtlasAction.Secondary),
            831, 707, 305, 39);
        secondary.Name = repeatPersonal ? "DebriefPrepare" : "DebriefRetry";
        const string retryHint = "Начать на паузе с исходными условиями. Указания во время боя не переносятся. Внешние программы нужно подключить заново.";
        secondary.TooltipText = repeatPersonal ? "Открыть исходные условия этого боя для редактирования. Сохранение на диске не изменяется." : retryHint;
        if (repeatPersonal) sheet!.GetNode<Button>("DebriefRetry").TooltipText = retryHint;
    }

    private string DebriefObjective(GoalBrief? goal, bool researcher)
    {
        if (goal == null && !researcher) return "Участнику не сообщены условия цели.";
        var contest = goal?.Contest;
        if (contest?.ParticipationRule is { } actualRule) return actualRule;
        if (episode.Scenario.CommandModel && episode.Scenario.Contest is { } commandRules)
            return CommandScenarios.Rule(commandRules.Kind);
        var kind = contest?.Kind ?? episode.Scenario.Contest?.Kind;
        int hold = contest?.CaptureSeconds ?? episode.Scenario.Contest?.CaptureSeconds ?? 0;
        return kind switch
        {
            BattleKind.Position => $"Захват: {hold} с подряд без защитников. Оборона срывает захват до срока.",
            BattleKind.Endurance => $"Атака: {hold} с в круге без защитников или все цели уничтожены. Оборона: выдержать до срока.",
            BattleKind.Flag => "Атака: доставить флаг на свою базу. Оборона: не допустить доставки до срока.",
            BattleKind.Elimination => "Атака: уничтожить все цели. Оборона: сохранить одну платформу до срока.",
            _ when goal != null => GoalCondition(goal.Function),
            _ => "У каждой стороны своя цель. Обе проверяются на финише независимо."
        };
    }

    private string DebriefSuggestion(ActorReport? report, ActorProfile? actor, DefenseResult? current, ResearchResult? research)
    {
        if (episode.Scenario.CommandModel)
            return "Сверьте в журнале приказ, время исполнения и момент, когда штаб узнал результат.";
        if (current != null)
            return $"Замените одну машину в пределах {current.Limit} кр. Сравните время сопротивления и потери отдельно от сметы.";
        if (report?.Objective is { } goal && actor != null)
        {
            var brief = episode.View(actor.Actor).Brief;
            if (DebriefText.RepeatPersonalDirective(goal, brief, current != null))
                return $"Повторите тот же состав и исходный план. Не повторяйте указание №{brief.DirectiveRevision} участнику «{actor.Actor}». Сравните начало непрерывного захвата.";
            return goal.Contest is { } contest ? ContestRetry(contest.Kind, contest.Attacking) : ActorExperiment(report, actor, goal);
        }
        if (actor != null)
            return "Проверьте, кому в вашей стороне переданы цель и телеметрия. В следующем бою сравните время первого полученного снимка.";
        if (episode.Scenario.Contest is { } rules) return ContestRetry(rules.Kind);
        if (research != null)
        {
            var firstGoal = episode.Scenario.Goals[0];
            var candidates = research.Candidates.Where(c => c.Side == firstGoal.Side).ToArray();
            return TeamPresentation.Name(firstGoal.Side) + ": " + Experiment(firstGoal.Function,
                episode.Results.Single(o => o.Side == firstGoal.Side).Achieved,
                candidates.All(c => !c.InArea), candidates.Any(c => c.InArea && c.Problem == "Заряды закончились"));
        }
        return "Проверьте доступ к телеметрии выбранного участника. Сравните время первого полученного снимка.";
    }
}
