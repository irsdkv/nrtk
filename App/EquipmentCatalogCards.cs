using Godot;
using static Nrtk.AtlasUi;
using static Nrtk.EquipmentSource;

namespace Nrtk;

internal partial class EquipmentCatalog
{
    private void Pager(int number, int count, Action<int> change)
    {
        if (count == 1) return;
        var previous = Place(grid, ActionButton("Предыдущая", () => change(number - 1), White, Teal), 0, 544, 127, 38);
        previous.Disabled = number == 0;
        previous.Name = "PreviousPage";
        Line(grid, $"Страница {number + 1} из {count}", 132, 544, 268, 38, 15, Muted, true)
            .HorizontalAlignment = HorizontalAlignment.Center;
        var next = Place(grid, ActionButton("Далее  →", () => change(number + 1), White, Teal), 405, 544, 127, 38);
        next.Disabled = number == count - 1;
        next.Name = "NextPage";
    }

    private void Cards(Build selection, int offset = 0)
    {
        Clear(grid);
        var cards = pages[page];
        string name = Category(cards[0].Domain);
        string caption = source == Field ? name : $"{Library(source)}  ·  {name}";
        Line(grid, caption, 0, 0, 414, 28, 16, Ink, true);
        Line(grid, $"Всего · {pages.Sum(p => p.Length)}", 415, 0, 117, 28, 15, Muted)
            .HorizontalAlignment = HorizontalAlignment.Right;
        int height = cards.Length > 4 ? 159 : 244;
        for (int i = 0; i < cards.Length; i++)
        {
            var family = cards[i];
            var selected = family.Variants.FirstOrDefault(b => ReferenceEquals(b, selection));
            var build = selected ?? family.Variants[0];
            bool multiple = family.Variants.Length > 1;
            var card = ActionButton("", () =>
            {
                if (multiple)
                {
                    if (selected == null) explicitChoice = null;
                    Compare(family, build);
                }
                else
                {
                    explicitChoice = build;
                    Cards(build);
                }
            }, selected != null ? Teal : Rule, White);
            card.Name = $"Family{i}";
            Place(grid, card, i % 2 * 272, 36 + i / 2 * (height + 10), 260, height);
            int edge = selected != null ? 2 : 1;
            var inset = new ColorRect { Color = White, MouseFilter = MouseFilterEnum.Ignore };
            Place(card, inset, edge, edge, 260 - edge * 2, height - edge * 2);
            Place(inset, new ColorRect { Color = new("e4e8d9"), MouseFilter = MouseFilterEnum.Ignore },
                0, 0, 260 - edge * 2, height - 55 - edge);
            Place(card, MachinePortrait.Create(build), 3, 5, 254, height - 65);
            if (selected != null)
            {
                var mark = new ColorRect { Color = Teal, MouseFilter = MouseFilterEnum.Ignore };
                Place(card, mark, 227, 8, 24, 24);
                Line(mark, "✓", 0, 0, 24, 24, 16, White, true).HorizontalAlignment = HorizontalAlignment.Center;
            }
            string title = build.Id;
            string sub = source == Draft ? "Черновик" : $"Версия {build.Version}";
            if (source == Field)
            {
                var origin = build.Origin!;
                title = origin.Original;
                sub = $"{origin.Country} · {origin.Role}";
                if (multiple)
                {
                    var badge = new ColorRect { Color = Deep, MouseFilter = MouseFilterEnum.Ignore };
                    Place(card, badge, 8, 8, 108, 24);
                    Line(badge, $"Варианты · {family.Variants.Length}", 7, 0, 98, 24, 13, White, true);
                }
            }
            else sub += $" · {Purpose(build)}";
            Line(card, title, 11, height - 53, 238, 26, 17, Ink, true);
            Line(card, sub, 11, height - 29, 238, 23, 14, Muted);
            string price = "Цена не рассчитана";
            long? exact = source == Draft ? DraftPrice(build) : Prices.Quote(build).Total;
            if (exact is long minimum)
            {
                foreach (var variant in family.Variants)
                    if (!ReferenceEquals(variant, build)) minimum = Math.Min(minimum, Prices.Quote(variant).Total);
                price = (multiple ? "от " : "") + $"{minimum} кр.";
            }
            int width = 14 + (int)Math.Ceiling(Bold.GetStringSize(price, fontSize: 13).X);
            var tag = Line(card, price, (selected != null ? 222 : 252) - width, 8, width, 24, 13, Teal, true);
            tag.HorizontalAlignment = HorizontalAlignment.Center;
            tag.AddThemeStyleboxOverride("normal", new StyleBoxFlat { BgColor = White });
            card.TooltipText = $"{title}\n{sub}\n" + (exact.HasValue ? $"Со штатным запасом · {price}" : price)
                + (multiple ? "\nСравнить варианты" : "");
            if (selected != null) Preview(family, build, false, exact, offset);
        }
        int home = Array.FindIndex(pages, p => p.Any(f => f.Variants.Any(b => ReferenceEquals(b, selection))));
        void Show(int next) { page = next; Cards(selection); }
        if (page != home) Away(selection, home, () => Show(home));
        Pager(page, pages.Length, Show);
    }

    private static long? DraftPrice(Build build)
    {
        try
        {
            build.Validate();
            return Prices.Quote(build).Total;
        }
        catch (Exception e) when (e is ArgumentException or InvalidDataException or ArithmeticException)
        {
            return null;
        }
    }

