using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

public partial class Workshop
{
    private enum PartShelf { Templates, Assembly, Personal }
    private sealed record PartEntry(PartProfile Profile, string? Slot = null, PartSnapshot? Saved = null)
    {
        public PartSnapshot? Snapshot(Build? donor) =>
            Slot == null ? Saved?.Copy() : PartSnapshot.Capture(donor!, Slot);
    }

    private Build PartCandidate(PartEntry entry, PartSnapshot? snapshot)
    {
        var next = WithLoosePart(snapshot?.Profile ?? entry.Profile);
        next.Design.Validate(false);
        return snapshot?.Bind(draft, next, next.Design.Parts[^1].Id) ?? next;
    }

    private int PreferredPart(PartEntry[] entries, Build? donor, bool mountFiltered)
    {
        int? loose = null;
        for (int i = 0; i < entries.Length; i++)
        {
            try
            {
                var entry = entries[i];
                var next = PartCandidate(entry, entry.Snapshot(donor));
                next.Validate();
                _ = Prices.Quote(next).Total;
                if (mountFiltered || MountChoices(next.Design, next.Design.Parts[^1], out _).Count > 0)
                    return i;
                loose ??= i;
            }
            catch (Exception error) when (error is ArgumentException or InvalidDataException or ArithmeticException)
            {
                // Keep repairable entries in the list. Inspect explains the actual problem on selection.
            }
        }
        return loose ?? 0;
    }

    private void BrowseParts(Build? focus)
    {
        var shade = A.Place(this, new ColorRect { Color = new("102b2aba") }, 0, 0, 1160, 760);
        var dialog = new Window
        {
            Name = "PartBrowser", Visible = false, Borderless = true, Transient = true, Exclusive = true,
            Unresizable = true, MinSize = new(1064, 688)
        };
        shade.AddChild(dialog);
        void Close()
        {
            dialog.Hide();
            shade.QueueFree();
        }
        dialog.CloseRequested += Close;
        dialog.WindowInput += e =>
        {
            if (e.IsActionPressed("ui_cancel")) Close();
        };
        var paper = new ColorRect { Color = A.Paper, Size = dialog.MinSize };
        dialog.AddChild(paper);
        A.Place(paper, A.Text("Комплектующие", 31, A.Ink), 28, 16, 380, 46).AddThemeFontOverride("font", A.Display);
        bool canAdd = openedConstructor && !dirty && trial == null;
        string recipient = openedConstructor
            ? $"Рабочая копия «{title.Text}»" + (SavedVersion ? $"  ·  основа «{Caption(baseline)}»" : "") +
                (TargetCaption == null ? "" : $"  ·  для «{TargetCaption}»")
            : "Для установки откройте нужную машину в конструкторе и нажмите «+ Модуль».";
        var address = A.Place(paper, A.Text(recipient, 16, A.Teal, true), 28, 65, 1008, 28);
        address.ClipText = true;
        address.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        address.MouseFilter = MouseFilterEnum.Pass;
        address.TooltipText = recipient;
        A.Place(paper, new ColorRect { Color = A.Rule }, 28, 102, 1008, 1);
        A.Place(paper, new ColorRect { Color = A.Pale }, 494, 118, 542, 478);
        var scroll = A.Place(paper, new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        }, 515, 134, 510, 446);
        var details = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        details.AddThemeConstantOverride("separation", 8);
        scroll.AddChild(details);
        var shelf = focus == null ? PartShelf.Templates : PartShelf.Assembly;
        var search = A.Place(paper, Field(""), 28, 171, 444, 37);
        search.Name = "PartSearch";
        search.ClearButtonEnabled = true;
        var donor = A.Place(paper, Choice([]), 28, 216, 444, 37);
        donor.Name = "PartDonor";
        donor.AllowReselect = true;
        var kinds = Enum.GetValues<PartKind>().Skip(1).ToArray();
        var type = A.Place(paper, Choice(kinds.Select(NameOf).Prepend("Все типы узлов")), 28, 261, 444, 37);
        type.Name = "PartKind";
        var mount = A.Place(paper, Choice(["Любое крепление", "Есть место для примерки"]), 236, 261, 236, 37);
        mount.Name = "PartMount";
        mount.Visible = canAdd;
        if (canAdd) type.Size = new(200, 37);
        var list = A.Place(paper, new ItemList
        {
            Name = "PartList", AllowReselect = true, FixedColumnWidth = 406
        }, 28, 310, 444, 286);
        list.AddThemeFontOverride("font", A.Body);
        list.AddThemeFontSizeOverride("font_size", 16);
        list.AddThemeConstantOverride("v_separation", 12);
        list.AddThemeStyleboxOverride("panel", Box(A.White));
        StylePartRows(list, Box(A.Deep));
        var cancel = A.Place(paper, A.ActionButton("Отмена", Close, A.Pale, A.Ink), 28, 619, 137, 43);
        Build? candidate = null;
        var accept = A.Place(paper, A.ActionButton("Добавить рядом", () =>
        {
            if (candidate == null) return;
            Close();
            Go(AtlasPage.Constructor);
            AddPart(candidate);
        }), 811, 619, 225, 43);
        accept.Name = "AddPart";
        var hint = A.Place(paper, A.Text("", 15, A.Muted), 187, 604, 604, 70);
        hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;

