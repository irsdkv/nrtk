using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

public partial class Workshop
{
    private EnduranceSelection? enduranceSelection, quickEndurance, retryEndurance;
    private Scenario? retryEnduranceSource;
    private Catalog? quickDefenseCatalog;
    private static readonly int[] EnduranceMinutes = [60, 90, 120, 180];
    private EnduranceCatalogEntry[] enduranceCatalog = [];

    private Catalog MatchCatalog => new(supplied.Format, ReadyBuilds);
    private string EnduranceName(Build build) => EnduranceCatalogEntry.NameOf(build,
        versions.Builds.Any(b => ReferenceEquals(b, build)));

    private EnduranceCatalogEntry[] EnduranceOptions(Catalog catalog)
    {
        var builds = PreparedEndurance.DefenseOptions(catalog);
        if (!builds.SequenceEqual(enduranceCatalog.Select(e => e.Build), ReferenceEqualityComparer.Instance))
            enduranceCatalog = [.. builds.Select(b => EnduranceCatalogEntry.Inspect(b,
                versions.Builds.Any(v => ReferenceEquals(v, b))))];
        return enduranceCatalog;
    }

    private static string EnduranceRow(EnduranceCatalogEntry entry)
    {
        string Fit(string text, float width)
        {
            if (A.Body.GetStringSize(text, fontSize: 14).X <= width) return text;
            while (text.Length > 1 && A.Body.GetStringSize(text + "…", fontSize: 14).X > width)
                text = text[..^1];
            return text + "…";
        }
        // Price stays visible even for a long personal name or a combined toolkit.
        string suffix = $" · в.{entry.Build.Version} · {entry.Price:N0} кр.";
        return Fit(entry.Name, 252 - A.Body.GetStringSize(suffix, fontSize: 14).X) + suffix +
            "\n" + Fit(entry.Role, 252);
    }

    private void ShowPreparedEndurance(string name, Scenario plan, EnduranceSelection choice, bool hideFocus)
    {
        const int x = 586, w = 550;
        var budget = plan.Budget!;
        var catalog = MatchCatalog;
        var quote = Prices.Quote(plan, catalog, budget.Side);
        ModeText(modes, "ВАША ЗАДАЧА   /   СИНИЕ · ОБОРОНА", x, 152, w, 26, 14, true, A.Teal);
        ModeText(modes, "Удержите позицию", x, 182, w, 43, 29);
        ModeText(modes, $"Красные захватят круг за {plan.Contest!.CaptureSeconds} с без ваших машин с рабочим приводом. " +
            "Въезд защитника обнуляет отсчёт. Уничтожение всех выбранных платформ также завершит бой поражением.",
            x, 236, w, 105, 17).VerticalAlignment = VerticalAlignment.Top;
        A.Place(modes, new ColorRect { Color = A.Rule }, x, 350, w, 1);
        ModeText(modes, $"ВЫ · {choice.Defenders.Length} ПЛАТФОРМ + ОБЕСПЕЧЕНИЕ", x, 365, w, 26, 14, true);
        ModeText(modes, $"{quote.Total:N0} из {budget.Limit:N0} кредитов", x, 395, w, 42, 28);
        ModeText(modes, "Обеспечение и запас уже оплачены. Резерв не заменяет защищаемые платформы. " +
            "«Без воздействия» бережёт заряды, «Воздействуй» разрешает огонь. Ремонт узла расходует материал и не пополняет заряды. " +
            "Купленный резерв выходит частями. Его можно запросить раньше.",
            x, 445, w, 114, 15).VerticalAlignment = VerticalAlignment.Top;
        ModeText(modes, $"ПРОТИВНИК · {choice.Attackers} МАШИН ВСЕГО", x, 572, w, 26, 14, true, A.Rust);
        ModeText(modes, "12 начинают на карте, остальные прибывают из конечного резерва. " +
            "Новые машины не создаются. Связь, прибытие и снабжение могут нарушиться в бою.", x, 605, w, 63, 15)
            .VerticalAlignment = VerticalAlignment.Top;
        ModeText(modes, $"Продержитесь {ModeTime(plan)}. По истечении времени побеждает оборона.",
            24, 698, 830, 50, 16, true);
        var choose = A.Place(modes, A.ActionButton("Собрать отряд   →", () => ShowEnduranceRoster(name, choice), AtlasAction.Primary),
            908, 701, 228, 47);
        choose.Name = "ChooseDefense";
        FocusChoice(choose, hideFocus);
    }

