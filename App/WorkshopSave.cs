using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

public partial class Workshop
{
    private bool validBaseline;
    private bool SavedVersion => supplied.Builds.Any(b => ReferenceEquals(b, baseline)) ||
        versions.Builds.Any(b => ReferenceEquals(b, baseline));

    private bool CanAssignCopy => !HasWorkshopChanges &&
        (TargetCaption != null ? SavedVersion : versions.Builds.Any(b => ReferenceEquals(b, baseline)));

    private void RefreshCopy()
    {
        bool ready = SavedVersion;
        bool savedDraft = !ready && drafts.Builds.Any(b => ReferenceEquals(b, baseline));
        sourceVersion.Text = ready ? $"Версия {baseline.Version}" : savedDraft ? "Черновик" : "Новая сборка";
        sourceVersion.TooltipText = ready ? Caption(baseline) : baseline.Id;
        string state = trial != null ? "Примерка · ещё не применено" : dirty ? "Есть правки в полях" :
            HasWorkshopChanges || !ready && !savedDraft ? "Рабочая копия не сохранена" :
            savedDraft ? "Черновик сохранён" : "Без изменений";
        subtitle.Text = subtitle.TooltipText = ModelName(draft) is { } model ? $"{model}   /   {state}" : state;
        address.Text = address.TooltipText = TargetCaption is { } target ? $"Для машины · {target}" : "";
        returnButton.Text = route.Count < 2 ? "←  Назад" : route[^2] switch
        {
            AtlasPage.Catalog => "←  К каталогу", AtlasPage.Setup => "←  К подготовке",
            AtlasPage.Session => "←  К бою", AtlasPage.Modes => "←  К типам боя", _ => "←  К первому бою"
        };
        ShowMetrics(ready, savedDraft);

        bool assign = CanAssignCopy;
        publish.Text = assign ? TargetCaption == null ? "Выбрать машину…" : $"Назначить в. {baseline.Version}…"
            : "Сохранить версию…";
        A.Paint(publish, editor.Visible && !dirty ? AtlasAction.Primary : AtlasAction.Secondary);
        A.Paint(apply, dirty ? AtlasAction.Primary : AtlasAction.Secondary);
        publish.TooltipText = !assign
            ? "Новая версия появится в разделе «Мои версии».\nНазначение машине в подготовке нужно подтвердить отдельно."
            : TargetCaption != null
                ? $"Перейти к подтверждению назначения «{Caption(baseline)}» для «{TargetCaption}»."
                : $"Выбрать машину в подготовке и подтвердить назначение «{Caption(baseline)}».";
    }

    private void ShowMetrics(bool ready, bool savedDraft)
    {
        var value = trial?.Build ?? draft;
        var state = trial?.Report ?? report;
        var before = trial == null ? baseline : draft;
        bool raw = dirty && trial == null;
        bool compare = !raw && !ReferenceEquals(value, before);
        string basis = trial != null ? "Копия → примерка" : ready ? $"Версия {baseline.Version} → копия" :
            savedDraft ? "Черновик → копия" : "Исходная сборка → копия";
        comparison.Text = raw ? "Примените правки для расчёта цены" : compare ? basis : "";

        void Mass(Label label, double current, double previous)
        {
            string text = Kg(current);
            if (compare && Amount(previous) != Amount(current)) text = $"{Amount(previous)} → {text}";
            label.TooltipText = text;
            label.Text = A.Bold.GetStringSize(text, fontSize: 16).X <= label.Size.X ? text : Kg(current);
        }
        var original = before.Design;
        Mass(total, state.MassKg, original.MassKg(original.Root.Id));
        Mass(free, state.FreeKg, original.CapacityKg - original.LoadKg);

        if (raw)
        {
            price.Text = "—";
            price.TooltipText = "Цена будет рассчитана после применения правок.";
            return;
        }
        if (state.Problem is { } problem)
        {
            price.Text = "Нет расчёта";
            price.TooltipText = WorkshopNames.Reason(value.Design, problem);
            return;
        }

        string detail = "";
        price.Text = PreviewCost(() =>
        {
            var quote = Prices.Quote(value);
            string text = $"{quote.Total} кр.";
            bool priorValid = trial == null ? validBaseline : report.Problem == null;
            if (!compare || !priorValid) return text;
            var previous = Prices.Quote(before);
            long delta = quote.Delta(previous);
            string origin = trial != null ? "Рабочая копия до примерки" :
                ready ? Caption(before) : savedDraft ? $"Черновик «{before.Id}»" : "Исходная сборка";
            detail = $"\n{origin} · {previous.Total} → {quote.Total} кр.";
            if (delta == 0) comparison.Text += " · цена та же";
            return delta == 0 ? text : $"{text} ({delta:+0;-0})";
        });
        price.TooltipText = $"Штатная цена · {price.Text}{detail}" +
            "\nУчтены все узлы, даже стоящие отдельно, штатное топливо и заряды." +
            "\nВ подготовке цена зависит от запасов конкретной машины.";
    }

