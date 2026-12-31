using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

public partial class Workshop
{
    private EnduranceSelection? enduranceSelection, quickEndurance, retryEndurance;
    private Scenario? retryEnduranceSource;
    private Catalog? quickDefenseCatalog;
    private static readonly int[] EnduranceMinutes = [60, 90, 120, 180];

    private Catalog MatchCatalog => new(supplied.Format, ReadyBuilds);
    private static string EnduranceName(Build build) => build.Origin?.Name ?? build.Id;
    private static string EnduranceRole(Build build) => string.Join(" · ", EquipmentGuide.Capabilities(build)
        .Where(s => s is not "движение" and not "радиосвязь").Take(3)) is { Length: > 0 } role ? role : "Наблюдение и связь";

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
        (Action Back, Action<Episode> Launched)? retry = null, string? focus = null)
    {
        if (retry == null) enduranceSelection = choice;
        else retryEndurance = choice;
        var catalog = MatchCatalog;
        var pass = Battle.ReadPreset("pass");
        var options = PreparedEndurance.DefenseOptions(catalog);
        slot = Math.Clamp(slot, 0, choice.Defenders.Length - 1);
        selected ??= choice.Defenders[slot];
        var (plan, quote) = choice.Estimate(pass, catalog);
        var current = choice.Defenders[slot];
        long remaining = plan.Budget!.Limit - quote.Total;
        bool hideFocus = GetViewport().GuiGetFocusOwner()?.HasFocus(true) == false;
        ModePage("Состав для обороны", "Выберите место слева и сборку справа. Замена меняет только выбранную платформу.",
            retry?.Back ?? (() => ShowMission(name, plan, choice)), retry == null ? "К задаче" : "К итогам");

        ModeText(modes, "Длительность", 24, 151, 112, 35, 14, true, A.Muted);
        var duration = A.Place(modes, new OptionButton { Name = "EnduranceDuration" }, 142, 151, 118, 36);
        A.StyleChoice(duration);
        foreach (int value in EnduranceMinutes) duration.AddItem(DurationCaption(value * 60_000_000L));
        duration.Select(Array.IndexOf(EnduranceMinutes, choice.Minutes));
        duration.ItemSelected += i => ShowEnduranceRoster(name, choice with { Minutes = EnduranceMinutes[i] }, slot, selected, retry, duration.Name);
        ModeText(modes, "Противник · всего", 282, 151, 143, 35, 14, true, A.Muted);
        var opposition = A.Place(modes, new SpinBox
        {
            Name = "EnduranceOpposition", MinValue = 12, MaxValue = choice.MaximumAttackers,
            Step = 1, Value = choice.Attackers, UpdateOnTextChanged = false
        }, 432, 151, 92, 36);
        opposition.TooltipText = $"От 12 до {choice.MaximumAttackers}. Вместе с вашими платформами и обеспечением — не более 300 машин. Резерв входит в число.";
        A.StyleField(opposition.GetLineEdit());
        opposition.AddThemeColorOverride("up_icon_modulate", A.Ink);
        opposition.AddThemeColorOverride("down_icon_modulate", A.Ink);
        foreach (string state in new[] { "up_hover", "up_pressed", "down_hover", "down_pressed" })
            opposition.AddThemeColorOverride(state + "_icon_modulate", A.Ink);
        foreach (string state in new[] { "up_disabled", "down_disabled" })
            opposition.AddThemeColorOverride(state + "_icon_modulate", A.Muted);
        opposition.ValueChanged += n => ShowEnduranceRoster(name, choice with { AttackerCount = (int)n }, slot, selected, retry, opposition.Name);
        A.Place(modes, A.ActionButton("По длительности", () => ShowEnduranceRoster(name,
            choice with { AttackerCount = null }, slot, selected, retry), AtlasAction.Link), 536, 151, 161, 36);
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
            roster.SetItemTooltip(row, $"Оборона {i + 1:00} · {Caption(build)}\n{EnduranceRole(build)}");
        }
        roster.Select(slot);
        roster.EnsureCurrentIsVisible();
        roster.ItemSelected += i => ShowEnduranceRoster(name, choice, (int)i, selected, retry, roster.Name);

        ModeText(modes, $"Сборка для места {slot + 1:00}", 540, 199, 596, 29, 16, true);
        var models = A.Place(modes, new OptionButton
        {
            Name = "EnduranceBuild", FitToLongestItem = false, ClipText = true
        }, 540, 235, 596, 40);
        A.StyleChoice(models);
        foreach (var build in options) models.AddItem($"{EnduranceName(build)} · в. {build.Version} · {Prices.Quote(build).Total} кр.");
        models.Select(Array.IndexOf(options, selected));
        models.TooltipText = "Готовые наземные машины и ваши сохранённые версии. Воздушная разведка и связь уже куплены отдельно.";
        models.ItemSelected += i => ShowEnduranceRoster(name, choice, slot, options[i], retry, models.Name);
        A.Place(modes, MachinePortrait.Create(selected), 540, 291, 142, 114);
        ModeText(modes, EnduranceName(selected), 700, 291, 436, 34, 24);
        var source = versions.Builds.Any(b => ReferenceEquals(b, selected)) ? EquipmentSource.Published :
            selected.Origin == null ? EquipmentSource.Example : EquipmentSource.Field;
        var descriptionScroll = A.Place(modes, new ScrollContainer
        {
            Name = "EnduranceDescription", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            FollowFocus = true
        }, 700, 330, 436, 134);
        A.StyleDetails(descriptionScroll, "Описание выбранной сборки");
        var description = A.Text(EquipmentGuide.Describe(selected, source), 15, A.Ink);
        description.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        description.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        descriptionScroll.AddChild(description);
        var (speed, range, charges) = EquipmentCatalog.Nominal(selected);
        ModeText(modes, $"По штату · до {speed:0.##} м/с · обзор до {range:0.##} м · зарядов {charges ?? 0}",
            540, 469, 596, 25, 14, tint: A.Muted);

        // Preview only the selected actions, never one full scenario per catalog row.
        var swapped = choice with { Defenders = [.. choice.Defenders.Select((b, i) => i == slot ? selected : b)] };
        bool same = current == selected;
        var comparison = ModeText(modes, same ? $"Назначена на место {slot + 1:00}" :
            $"Сейчас · {EnduranceName(current)} → {EnduranceName(selected)}", 540, 498, 596, 25, 16, true);
        comparison.TooltipText = comparison.Text;
        long swapTotal = same ? quote.Total : swapped.Estimate(pass, catalog).Quote.Total;
        bool canAdd = choice.Defenders.Length < PreparedEndurance.MaxDefenders && choice.Attackers < choice.MaximumAttackers;
        var added = choice with { Defenders = [.. choice.Defenders, selected] };
        long? addTotal = canAdd ? added.Estimate(pass, catalog).Quote.Total : null;
        long? addedStock = addTotal - quote.Total - Prices.Quote(selected).Total;
        bool canRemove = choice.Defenders.Length > PreparedEndurance.MinDefenders;
        var removed = choice with { Defenders = [.. choice.Defenders.Where((_, i) => i != slot)] };
        long? removeTotal = canRemove ? removed.Estimate(pass, catalog).Quote.Total : null;
        string Preview(long total) => $"{quote.Total:N0} → {total:N0} кр. · " +
            (total > quote.Limit ? $"не хватит {total - quote.Limit:N0}" : $"остаток {quote.Limit - total:N0}");
        ModeText(modes, same ? "" : Preview(swapTotal), 540, 524, 596, 24, 15,
            tint: swapTotal > quote.Limit ? A.Rust : A.Teal).Name = "EnduranceChangeQuote";
        var swap = A.Place(modes, A.ActionButton("Заменить выбранную", () => ShowEnduranceRoster(name, swapped,
            slot, selected, retry, "EnduranceBuild"), AtlasAction.Secondary), 540, 552, 250, 40);
        swap.Name = "EnduranceSwap";
        swap.Disabled = same;
        var add = A.Place(modes, A.ActionButton("+ Добавить" + (addTotal == null ? "" : $"\n{quote.Total:N0} → {addTotal:N0} кр."), () => ShowEnduranceRoster(name, added,
            added.Defenders.Length - 1, selected, retry, "EnduranceBuild"), addTotal > quote.Limit ? AtlasAction.Danger : AtlasAction.Secondary), 800, 548, 163, 47);
        add.AddThemeFontSizeOverride("font_size", 13);
        add.Name = "EnduranceAdd";
        add.Disabled = !canAdd;
        add.TooltipText = addTotal is { } total ? Preview(total) : choice.Defenders.Length == PreparedEndurance.MaxDefenders
            ? "Все 16 мест заняты. Для замены выберите место слева." : "Достигнут предел 300 машин. Уменьшите состав противника.";
        var remove = A.Place(modes, A.ActionButton("− Убрать" + (removeTotal == null ? "" : $"\n{quote.Total:N0} → {removeTotal:N0} кр."), () => ShowEnduranceRoster(name, removed,
            Math.Min(slot, removed.Defenders.Length - 1), selected, retry, "EnduranceRoster"), AtlasAction.Secondary), 973, 548, 163, 47);
        remove.AddThemeFontSizeOverride("font_size", 13);
        remove.Name = "EnduranceRemove";
        remove.Disabled = !canRemove;
        remove.TooltipText = removeTotal is { } less ? Preview(less) : "Нужны хотя бы 10 защищаемых платформ. Для экономии замените выбранную машину.";

        long front = quote.Lines.Where(l => plan.Goals.Single(g => g.Side == plan.Budget.Side).Vehicles!.Contains(l.Item)).Sum(l => l.Amount);
        ModeText(modes, $"Платформы {front:N0} кр. + обеспечение и запас {quote.Total - front:N0} кр.", 24, 600, 764, 27, 15, true);
        ModeText(modes, addedStock is > 0
            ? $"При добавлении сборки запас для неё стоит ещё {addedStock:N0} кр. Он уже включён в показанную сумму."
            : "Обеспечение: связь, воздушный обзор, 4 машины резерва, ремонт и батареи.",
            24, 630, 764, 48, 14, tint: A.Muted).VerticalAlignment = VerticalAlignment.Top;
        A.Place(modes, A.ActionButton("Полная смета   ›", () => ShowEnduranceCosts(quote), AtlasAction.Link),
            805, 600, 331, 34).Name = "EnduranceCosts";
        ModeText(modes, quote.Affordable ? $"Остаётся {remaining:N0} из {quote.Limit:N0} кр." : $"Не хватает {-remaining:N0} кр.\nЗамените или уберите машину.",
            805, 632, 331, 49, 16, true, quote.Affordable ? A.Teal : A.Rust).Name = "EnduranceBalance";
        A.Place(modes, new ColorRect { Color = A.Rule }, 24, 688, 1112, 1);
        ModeText(modes, $"Смета на бой · {quote.Total:N0} / {quote.Limit:N0} кр.", 24, 701, 640, 47, 20, true);
        ModeActions(name, plan, 699, 701, 437, retry?.Launched, choice, quote.Affordable);
        foreach (var button in modes.GetChildren().OfType<Button>())
            if (button.Disabled) button.FocusMode = FocusModeEnum.None;
        if (focus != null && modes.FindChild(focus, false, false) is Control target)
        {
            if (target is SpinBox number) number.GetLineEdit().GrabFocus(hideFocus);
            else target.GrabFocus(hideFocus);
        }
        else FocusChoice(swap.Disabled ? models : swap, hideFocus);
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