    private void ShowEnduranceRoster(string name, EnduranceSelection choice, int slot = 0, Build? selected = null,
        (Action Back, Action<Episode> Launched)? retry = null, string? focus = null, EndurancePurpose? purpose = null)
    {
        if (retry == null) enduranceSelection = choice;
        else retryEndurance = choice;
        var catalog = MatchCatalog;
        var pass = Battle.ReadPreset("pass");
        var entries = EnduranceOptions(catalog);
        slot = Math.Clamp(slot, 0, choice.Defenders.Length - 1);
        selected ??= choice.Defenders[slot];
        var preview = entries.Single(e => ReferenceEquals(e.Build, selected));
        purpose ??= preview.Preferred;
        var options = entries.Where(e => e.Matches(purpose.Value)).OrderBy(e => e.Name).ThenBy(e => e.Build.Version).ToArray();
        var (plan, quote) = choice.Estimate(pass, catalog);
        var current = choice.Defenders[slot];
        long remaining = plan.Budget!.Limit - quote.Total;
        bool hideFocus = GetViewport().GuiGetFocusOwner()?.HasFocus(true) == false;
        SpinBox opposition = null!;
        bool redrawPending = false, oppositionEdited = false;
        ModePage("Состав для обороны", "Выберите место слева и сборку справа. Замена меняет только выбранную платформу.",
            retry?.Back ?? (() =>
            {
                var next = WithOpposition(choice);
                ShowMission(name, next.Prepare(pass, catalog), next);
            }), retry == null ? "К задаче" : "К итогам");

        ModeText(modes, "Длительность", 24, 151, 112, 35, 14, true, A.Muted);
        var duration = A.Place(modes, new OptionButton { Name = "EnduranceDuration" }, 142, 151, 118, 36);
        A.StyleChoice(duration);
        foreach (int value in EnduranceMinutes) duration.AddItem(DurationCaption(value * 60_000_000L));
        duration.Select(Array.IndexOf(EnduranceMinutes, choice.Minutes));
        ModeText(modes, "Противник · всего", 282, 151, 143, 35, 14, true, A.Muted);
        opposition = A.Place(modes, new SpinBox
        {
            Name = "EnduranceOpposition", MinValue = 12, MaxValue = choice.MaximumAttackers,
            Step = 1, Value = choice.Attackers, UpdateOnTextChanged = false
        }, 432, 151, 92, 36);
        opposition.TooltipText = $"От 12 до {choice.MaximumAttackers}. Вместе с вашими платформами и обеспечением — не более 300 машин. Резерв входит в число.";
        A.StyleField(opposition.GetLineEdit());
        // Recolor local copies of the engine's DPI icons; never mutate shared theme resources.
        var arrowIcons = new Dictionary<(ulong, Color), DpiTexture>();
        foreach (string state in new[] { "up", "up_hover", "up_pressed", "up_disabled",
                     "down", "down_hover", "down_pressed", "down_disabled" })
        {
            var original = (DpiTexture)opposition.GetThemeIcon(state);
            var color = state.EndsWith("_disabled", StringComparison.Ordinal) ? A.Muted : A.Ink;
            var key = (original.GetInstanceId(), color);
            if (!arrowIcons.TryGetValue(key, out var icon))
            {
                var colors = original.ColorMap.Duplicate();
                colors[Colors.White] = color;
                icon = DpiTexture.CreateFromString(original.GetSource(), original.BaseScale, original.Saturation, colors);
                icon.FixAlphaBorder = original.FixAlphaBorder;
                icon.PremultAlpha = original.PremultAlpha;
                arrowIcons.Add(key, icon);
            }
            opposition.AddThemeIconOverride(state, icon);
            opposition.AddThemeColorOverride(state + "_icon_modulate", Colors.White);
        }
        // Keep the emitter alive until its native input handling has finished.
        opposition.GetLineEdit().TextChanged += _ => oppositionEdited = true;
        opposition.GetLineEdit().GuiInput += input =>
        {
            if (input is InputEventKey { Pressed: true } key &&
                (key.Unicode >= 32 && !key.CtrlPressed && !key.MetaPressed ||
                new[] { "ui_text_backspace", "ui_text_delete", "ui_cut", "ui_paste", "ui_undo", "ui_redo" }.Any(action => key.IsAction(action))))
                oppositionEdited = true;
        };
        opposition.ValueChanged += _ =>
        {
            oppositionEdited = false;
            choice = choice with { AttackerCount = (int)opposition.Value };
            if (retry == null) enduranceSelection = choice;
            else retryEndurance = choice;
            if (redrawPending) return;
            redrawPending = true;
            Callable.From(() =>
            {
                redrawPending = false;
                if (!IsInstanceValid(opposition) || !opposition.IsVisibleInTree()) return;
                ShowEnduranceRoster(name, choice,
                    slot, selected, retry, opposition.Name, purpose);
            }).CallDeferred();
        };
        EnduranceSelection WithOpposition(EnduranceSelection next)
        {
            if (oppositionEdited)
            {
                opposition.Apply();
                oppositionEdited = false;
            }
            return next with { AttackerCount = opposition.Value == choice.Attackers ? choice.AttackerCount : (int)opposition.Value };
        }
        duration.ItemSelected += i => ShowEnduranceRoster(name, WithOpposition(choice with { Minutes = EnduranceMinutes[i] }),
            slot, selected, retry, duration.Name, purpose);
        A.Place(modes, A.ActionButton("По длительности", () => ShowEnduranceRoster(name,
            choice with { AttackerCount = null }, slot, selected, retry, purpose: purpose), AtlasAction.Link), 536, 151, 161, 36);
        ModeText(modes, $"Всего с резервом · {plan.Vehicles.Length} / 300", 730, 151, 406, 35, 15, true, A.Muted)
            .HorizontalAlignment = HorizontalAlignment.Right;

        ModeText(modes, $"Ваши защищаемые платформы · {choice.Defenders.Length} / {PreparedEndurance.MaxDefenders}",
            24, 199, 490, 29, 16, true);
        ModeText(modes, "Все начинают на карте. Хотя бы одна из них должна уцелеть.", 24, 229, 490, 37, 14, tint: A.Muted);
        var roster = A.Place(modes, new ItemList
        {
            Name = "EnduranceRoster", FixedColumnWidth = 464, SameColumnWidth = true,
            SelectMode = ItemList.SelectModeEnum.Single
        }, 24, 270, 490, 316);
        roster.AddThemeFontOverride("font", A.Body);
        roster.AddThemeFontSizeOverride("font_size", 15);
        roster.AddThemeColorOverride("font_color", A.Ink);
        roster.AddThemeColorOverride("font_selected_color", A.White);
        roster.AddThemeConstantOverride("v_separation", 14);
        roster.AddThemeStyleboxOverride("panel", Box(A.White));
        StylePartRows(roster, Box(A.Deep));
        for (int i = 0; i < choice.Defenders.Length; i++)
        {
            var build = choice.Defenders[i];
            int row = roster.AddItem($"{i + 1:00}   {EnduranceName(build)} · {Prices.Quote(build).Total} кр.");
            roster.SetItemTooltip(row, $"Оборона {i + 1:00} · {Caption(build)}\n{entries.Single(e => ReferenceEquals(e.Build, build)).Role}");
        }
        roster.Select(slot);
        roster.EnsureCurrentIsVisible();
        var candidateSlot = ModeText(modes, $"Кандидат на место {slot + 1:00}", 540, 199, 290, 29, 16, true);
        var purposes = A.Place(modes, new OptionButton { Name = "EndurancePurpose" }, 837, 195, 299, 36);
        A.StyleChoice(purposes);
        foreach (string caption in new[] { "Орудия", "Обзор без орудия", "Обеспечение", "Все подходящие" })
            purposes.AddItem(caption);
        purposes.Select((int)purpose.Value);
        purposes.TooltipText = "По установленному оборудованию. Фильтр не меняет состав и открытую карточку. Все подходящие машины доступны в последнем разделе.";
        purposes.ItemSelected += i => ShowEnduranceRoster(name, WithOpposition(choice), slot, selected, retry, purposes.Name, (EndurancePurpose)i);
        var models = A.Place(modes, new ItemList
        {
            Name = "EnduranceBuild", FixedColumnWidth = 260, SameColumnWidth = true, MaxTextLines = 2,
            IconMode = ItemList.IconModeEnum.Top,
            SelectMode = ItemList.SelectModeEnum.Single,
            AccessibilityName = "Сборки для сравнения. Выбор не меняет состав."
        }, 540, 235, 288, 224);
        models.AddThemeFontOverride("font", A.Body);
        models.AddThemeFontSizeOverride("font_size", 14);
        models.AddThemeColorOverride("font_color", A.Ink);
        models.AddThemeColorOverride("font_selected_color", A.White);
        models.AddThemeConstantOverride("v_separation", 12);
        models.AddThemeStyleboxOverride("panel", Box(A.White));
        StylePartRows(models, Box(A.Deep));
        var emptyModels = ModeText(modes, "В разделе нет сборок.\nВыберите «Все подходящие».", 552, 247, 264, 70, 14, tint: A.Muted);
        void FillModels()
        {
            models.Clear();
            foreach (var entry in options)
            {
                int row = models.AddItem(EnduranceRow(entry));
                models.SetItemTooltip(row, $"{Caption(entry.Build)} · {(entry.Personal ? "Моя версия" : entry.Build.Origin == null ? "Игровая сборка" : "Игровой аналог")}\n" +
                    $"{entry.Role} · {entry.Price:N0} кр. за сборку\n{entry.Brief}");
            }
            int modelIndex = Array.FindIndex(options, e => ReferenceEquals(e.Build, selected));
            if (modelIndex >= 0)
            {
                models.Select(modelIndex);
                models.EnsureCurrentIsVisible();
            }
            emptyModels.Visible = options.Length == 0;
        }
        FillModels();
        models.TooltipText = "Выбор открывает сравнение, но не покупает машину. Цена строки — сборка без дополнительного запаса. Полная смета показана ниже.";
        var candidatePanel = A.Place(modes, new Control
        {
            Name = "EnduranceCandidate", MouseFilter = MouseFilterEnum.Ignore
        }, 0, 0, 1160, 760);
        void RefreshCandidate(Build candidate)
        {
            selected = candidate;
            var entry = entries.Single(e => ReferenceEquals(e.Build, candidate));
            foreach (var child in candidatePanel.GetChildren())
            {
                candidatePanel.RemoveChild(child);
                child.QueueFree();
            }
            A.Place(candidatePanel, MachinePortrait.Create(candidate), 842, 235, 96, 82);
            var previewName = ModeText(candidatePanel, EnduranceName(candidate), 946, 235, 190, 52, 20);
            previewName.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            previewName.TooltipText = $"{Caption(candidate)} · {(entry.Personal ? "Моя версия" : "Готовая сборка")}";
            ModeText(candidatePanel, (ReferenceEquals(current, candidate) ? "В составе" : "Кандидат") +
                $"\nВерсия {candidate.Version}" + (entry.Personal ? " · моя" : ""),
                946, 280, 190, 44, 13, true, A.Muted).Name = "EndurancePreviewKind";
            var descriptionScroll = A.Place(candidatePanel, new ScrollContainer
            {
                Name = "EnduranceDescription", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
                FollowFocus = true
            }, 842, 329, 294, 130);
            A.StyleDetails(descriptionScroll, "Описание выбранной сборки");
            string descriptionText = entry.Brief;
            if (candidate.PayloadOptions().Any(p => candidate.Design.Installed(p.Part) && p.Effect.Impact.WorkReachM > 0) &&
                plan.Map == "district-ruins-1" && plan.Sites.Contains(new("Восточный обход · завал", SiteKind.Rubble,
                    new(new(1700, 1110), 8, 1.5))))
                descriptionText += "\n\nУ восточного края позиции есть завал. Подъедьте к его краю и подставьте координаты свежей отметки " +
                    "в команду «Работай X Y 0». Обычные руины не разбираются.";
            var description = A.Text(descriptionText, 14, A.Ink);
            description.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            description.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            descriptionScroll.AddChild(description);
            var (speed, range, charges) = EquipmentCatalog.Nominal(candidate);
            string stock = charges is { } count ? $"зарядов {count}" : "без орудия";
            ModeText(candidatePanel, $"По штату · до {speed:0.##} м/с · обзор до {range:0.##} м · {stock}",
                540, 469, 596, 25, 14, tint: A.Muted);

            // Preview only the candidate actions, never one full scenario per catalog row.
            var swapped = choice with { Defenders = [.. choice.Defenders.Select((b, i) => i == slot ? candidate : b)] };
            bool same = current == candidate;
            var comparison = ModeText(candidatePanel, same ? $"Назначена на место {slot + 1:00}" :
                $"Место {slot + 1:00} · {EnduranceName(current)} в.{current.Version} → {EnduranceName(candidate)} в.{candidate.Version}",
                540, 498, 596, 25, 16, true);
            comparison.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            comparison.TooltipText = comparison.Text;
            long swapTotal = same ? quote.Total : swapped.Estimate(pass, catalog).Quote.Total;
            bool canAdd = choice.Defenders.Length < PreparedEndurance.MaxDefenders && choice.Attackers < choice.MaximumAttackers;
            var added = choice with { Defenders = [.. choice.Defenders, candidate] };
            long? addTotal = canAdd ? added.Estimate(pass, catalog).Quote.Total : null;
            long? addedStock = addTotal - quote.Total - Prices.Quote(candidate).Total;
            bool canRemove = choice.Defenders.Length > PreparedEndurance.MinDefenders;
            var removed = choice with { Defenders = [.. choice.Defenders.Where((_, i) => i != slot)] };
            long? removeTotal = canRemove ? removed.Estimate(pass, catalog).Quote.Total : null;
            string Preview(long total) => $"{quote.Total:N0} → {total:N0} кр. · " +
                (total > quote.Limit ? $"не хватит {total - quote.Limit:N0}" : $"остаток {quote.Limit - total:N0}");
            ModeText(candidatePanel, same ? "" : Preview(swapTotal), 540, 524, 596, 24, 15,
                tint: swapTotal > quote.Limit ? A.Rust : A.Teal).Name = "EnduranceChangeQuote";
            var swap = A.Place(candidatePanel, A.ActionButton("Заменить выбранную", () => ShowEnduranceRoster(name, WithOpposition(swapped),
                slot, candidate, retry, "EnduranceBuild", purpose), AtlasAction.Secondary), 540, 552, 250, 40);
            swap.Name = "EnduranceSwap";
            swap.Disabled = same;
            var add = A.Place(candidatePanel, A.ActionButton("+ Добавить" + (addTotal == null ? "" : $"\n{quote.Total:N0} → {addTotal:N0} кр."), () =>
            {
                var next = WithOpposition(choice);
                if (next.Defenders.Length < PreparedEndurance.MaxDefenders && next.Attackers < next.MaximumAttackers)
                    ShowEnduranceRoster(name, next with { Defenders = added.Defenders },
                        added.Defenders.Length - 1, candidate, retry, "EnduranceBuild", purpose);
                else ShowEnduranceRoster(name, next, slot, selected, retry, opposition.Name, purpose);
            }, addTotal > quote.Limit ? AtlasAction.Danger : AtlasAction.Secondary), 800, 548, 163, 47);
            add.AddThemeFontSizeOverride("font_size", 13);
            add.Name = "EnduranceAdd";
            add.Disabled = !canAdd;
            add.TooltipText = addTotal is { } total ? Preview(total) : choice.Defenders.Length == PreparedEndurance.MaxDefenders
                ? "Все 16 мест заняты. Для замены выберите место слева." : "Достигнут предел 300 машин. Уменьшите состав противника.";
            var remove = A.Place(candidatePanel, A.ActionButton("− Убрать" + (removeTotal == null ? "" : $"\n{quote.Total:N0} → {removeTotal:N0} кр."), () => ShowEnduranceRoster(name, WithOpposition(removed),
                Math.Min(slot, removed.Defenders.Length - 1), retry: retry, focus: "EnduranceRoster"), AtlasAction.Secondary), 973, 548, 163, 47);
            remove.AddThemeFontSizeOverride("font_size", 13);
            remove.Name = "EnduranceRemove";
            remove.Disabled = !canRemove;
            remove.TooltipText = removeTotal is { } less ? Preview(less) : "Нужны хотя бы 10 защищаемых платформ. Для экономии замените выбранную машину.";

            ModeText(candidatePanel, addedStock is > 0
                ? $"При добавлении сборки запас для неё стоит ещё {addedStock:N0} кр. Он уже включён в показанную сумму."
                : "Обеспечение: связь, воздушный обзор, 4 машины резерва, ремонт и батареи.",
                24, 630, 764, 48, 14, tint: A.Muted).VerticalAlignment = VerticalAlignment.Top;
            foreach (var button in candidatePanel.GetChildren().OfType<Button>())
                if (button.Disabled) button.FocusMode = FocusModeEnum.None;
        }
        RefreshCandidate(selected);
        // A new target starts at its installed build without detaching the emitting list.
        roster.ItemSelected += i =>
        {
            choice = WithOpposition(choice);
            slot = (int)i;
            current = choice.Defenders[slot];
            selected = current;
            purpose = entries.Single(e => ReferenceEquals(e.Build, current)).Preferred;
            options = entries.Where(e => e.Matches(purpose.Value)).OrderBy(e => e.Name).ThenBy(e => e.Build.Version).ToArray();
            purposes.Select((int)purpose.Value);
            candidateSlot.Text = $"Кандидат на место {slot + 1:00}";
            FillModels();
            RefreshCandidate(current);
        };
        // Keep the list, focus, scroll and incremental-search buffer alive while browsing.
        models.ItemSelected += i => RefreshCandidate(options[i].Build);

        long front = quote.Lines.Where(l => plan.Goals.Single(g => g.Side == plan.Budget.Side).Vehicles!.Contains(l.Item)).Sum(l => l.Amount);
        ModeText(modes, $"Платформы {front:N0} кр. + обеспечение и запас {quote.Total - front:N0} кр.", 24, 600, 764, 27, 15, true);
        A.Place(modes, A.ActionButton("Полная смета   ›", () => ShowEnduranceCosts(quote), AtlasAction.Link),
            805, 600, 331, 34).Name = "EnduranceCosts";
        ModeText(modes, quote.Affordable ? $"Остаётся {remaining:N0} из {quote.Limit:N0} кр." : $"Не хватает {-remaining:N0} кр.\nЗамените или уберите машину.",
            805, 632, 331, 49, 16, true, quote.Affordable ? A.Teal : A.Rust).Name = "EnduranceBalance";
        A.Place(modes, new ColorRect { Color = A.Rule }, 24, 688, 1112, 1);
        ModeText(modes, $"Смета на бой · {quote.Total:N0} / {quote.Limit:N0} кр.", 24, 701, 640, 47, 20, true);
        ModeActions(name, plan, 699, 701, 437, retry?.Launched, choice, quote.Affordable, () =>
        {
            if (!IsInstanceValid(opposition) || !opposition.IsVisibleInTree()) return (null, null, false);
            var next = WithOpposition(choice);
            var current = next.Estimate(pass, catalog);
            return (current.Plan, next, current.Quote.Affordable);
        });
        foreach (var button in modes.GetChildren().OfType<Button>())
            if (button.Disabled) button.FocusMode = FocusModeEnum.None;
        if (focus != null && modes.FindChild(focus, false, false) is Control target)
        {
            if (target is SpinBox number) number.GetLineEdit().GrabFocus(hideFocus);
            else target.GrabFocus(hideFocus);
        }
        else FocusChoice(models, hideFocus);
    }

    private void ShowEnduranceCosts(PriceQuote quote)
    {
        var dialog = new AcceptDialog { Title = "Смета обороны · кредиты на один бой", OkButtonText = "Закрыть" };
        var body = A.DialogText(720, 460);
        body.Text = $"Всего {quote.Total:N0} из {quote.Limit:N0} кр.\n" +
            "Учтены выбранные платформы, обеспечение на карте и в резерве, ремонт и сменные батареи. Люди не входят в смету.\n\n" +
            string.Join("\n", quote.Lines.GroupBy(l => l.Item).Select(group =>
                $"{group.Key} · {group.Sum(l => l.Amount):N0} кр.\n" +
                string.Join("\n", group.Select(l => $"  {l.Detail} — {l.Amount} кр."))));
        A.ShowDialog(this, dialog, body);
    }
}