    private void Save(bool ready)
    {
        if (!Clean()) return;
        if (ready && CanAssignCopy)
        {
            AssignPublished(baseline);
            return;
        }
        Build next;
        Catalog? updated;
        try
        {
            next = Candidate();
            updated = ready ? versions.Publish(next) : null;
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException)
        {
            Say(LocalFile.Explain(error), true, untilEdit: true);
            return;
        }

        if (updated == null)
        {
            void WriteDraft() => Store(drafts with { Builds = [.. drafts.Builds.Where(b => b.Id != next.Id), next] }, false);
            if (drafts.Builds.Any(b => b.Id == next.Id))
                ConfirmCopy("КАТАЛОГ   /   ЧЕРНОВИКИ", $"Заменить черновик «{next.Id}»?",
                    "Прежний черновик будет потерян. Чтобы оставить обе копии, отмените замену и измените имя сборки. " +
                    "Сохранённые версии не изменятся.", "Заменить черновик", WriteDraft);
            else WriteDraft();
            return;
        }

        string text = next.Version == 1 ? "В каталоге появится новая серия." : "Прежние версии останутся в каталоге.";
        text += TargetCaption is { } target
            ? $" Назначение для «{target}» подтвердите отдельно."
            : " Выберите машину из подготовки и подтвердите замену отдельно.";
        text += " Если отменить назначение, версия останется в каталоге.";
        if (personalSeries != null && next.Id == draft.Id)
            text = $"Вы продолжите серию «{draft.Id}». Для личной серии укажите имя «{personalSeries}». " + text;
        ConfirmCopy("КАТАЛОГ   /   МОИ ВЕРСИИ", $"Сохранить версию {next.Version} сборки «{next.Id}»?", text,
            TargetCaption == null ? "Сохранить и выбрать машину" : "Сохранить и перейти к назначению",
            () => Store(updated, true, assign: true), () => Store(updated, true));
    }

    private void Store(Catalog updated, bool ready, bool assign = false)
    {
        LocalFile.Write(ready ? VersionsFile : DraftsFile, Scenario.Write(updated), json => ReadLibrary(json, ready));
        if (ready) versions = updated;
        else drafts = updated;
        if (ready || updated.Builds[^1].Id != draft.Id)
        {
            personalSeries = null;
            title.TooltipText = "Имя сборки. Измените его, чтобы создать отдельную серию версий.";
        }
        // Publish stores a deep copy. The catalog and placement picker need that exact object.
        catalogFocus = baseline = draft = updated.Builds[^1];
        validBaseline = report.Problem == null;
        title.Text = draft.Id;
        Overview();
        view.Present(draft, selected);
        Say(ready ? $"Версия «{Caption(draft)}» сохранена в разделе «Мои версии». Машина не изменилась. Для замены нажмите «{publish.Text}» и подтвердите выбор." :
            $"Черновик «{draft.Id}» сохранён. Для доработки откройте «Каталог» → «Черновики». Для боя нужна версия.", untilEdit: true);
        if (assign) AssignPublished(versions.Builds[^1]);
    }

    private void ConfirmCopy(string sectionName, string question, string explanation, string action,
        Action accept, Action? saveOnly = null)
    {
        int width = saveOnly == null ? 514 : 634;
        var shade = A.Place(this, new ColorRect { Color = new("102b2aba") }, 0, 0, 1160, 760);
        var dialog = new Window
        {
            Name = "ConfirmCopy", Visible = false, Borderless = true, Transient = true, Exclusive = true,
            Unresizable = true, MinSize = new(width, 290)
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
        A.Place(paper, A.Text(sectionName, 13, A.Muted, true), 30, 22, width - 60, 24);
        var headline = A.Text(question, 27, A.Ink);
        headline.AddThemeFontOverride("font", A.Display);
        headline.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        headline.MaxLinesVisible = 2;
        headline.ClipText = true;
        headline.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        headline.MouseFilter = MouseFilterEnum.Pass;
        headline.TooltipText = question;
        A.Place(paper, headline, 30, 51, width - 60, 76);
        var body = A.Place(paper, new RichTextLabel { Text = explanation }, 30, 131, width - 60, 82);
        body.AddThemeFontOverride("normal_font", A.Body);
        body.AddThemeFontSizeOverride("normal_font_size", 16);
        body.AddThemeColorOverride("default_color", A.Ink);
        var cancel = A.Place(paper, BenchButton("Отмена", Close), 30, 224, 90, 41);
        if (saveOnly != null)
            A.Place(paper, BenchButton("Только сохранить", () => { Close(); saveOnly(); }), 130, 224, 153, 41);
        int actionWidth = saveOnly == null ? 216 : 311;
        A.Place(paper, BenchButton(action, () => { Close(); accept(); }, true), width - 30 - actionWidth, 224, actionWidth, 41);
        dialog.PopupCentered();
        cancel.GrabFocus();
    }
}