        var index = new EquipmentIndex(supplied, versions, drafts);
        Build[] builds = [];
        var templates = kinds.Select(k => new PartEntry(PartTemplates.Create(k))).ToArray();
        PartEntry[] entries = [];
        PartEntry? picked = null;
        bool donorPicked = false;
        var saved = new PartCatalog([]);
        string? readError = null;
        try { saved = ReadParts(); }
        catch (Exception error) { readError = $"Не удалось открыть комплектующие. {LocalFile.Explain(error)}"; }
        string[] labels = ["Типовые", "Из сборки", "Мои"];
        var tabs = new Button[labels.Length];
        for (int i = 0; i < labels.Length; i++)
        {
            var tab = (PartShelf)i;
            tabs[i] = A.Place(paper, A.ActionButton(labels[i], () => ChangeShelf(tab)), 28 + 150 * i, 118, 144, 41);
        }
        type.ItemSelected += _ => Populate();
        donor.ItemSelected += _ =>
        {
            Populate();
            donorPicked = true;
        };
        mount.ItemSelected += _ => Populate();
        search.TextChanged += _ => Filter();
        list.ItemSelected += i => Inspect(picked = entries[i]);
        ChangeShelf(shelf);
        dialog.PopupCentered();
        cancel.GrabFocus();

        void ChangeShelf(PartShelf next)
        {
            if (shelf != next) picked = null;
            shelf = next;
            for (int i = 0; i < tabs.Length; i++)
                A.Paint(tabs[i], i == (int)shelf ? A.Deep : A.Pale, i == (int)shelf ? A.White : A.Ink);
            search.Text = "";
            search.PlaceholderText = shelf == PartShelf.Assembly ? "Сборка, вариант или роль" : "Название узла или тип";
            type.Select(0);
            mount.Select(0);
            donor.Visible = shelf == PartShelf.Assembly;
            int offset = donor.Visible ? 0 : 45;
            type.Position = new(28, 261 - offset);
            mount.Position = new(236, 261 - offset);
            list.Position = new(28, 310 - offset);
            list.Size = new(444, 286 + offset);
            Filter();
        }

        void Filter()
        {
            if (shelf == PartShelf.Assembly)
            {
                builds = [.. new[] { EquipmentSource.Example, EquipmentSource.Field, EquipmentSource.Published }
                    .SelectMany(s => index.Find(s, query: search.Text)).SelectMany(f => f.Variants)];
                donor.Clear();
                foreach (var build in builds)
                    donor.AddItem(build.Origin is { } origin ? $"{Caption(build)} · {origin.Variant ?? origin.Original}" : Caption(build));
                if (builds.Length > 0)
                    donor.Select(search.Text.Length > 0 && !donorPicked && picked == null ? 0 :
                        Math.Max(0, Array.FindIndex(builds, b => ReferenceEquals(b, focus))));
                donor.Disabled = builds.Length == 0;
            }
            Populate();
        }

        bool Fits(PartEntry entry)
        {
            if (mount.Selected == 0) return true;
            // Physical fit is independent of local settings and publication requirements.
            var design = WithLoosePart(entry.Profile).Design;
            return MountChoices(design, design.Parts[^1], out _).Count > 0;
        }