    private void Away(Build selected, int number, Action back)
    {
        ClearPreview();
        Line(details, "ВЫБРАНО НА ДРУГОЙ СТРАНИЦЕ", 20, 18, 296, 24, 13, Muted, true);
        Place(details, MachinePortrait.Create(selected), 20, 55, 296, 160);
        string version = source == Draft ? "Черновик" : $"в. {selected.Version}";
        string name = source == Field ? $"{selected.Origin!.Original} · {selected.Origin.Variant ?? selected.Origin.Name}\n" : "";
        var caption = Text($"{name}{selected.Id} · {version}", 17, Ink, true);
        caption.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        caption.ClipText = true;
        caption.TooltipText = caption.Text;
        caption.MouseFilter = MouseFilterEnum.Pass;
        Place(details, caption, 20, 221, 296, 124);
        var hint = Text("Вернитесь к выбору или нажмите на другую карточку.", 16, Muted);
        hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        Place(details, hint, 20, 365, 296, 75);
        string shortName = source == Field ? selected.Origin!.Variant ?? selected.Origin.Original : selected.Id;
        string label = $"К «{shortName}» · стр. {number + 1}";
        if (Bold.GetStringSize(label, fontSize: 15).X > 280) label = $"К выбору на странице {number + 1}";
        Place(details, ActionButton(label, back), 20, 466, 296, 42).Name = "ReturnToSelection";
    }

    private void Compare(EquipmentFamily family, Build selection, int? pageNumber = null, int offset = 0,
        Action<Build>? returnToMatches = null)
    {
        Clear(grid);
        var variants = family.Variants;
        int home = Array.FindIndex(variants, b => ReferenceEquals(b, selection)) / PageSize;
        int number = pageNumber ?? home;
        int Scroll() => details.GetNodeOrNull<ScrollContainer>("Narrative")?.ScrollVertical ?? offset;
        void Show(int next) => Compare(family, selection, next, Scroll(), returnToMatches);

        string back = returnToMatches == null ? "←  К образцам" : "←  К найденным";
        void Return()
        {
            if (returnToMatches != null) returnToMatches(selection);
            else Cards(selection);
        }
        Place(grid, ActionButton(back, Return, Paper, Teal), 0, 0, 136, 32)
            .Name = "BackToFamilies";
        string original = selection.Origin!.Original;
        string caption = $"Варианты · {original}";
        if (Bold.GetStringSize(caption, fontSize: 17).X > 382) caption = original;
        if (returnToMatches != null) caption = "Серия без текстового фильтра";
        var title = Line(grid, caption, 148, 0, 382, 32, 17, Ink, true);
        title.MouseFilter = MouseFilterEnum.Pass;
        title.TooltipText = returnToMatches == null ? caption : $"{original} · без запроса «{search.Text}»";
        bool device = family.Domain == FieldDomain.Device;
        Line(grid, "Вариант и роль", 10, 35, 206, 40, 14, Muted, true);
        void Column(string text, int x, int width) =>
            Line(grid, text, x, 33, width, 42, 13, Muted, true).HorizontalAlignment = HorizontalAlignment.Center;
        Column(device ? "Масса, кг" : "Масса, кг\nс грузом", 220, 76);
        Column(device ? "Обзор, м" : "Груз, кг\nсвободно из", 297, 107);
        Column(device ? "Подавление, м" : "Скорость, м/с\nсейчас → 100%", 405, 122);

        int row = 0;
        foreach (var variant in variants.Skip(number * PageSize).Take(PageSize))
        {
            var origin = variant.Origin!;
            var stats = new Specs(variant);
            bool active = ReferenceEquals(variant, selection);
            long price = Prices.Quote(variant).Total;
            var color = active ? White : Ink;
            var button = ActionButton("", () =>
            {
                explicitChoice = variant;
                Compare(family, variant, number, Scroll(), returnToMatches);
            }, active ? Deep : White, color);
            button.Name = $"Variant{row}";
            button.TooltipText = $"{origin.Caption}\n{origin.Role} · {variant.Id} · в. {variant.Version}";
            Place(grid, button, 0, 78 + row++ * 76, 532, 70);
            string name = (active ? "✓  " : "") + (origin.Variant ?? origin.Name);
            bool longer = Bold.GetStringSize(name, fontSize: 16).X > 206;
            var label = Line(button, name, 10, 2, 206, longer ? 40 : 26, longer ? 14 : 16, color, true);
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            var role = Line(button, origin.Role, 10, longer ? 42 : 28, 206, longer ? 26 : 40, 14, active ? White : Muted);
            role.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            void Value(string text, int x, int width) =>
                Line(button, text, x, 2, width, 21, 15, color, true).HorizontalAlignment = HorizontalAlignment.Center;
            Value(stats.Mass, 220, 76);
            string? range = stats.Observation;
            string middle = stats.Preset.CapacityKg == 0 ? "—" : stats.Free;
            if (device) middle = range == null ? "—" : $"до {range}";
            Value(middle, 297, 107);
            Value((device ? stats.Suppression : stats.Speed) ?? "—", 405, 122);
            string channels = string.Join(", ", stats.Preset.Channels.Select(Channel));
            string observation = range == null ? "Без каналов наблюдения" :
                device ? $"Каналы · {channels}" : $"Обзор до {range} м · {channels}";
            Line(button, observation, 222, 24, 298, 21, 14, color).HorizontalAlignment = HorizontalAlignment.Right;
            string extra = stats.Trailer is { } kg ? $"Прицеп {kg} кг · " : "";
            Line(button, $"{extra}{stats.Preset.Minutes} мин · {price} кр.", 222, 46, 298, 21, 15, active ? White : Teal)
                .HorizontalAlignment = HorizontalAlignment.Right;
            if (active) Preview(family, selection, true, price, offset);
        }
        if (number != home) Away(selection, home, () => Show(home));
        Pager(number, (variants.Length + PageSize - 1) / PageSize, Show);
    }
}
