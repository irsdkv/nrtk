using Godot;

namespace Nrtk;

public partial class Battle
{
    private Button voiceCommands = null!;
    private TextEdit? interfaceText;
    private Button? interfaceSubmit;
    private Label? interfaceResult;
    private VBoxContainer? interfaceExamples;
    private Button? interfaceHelp;
    private Episode? interfaceEpisode;
    private string? interfaceActor, interfaceVehicle;

    private void SetupBattleVoice()
    {
        voiceCommands = MakeButton("Команды · F4", 780, 12, 130, 40, ShowVoiceControl);
        voiceCommands.Name = "VoiceCommands";
        voiceCommands.AddThemeFontSizeOverride("font_size", 14);
        voiceCommands.TooltipText = "Команды интерфейса голосом или с клавиатуры · выбор сведений, состояние и черновики";
        Paint(voiceCommands, AtlasUi.Deep, AtlasUi.White);
        RefreshBattleVoice();
    }

    private void RefreshBattleVoice()
    {
        if (voiceCommands != null) voiceCommands.Visible = true;
        RefreshBattleInterfaceInput();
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

    private void SetupBattleInterfaceInput(TextEdit field, Control body, Button submit)
    {
        interfaceText = field;
        interfaceSubmit = submit;
        field.Name = "VoiceControlText";
        field.PlaceholderText = "Например: покажи заряд";
        field.AccessibilityName = "Команда интерфейса";
        submit.Name = "VoiceControlExecute";
        submit.Text = "Открыть / выбрать";
        submit.Pressed += ExecuteBattleInterfaceInput;
        field.TextChanged += RefreshBattleInterfaceInput;
        field.TextSet += RefreshBattleInterfaceInput;

        var contents = new ScrollContainer
        {
            Name = "VoiceControlContents", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            FollowFocus = true, SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill
        };
        body.AddChild(contents);
        contents.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var rows = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        rows.AddThemeConstantOverride("separation", 4);
        contents.AddChild(rows);
        interfaceResult = InterfaceCopy("", true);
        interfaceResult.Name = "VoiceControlResult";
        rows.AddChild(interfaceResult);
        var actions = new HBoxContainer();
        rows.AddChild(actions);
        interfaceHelp = AtlasUi.ActionButton("Примеры ▾", () =>
        {
            interfaceExamples!.Visible = !interfaceExamples.Visible;
            interfaceHelp!.Text = interfaceExamples.Visible ? "Примеры ▴" : "Примеры ▾";
        }, AtlasAction.Link);
        interfaceHelp.Name = "VoiceControlHelp";
        interfaceHelp.Alignment = HorizontalAlignment.Left;
        interfaceHelp.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        actions.AddChild(interfaceHelp);
        var clear = AtlasUi.ActionButton("Очистить", ClearBattleInterfaceInput, AtlasAction.Link);
        clear.Name = "VoiceControlClear";
        clear.TooltipText = "Очистить только незавершённый ввод. Принятые указания и маршруты сохранятся.";
        actions.AddChild(clear);
        interfaceExamples = new VBoxContainer { Name = "VoiceControlExamples", Visible = false };
        interfaceExamples.AddThemeConstantOverride("separation", 3);
        rows.AddChild(interfaceExamples);
        CaptureBattleInterfaceContext();
        RefreshBattleInterfaceInput();
    }

    private static Label InterfaceCopy(string text, bool boldText = false)
    {
        var label = AtlasUi.Text(text, 14, boldText ? Teal : Muted, boldText);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        return label;
    }

    private string? InterfaceVehicle() => roster.Length == 0 ? null : Selected.Vehicle;

    private bool BattleInterfaceInputCurrent() => BattleInterfaceInputActive && interfaceText != null &&
        GodotObject.IsInstanceValid(interfaceText) && interfaceText.IsInsideTree() && interfaceEpisode == episode &&
        interfaceActor == view?.Actor && interfaceVehicle == InterfaceVehicle();

    private string BattleInterfaceInputTarget() =>
        $"Команды интерфейса · сведения «{interfaceActor ?? "Исследователь"}» · машина «{interfaceVehicle ?? "не выбрана"}»";

    private void CaptureBattleInterfaceContext()
    {
        interfaceEpisode = episode;
        interfaceActor = view?.Actor;
        interfaceVehicle = InterfaceVehicle();
        if (interfaceExamples == null) return;
        foreach (var child in interfaceExamples.GetChildren())
        {
            interfaceExamples.RemoveChild(child);
            child.QueueFree();
        }
        interfaceExamples.AddChild(InterfaceCopy("Нажатие только подставляет текст:"));
        var context = VoiceContext();
        Example("Покажи заряд", "покажи заряд");
        Example("Открой карту", "открой карту");
        if (interfaceActor == null) Example("Обзор стороны", "обзор стороны");
        else Example("Открой сообщения", "открой сообщения");
        if (context.Actors.FirstOrDefault() is { } firstActor)
            Example("Выбери участника " + firstActor, "выбери участника " + firstActor);
        if (interfaceActor != null)
        {
            if (context.Eligible.FirstOrDefault() is { } sample)
                Example(sample + ", к точке 45, 82", sample + ", к точке сорок пять, восемьдесят два");
            if (context.Eligible.Length > 1)
                Example(context.Eligible[0] + " и " + context.Eligible[1] + ", к точке 45, 82",
                    context.Eligible[0] + " и " + context.Eligible[1] + ", к точке сорок пять, восемьдесят два");
            if (context.Groups.FirstOrDefault() is { Name: not null } group)
                Example("Выбери " + group.Name, "выбери " + group.Name);
            if (context.Addresses.FirstOrDefault() is { } address)
                Example("Открой чат " + address, "открой чат " + address);
        }
        interfaceExamples.AddChild(InterfaceCopy("Также: «Выбери машину …», «Открой почту», «Открой указания», «Отменить ввод». " +
            "Имена — точно как в списках. Числа: «сорок пять, восемьдесят два». Указания и письма подтверждаются отдельно."));

        void Example(string caption, string text)
        {
            var button = AtlasUi.ActionButton(caption, () =>
            {
                if (!BattleInterfaceInputCurrent() || battleInputReviewActive) { RefreshBattleInterfaceInput(); return; }
                interfaceText!.Text = text;
                interfaceText.GrabFocus();
            }, AtlasAction.Link);
            button.Alignment = HorizontalAlignment.Left;
            button.ClipText = true;
            button.TooltipText = text;
            interfaceExamples.AddChild(button);
        }
    }

    private void RefreshBattleInterfaceInput()
    {
        if (interfaceText == null || interfaceResult == null || interfaceSubmit == null) return;
        bool empty = string.IsNullOrWhiteSpace(interfaceText.Text);
        if (empty && (interfaceEpisode != episode || interfaceActor != view?.Actor || interfaceVehicle != InterfaceVehicle()))
            CaptureBattleInterfaceContext();
        bool current = BattleInterfaceInputCurrent();
        bool valid = ResolveBattleInterfaceInput(out var request, out string message);
        interfaceSubmit.Disabled = battleInputReviewActive || !valid;
        interfaceResult.AddThemeColorOverride("font_color", current && empty ? Muted : Teal);
        if (!current)
            interfaceResult.Text = "Сведения изменились. Очистите ввод перед новой командой. Ничего не передано.";
        else if (empty)
            interfaceResult.Text = interfaceActor == null
                ? "«Покажи заряд», «Открой карту», «Обзор стороны». Для указаний выберите участника явно."
                : "Введите команду голосом или с клавиатуры.";
        else interfaceResult.Text = valid && request.Kind == VoiceControlKind.Cancel
            ? "Очистим ввод. Принятые указания и маршруты сохранятся." : message;
        interfaceResult.TooltipText = BattleInterfaceInputTarget() + "\n" + interfaceResult.Text;
        if (interfaceExamples != null)
            foreach (var example in interfaceExamples.GetChildren().OfType<Button>())
                example.Disabled = !current || battleInputReviewActive;
    }

    private bool ResolveBattleInterfaceInput(out VoiceControlRequest request, out string message)
    {
        request = new(VoiceControlKind.Cancel);
        message = "Сведения изменились. Очистите ввод перед новой командой. Ничего не передано.";
        if (!BattleInterfaceInputCurrent()) return false;
        if (!VoiceControl.Resolve(interfaceText!.Text, VoiceContext(), out request, out message)) return false;
        if (request.Kind == VoiceControlKind.Overview && episode.PlayerSide != null)
        { message = "Обзор стороны доступен исследователю. Текущее представление сохранено."; return false; }
        if (request.Kind is VoiceControlKind.Battery or VoiceControlKind.Vehicle && roster.Length == 0)
        { message = "Нет машины, доступной для просмотра в текущем представлении."; return false; }
        if (request.Kind == VoiceControlKind.Messages && view == null)
        { message = "Сначала выберите участника, чьи сообщения нужно открыть."; return false; }
        return true;
    }

    private void ClearBattleInterfaceInput()
    {
        CancelCommunicationVoice();
        if (interfaceText == null) return;
        interfaceText.Text = "";
        RefreshBattleInterfaceInput();
        interfaceText.GrabFocus();
    }

    private void ShowVoiceControl()
    {
        if (episode == null || diagnostics != null) return;
        episode.Paused = true;
        if (sheet != null) RemoveSheet();
        ReturnToMap();
        SetBattleInputMode(BattleInputMode.Interface);
    }

    private void ExecuteBattleInterfaceInput()
    {
        if (interfaceText == null || interfaceSubmit == null || interfaceSubmit.Disabled || battleInputReviewActive ||
            !ResolveBattleInterfaceInput(out var request, out _))
        { RefreshBattleInterfaceInput(); return; }
        if (request.Kind is VoiceControlKind.Mail or VoiceControlKind.Directive)
        {
            bool prepared = request.Kind == VoiceControlKind.Mail
                ? ShowCommunication(mail: true, initialMailAddress: request.Name)
                : ShowCommunication(draft: request.Draft, initialAudience: request.Actors);
            if (prepared) interfaceText.Text = "";
            return;
        }
        ClearBattleInterfaceInput();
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
            case VoiceControlKind.Overview:
                ShowSideOverview();
                break;
        }
    }
}
