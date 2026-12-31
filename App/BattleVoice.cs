using Godot;

namespace Nrtk;

public partial class Battle
{
    private Button voiceCommands = null!;
    private ConfirmationDialog? voiceControl;

    private void SetupBattleVoice()
    {
        voiceCommands = MakeButton("Команды · F4", 780, 12, 130, 40, ShowVoiceControl);
        voiceCommands.Name = "VoiceCommands";
        voiceCommands.AddThemeFontSizeOverride("font_size", 14);
        voiceCommands.TooltipText = "Выбор участника и машины, заряд, почта и черновик указания · голосом или с клавиатуры";
        Paint(voiceCommands, AtlasUi.Deep, AtlasUi.White);
        RefreshBattleVoice();
    }

    private void RefreshBattleVoice()
    {
        if (voiceCommands != null) voiceCommands.Visible = episode.PlayerSide != null;
    }

    private VoiceControlContext VoiceContext()
    {
        var actors = episode.Scenario.Actors.Where(actor => episode.PlayerSide == null || actor.Side == episode.PlayerSide).ToArray();
        var eligible = actors.Where(actor => actor.Program.AcceptsText).ToArray();
        return new(actors.Select(actor => actor.Actor).ToArray(), eligible.Select(actor => actor.Actor).ToArray(),
            roster.Select(row => row.Vehicle).ToArray(), view?.Addresses.Where(address => address.CanSend)
                .Select(address => address.Address).ToArray() ?? [],
            eligible.GroupBy(actor => actor.Side).Select(group =>
                ("все " + TeamPresentation.Name(group.Key), group.Select(actor => actor.Actor).ToArray())).ToArray(), view?.Actor);
    }