        string EntryName(PartEntry entry) => entry.Slot == null
            ? entry.Profile.Name : WorkshopNames.Part(focus!.Design, entry.Slot);

        void Populate()
        {
            list.Clear();
            Build? source = shelf == PartShelf.Assembly ? builds.ElementAtOrDefault(donor.Selected) : null;
            if (source != null && !ReferenceEquals(source, focus))
            {
                picked = null;
                donorPicked = false;
                focus = source;
            }
            IEnumerable<PartEntry> all = shelf switch
            {
                PartShelf.Templates => templates,
                PartShelf.Personal => saved.Parts.Select(s => new PartEntry(s.Profile, Saved: s)),
                _ => source?.Design.Parts.Where(p => p != source.Design.Root).Select(p => new PartEntry(p.Profile, p.Id)) ?? []
            };
            entries = [.. all.Where(e => (type.Selected <= 0 || e.Profile.Kind == kinds[type.Selected - 1]) &&
                (shelf == PartShelf.Assembly || $"{e.Profile.Name} {NameOf(e.Profile.Kind)}".Contains(search.Text.Trim(),
                    StringComparison.OrdinalIgnoreCase)) && Fits(e))];
            foreach (var entry in entries)
            {
                var p = entry.Profile;
                string name = EntryName(entry);
                string label = p.Name == NameOf(p.Kind) ? name : $"{NameOf(p.Kind)} · {name}";
                if (shelf != PartShelf.Templates) label += $" · в. {p.Version}";
                int row = list.AddItem(label);
                list.SetItemTooltip(row, label);
            }
            int choice = picked == null ? -1 : Array.IndexOf(entries, picked);
            if (choice < 0)
            {
                picked = null;
                choice = canAdd && report.Problem == null && entries.Length > 1
                    ? PreferredPart(entries, source, mount.Selected == 1) : 0;
            }
            if (entries.Length > 0)
            {
                list.Select(choice);
                list.EnsureCurrentIsVisible();
            }
            Inspect(entries.ElementAtOrDefault(choice));
        }

        void Inspect(PartEntry? entry)
        {
            Empty(details);
            scroll.ScrollVertical = 0;
            candidate = null;
            accept.Disabled = true;
            hint.Text = "";
            void Note(string text, Color color, bool strong)
            {
                var line = A.Text(text, strong ? 17 : 16, color, strong);
                line.AutowrapMode = TextServer.AutowrapMode.WordSmart;
                details.AddChild(line);
            }
            if (entry == null)
            {
                string empty = shelf == PartShelf.Personal && saved.Parts.Length == 0
                    ? readError ?? "Личных версий пока нет. В конструкторе выберите узел и нажмите «Сохранить как комплектующее»."
                    : mount.Selected == 1 ? "Нет узлов для примерки. Выберите «Любое крепление», чтобы увидеть все варианты."
                    : "Нет совпадений. Измените запрос или выберите все типы узлов.";
                Note(empty, A.Ink, true);
                return;
            }
            try
            {
                var snapshot = entry.Snapshot(focus);
                var profile = snapshot?.Profile ?? entry.Profile;
                Note($"{EntryName(entry)}  ·  {Kg(profile.MassKg)}", A.Ink, true);
                if (entry.Slot != null)
                {
                    var origin = focus!.Origin;
                    Note(Caption(focus) + (origin == null ? "" : $"  ·  {origin.Variant ?? origin.Original}"), A.Muted, false);
                }
                if (canAdd)
                {
                    candidate = PartCandidate(entry, snapshot);
                    DescribeFit(candidate, Note);
                    hint.Text = "Узел появится рядом с машиной. Установка, подключение и назначение — отдельные действия.";
                    accept.Disabled = false;
                }
                else hint.Text = openedConstructor
                    ? "Для расчёта цены и добавления узла завершите правки или примерку в конструкторе."
                    : "Изменение цены зависит от сборки, в которую вы добавите узел.";
                DescribePart(profile, snapshot, Note);
            }
            catch (Exception error)
            {
                candidate = null;
                accept.Disabled = true;
                Note(WorkshopNames.Reason(Design, LocalFile.Explain(error)), A.Rust, true);
            }
        }
    }
}
