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
        var shade = A.Place(this, new ColorRect { Color = new("102b2acc") }, 0, 0, 1160, 760);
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
        bool canAdd = openedConstructor && !dirty && trial == null;
        A.Place(paper, A.Heading(canAdd ? "Добавить модуль" : "Комплектующие", 31), 28, 16, 440, 44);
        string recipient = "Чтобы добавить узел, откройте нужную сборку в конструкторе и нажмите «+ Модуль».";
        if (openedConstructor)
        {
            recipient = $"Рабочая копия · {title.Text}";
            if (SavedVersion)
                recipient += title.Text == baseline.Id ? $"  ·  основа в. {baseline.Version}" : $"  ·  основа «{Caption(baseline)}»";
            if (TargetCaption != null) recipient += $"  ·  для «{TargetCaption}»";
        }
        var address = A.Place(paper, A.Text(recipient, 16, A.Teal, true), 28, 65, 1008, 28);
        address.ClipText = true;
        address.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        bool addressClipped = A.Bold.GetStringSize(recipient, fontSize: 16).X > address.Size.X;
        if (addressClipped)
        {
            address.MouseFilter = MouseFilterEnum.Pass;
            address.TooltipText = recipient;
        }
        A.Place(paper, new ColorRect { Color = A.Rule }, 28, 102, 1008, 1);
        A.Place(paper, new ColorRect { Color = A.Pale }, 494, 118, 542, 478);
        var shelf = focus == null ? PartShelf.Templates : PartShelf.Assembly;
        var tabStrip = A.Place(paper, new Control(), 28, 118, 444, 41);
        Label FilterLabel(string caption, int x, int y, int width) =>
            A.Place(paper, A.Text(caption, 14, A.Muted, true), x, y, width, 24);
        FilterLabel("Поиск", 28, 171, 90);
        var search = A.Place(paper, Field(""), 118, 165, 274, 37);
        search.Name = "PartSearch";
        search.ClearButtonEnabled = true;
        var voiceStatus = A.Place(paper, new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore }, 28, 65, 1008, 28);
        var voice = A.Place(paper, new FieldVoiceRow(voiceStatus)
        {
            StatusVisible = visible => { if (GodotObject.IsInstanceValid(address)) address.Visible = !visible; }
        }, 400, 165, 72, 37);
        var voiceSource = draft;
        voice.Register(search, "Поиск узла", () => (() => ReferenceEquals(voiceSource, draft) && paper.IsVisibleInTree(),
            "Поиск узла · " + recipient));

        var donorLabel = FilterLabel("Сборка-источник", 28, 206, 444);
        var donor = A.Place(paper, Choice([]), 28, 231, 444, 37);
        donor.Name = "PartDonor";
        donor.AllowReselect = true;
        var kinds = Enum.GetValues<PartKind>().Skip(1).ToArray();
        var typeLabel = FilterLabel("Тип узла", 28, 272, 200);
        var mountLabel = FilterLabel("Крепление", 236, 272, 236);
        var type = A.Place(paper, Choice(kinds.Select(NameOf).Prepend("Все типы узлов")), 28, 296, canAdd ? 200 : 444, 37);
        type.Name = "PartKind";
        var mount = A.Place(paper, Choice(["Все варианты", "Есть место для примерки"]), 236, 296, 236, 37);
        mount.Name = "PartMount";
        mount.Visible = mountLabel.Visible = canAdd;
        var list = A.Place(paper, new ItemList
        {
            Name = "PartList", AllowReselect = true, FixedColumnWidth = 406
        }, 28, 342, 444, 254);
        list.AddThemeFontOverride("font", A.Body);
        list.AddThemeFontSizeOverride("font_size", 16);
        list.AddThemeConstantOverride("v_separation", 12);
        list.AddThemeStyleboxOverride("panel", Box(A.White));
        StylePartRows(list, Box(A.Deep));
        var scroll = A.Place(paper, new ScrollContainer
        {
            Name = "PartDetails", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        }, 508, 128, 516, 458);
        A.StyleDetails(scroll, "Подробности комплектующего");
        var details = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        details.AddThemeConstantOverride("separation", 6);
        scroll.AddChild(details);
        A.Place(paper, new ColorRect { Color = A.Rule }, 28, 608, 1008, 1);
        var cancel = A.Place(paper, A.ActionButton("Отмена", Close, AtlasAction.Secondary), 28, 623, 137, 43);
        Build? candidate = null;
        var accept = A.Place(paper, A.ActionButton("Добавить рядом", () =>
        {
            if (candidate == null) return;
            Close();
            Go(AtlasPage.Constructor);
            AddPart(candidate);
        }, AtlasAction.Primary), 795, 623, 241, 43);
        accept.Name = "AddPart";
        accept.Visible = canAdd;
        var hint = A.Place(paper, A.Text("", 15, A.Muted), 184, 610, canAdd ? 600 : 852, 70);
        hint.ClipText = true;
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
            tabs[i] = A.Place(tabStrip, A.ActionButton(labels[i], () => ChangeShelf(tab), AtlasAction.Secondary), 150 * i, 0, 144, 41);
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
        A.PopupDialog(this, dialog, cancel);

        void ChangeShelf(PartShelf next)
        {
            if (shelf != next) picked = null;
            shelf = next;
            for (int i = 0; i < tabs.Length; i++)
                A.Paint(tabs[i], i == (int)shelf ? AtlasAction.Selected : AtlasAction.Secondary);
            search.Text = "";
            search.PlaceholderText = shelf == PartShelf.Assembly ? "Сборка, вариант или роль" : "Название узла или тип";
            type.Select(0);
            mount.Select(0);
            donor.Visible = donorLabel.Visible = shelf == PartShelf.Assembly;
            int offset = donor.Visible ? 0 : 66;
            typeLabel.Position = new(28, 272 - offset);
            mountLabel.Position = new(236, 272 - offset);
            type.Position = new(28, 296 - offset);
            mount.Position = new(236, 296 - offset);
            list.Position = new(28, 342 - offset);
            list.Size = new(444, 254 + offset);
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
                list.SetItemTooltipEnabled(row, false);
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
            accept.Text = "Добавить рядом";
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
                    : shelf == PartShelf.Assembly && builds.Length == 0 ? "Сборки не найдены. Измените запрос."
                    : mount.Selected == 1 ? "Нет узлов для примерки. Выберите «Все варианты» в поле «Крепление»."
                    : "Нет совпадений. Измените запрос или выберите все типы узлов.";
                Note(empty, A.Ink, true);
                return;
            }
            try
            {
                var snapshot = entry.Snapshot(focus);
                var profile = snapshot?.Profile ?? entry.Profile;
                string version = snapshot == null ? "Типовой узел" : $"в. {profile.Version}";
                Note($"{EntryName(entry)}  ·  {version}  ·  {Kg(profile.MassKg)}", A.Ink, true);
                if (entry.Slot != null) Note($"Источник · {donor.Text}", A.Muted, false);
                if (canAdd)
                {
                    candidate = PartCandidate(entry, snapshot);
                    bool valid = DescribeFit(candidate, Note);
                    if (!valid)
                    {
                        accept.Text = "Добавить для правки";
                        hint.Text = "Узел появится рядом без проводов и вложенных частей. Для сохранения версии исправьте ошибку.";
                    }
                    else hint.Text = snapshot == null
                        ? "Узел появится рядом и войдёт в цену сборки. Крепление и провода настраиваются отдельно."
                        : "Копия появится рядом без проводов и вложенных частей. Установка и подключение — отдельные действия. Источник сохранится.";
                    accept.Disabled = false;
                }
                else hint.Text = openedConstructor
                    ? "Для расчёта цены и добавления узла завершите правки или примерку в конструкторе."
                    : "Изменение цены зависит от сборки, в которую вы добавите узел.";
                DescribePart(profile, snapshot, canAdd ? draft : null, Note);
                if (addressClipped) Note(recipient, A.Teal, true);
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