    private void ShowVoiceControl()
    {
        if (episode == null || diagnostics != null || GodotObject.IsInstanceValid(voiceControl)) return;
        var active = episode;
        string? actor = view?.Actor;
        string? vehicle = roster.Length == 0 ? null : Selected.Vehicle;
        active.Paused = true;
        RefreshControls();
        var dialog = new ConfirmationDialog
        {
            Name = "VoiceControl", Title = "Команды интерфейса", OkButtonText = "Открыть / выбрать", CancelButtonText = "Отмена"
        };
        voiceControl = dialog;
        var body = new VBoxContainer { CustomMinimumSize = new(548, 0) };
        body.AddThemeConstantOverride("separation", 8);
        body.AddChild(Copy($"Чьи сведения: {actor ?? "Исследователь"} · машина: {vehicle ?? "не выбрана"}", true));
        body.AddChild(Copy("Введите одну команду, проверьте результат и нажмите «Открыть / выбрать». Указания и письма подтверждаются в отдельном окне."));
        var inputActions = new HBoxContainer();
        body.AddChild(inputActions);
        var entry = new TextEdit
        {
            Name = "VoiceControlText", CustomMinimumSize = new(548, 70),
            WrapMode = TextEdit.LineWrappingMode.Boundary, PlaceholderText = "Например: покажи заряд"
        };
        entry.AddThemeFontOverride("font", AtlasUi.Body);
        entry.AddThemeFontSizeOverride("font_size", 17);
        entry.AddThemeColorOverride("font_color", Ink);
        entry.AddThemeColorOverride("font_placeholder_color", Muted);
        entry.AddThemeColorOverride("caret_color", Teal);
        StyleTextSelection(entry);
        var paper = new StyleBoxFlat { BgColor = AtlasUi.White, BorderColor = AtlasUi.Edge };
        paper.SetBorderWidthAll(1);
        paper.SetContentMarginAll(10);
        entry.AddThemeStyleboxOverride("normal", paper);
        body.AddChild(entry);
        var result = Copy("Введите команду или выберите пример.", true);
        result.Name = "VoiceControlResult";
        result.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        body.AddChild(result);
        var examples = new VBoxContainer { Name = "VoiceControlExamples" };
        examples.AddThemeConstantOverride("separation", 4);
        examples.AddChild(Copy("Примеры · нажатие только подставляет текст"));
        var context = VoiceContext();
        var sample = context.Eligible.FirstOrDefault();
        Example("Покажи заряд", "покажи заряд");
        if (context.Actors.FirstOrDefault() is { } firstActor) Example($"Выбери участника {firstActor}", "выбери участника " + firstActor);
        if (sample != null) Example($"{sample}, к точке 45, 82", sample + ", к точке сорок пять, восемьдесят два");
        if (context.Eligible.Length > 1)
            Example($"{context.Eligible[0]} и {context.Eligible[1]}, к точке 45, 82",
                context.Eligible[0] + " и " + context.Eligible[1] + ", к точке сорок пять, восемьдесят два");
        if (context.Addresses.FirstOrDefault() is { } firstAddress) Example("Открой чат " + firstAddress, "открой чат " + firstAddress);
        examples.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        body.AddChild(examples);
        body.AddChild(Copy("Числа: «сорок пять, восемьдесят два». Имена — точно как в списках. «Отменить ввод» закрывает окно; принятый маршрут сохраняется."));
        Action? cancelVoice = null;
        dialog.Canceled += Close;
        dialog.TreeExiting += () => cancelVoice?.Invoke();
        dialog.Confirmed += Confirm;
        entry.TextChanged += Preview;
        entry.TextSet += Preview;
        var contents = new ScrollContainer
        {
            Name = "VoiceControlContents", CustomMinimumSize = new(548, 400),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true
        };
        body.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        contents.AddChild(body);
        AtlasUi.ShowDialog(this, dialog, contents, closeOnConfirm: false);
        cancelVoice = VoiceInput.Attach(inputActions, entry, Current,
            () => $"Команды интерфейса · сведения «{actor ?? "Исследователь"}» · машина «{vehicle ?? "не выбрана"}»");
        Preview();
        entry.GrabFocus();

        Label Copy(string text, bool boldText = false)
        {
            var label = AtlasUi.Text(text, boldText ? 15 : 14, boldText ? Teal : Muted, boldText);
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            label.CustomMinimumSize = new(548, 0);
            return label;
        }
        void Example(string caption, string text)
        {
            var button = AtlasUi.ActionButton(caption, () => { entry.Text = text; entry.GrabFocus(); }, AtlasAction.Link);
            button.Alignment = HorizontalAlignment.Left;
            button.ClipText = true;
            button.TooltipText = text;
            examples.AddChild(button);
        }
        bool Current() => GodotObject.IsInstanceValid(dialog) && dialog.IsInsideTree() && active == episode &&
            view?.Actor == actor && (roster.Length == 0 ? null : Selected.Vehicle) == vehicle;
        void Preview()
        {
            bool current = Current();
            bool empty = string.IsNullOrWhiteSpace(entry.Text);
            bool valid = current && VoiceControl.Resolve(entry.Text, VoiceContext(), out _, out _);
            dialog.GetOkButton().Disabled = !valid;
            result.AddThemeColorOverride("font_color", current && empty ? Muted : Teal);
            if (!current) result.Text = "Сеанс или выбранные сведения изменились. Закройте окно и повторите ввод. Ничего не передано.";
            else if (empty) result.Text = "Введите команду или выберите пример ниже.";
            else
            {
                VoiceControl.Resolve(entry.Text, VoiceContext(), out _, out string message);
                result.Text = message;
            }
        }
        void Close()
        {
            cancelVoice?.Invoke();
            if (voiceControl == dialog) voiceControl = null;
            dialog.Hide();
            var shade = dialog.GetParent();
            if (GodotObject.IsInstanceValid(shade) && !shade.IsQueuedForDeletion()) shade.QueueFree();
        }
        void Confirm()
        {
            if (!Current() || !VoiceControl.Resolve(entry.Text, VoiceContext(), out var request, out _)) { Preview(); return; }
            if (request.Kind == VoiceControlKind.Overview && active.PlayerSide != null)
            { result.Text = "Обзор стороны доступен исследователю. Текущее представление сохранено."; return; }
            if (request.Kind is VoiceControlKind.Battery or VoiceControlKind.Vehicle && roster.Length == 0)
            { result.Text = "Нет машины, доступной для просмотра в текущем представлении."; return; }
            if (request.Kind == VoiceControlKind.Messages && view == null)
            { result.Text = "Сначала выберите участника, чьи сообщения нужно открыть."; return; }
            Close();
            if (request.Kind == VoiceControlKind.Cancel) return;
            if (sheet != null) RemoveSheet();
            ReturnToMap();
            switch (request.Kind)
            {
                case VoiceControlKind.Actor:
                    ChangeRole(Array.FindIndex(perspectives, profile => profile?.Actor == request.Name));
                    break;
                case VoiceControlKind.Vehicle:
                    Select(Array.FindIndex(roster, row => row.Vehicle == request.Name));
                    break;
                case VoiceControlKind.Battery:
                    deskExpanded = true;
                    ShowPage(Page.Card);
                    break;
                case VoiceControlKind.Map:
                    deskExpanded = false;
                    ShowPage(Page.Guide);
                    break;
                case VoiceControlKind.Messages:
                    deskExpanded = true;
                    ShowPage(Page.Messages);
                    break;
                case VoiceControlKind.Mail:
                    ShowCommunication(mail: true, initialMailAddress: request.Name);
                    break;
                case VoiceControlKind.Directive:
                    ShowCommunication(draft: request.Draft, initialAudience: request.Actors);
                    break;
                case VoiceControlKind.Overview:
                    ShowSideOverview();
                    break;
            }
        }
    }
}
