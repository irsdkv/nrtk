using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

public partial class Workshop
{
    private void PrepareTrial(Build build)
    {
        var pass = Battle.ReadPreset("pass");
        string[] sides = [.. pass.Goals.Select(g => g.Side)];
        var sideChoice = Choice(sides.Select(s => $"Игра · {TeamPresentation.Name(s)}"));
        sideChoice.Name = "TrialSide";
        sideChoice.Select(Math.Max(0, Array.IndexOf(sides, scenario?.PlayerSide ?? firstSide)));
        var dialog = new ConfirmationDialog
        {
            Title = "Пробный бой · Лесостепь", OkButtonText = "К подготовке", CancelButtonText = "Отмена"
        };
        var content = new VBoxContainer();
        content.AddThemeConstantOverride("separation", 12);
        content.AddChild(sideChoice);
        var scroll = new ScrollContainer
        {
            CustomMinimumSize = new(768, 444), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        A.StyleDetails(scroll, "Условия и подробности пробы");
        content.AddChild(scroll);
        var summary = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        summary.AddThemeConstantOverride("separation", 10);
        scroll.AddChild(summary);
        var next = A.Text("«К подготовке» откроет план без запуска боя. «Отменить правку» вернёт прежний план.", 16, A.Muted);
        content.AddChild(next);

        var functions = WorkshopAssessment.Inspect(build).Functions;
        FieldTrial? trial = null;
        void Preview()
        {
            Empty(summary);
            scroll.ScrollVertical = 0;
            try
            {
                trial = FieldTrial.Prepare(pass, new(supplied.Format, ReadyBuilds), build, sides[sideChoice.Selected]);
                ShowTrial(summary, build, trial, functions);
            }
            catch (Exception error) when (error is InvalidDataException or ArgumentException)
            {
                trial = null;
                TrialSection(summary, AssignmentCaption(build), error.Message, A.Rust);
            }
            next.Visible = trial != null;
            dialog.GetOkButton().Disabled = trial == null;
        }
        sideChoice.ItemSelected += _ => Preview();
        dialog.Confirmed += () =>
        {
            if (trial == null) return;
            Go(AtlasPage.Setup);
            LoadPlan(new($"Проба · {Caption(build)} · {TeamPresentation.For(trial.Plan.PlayerSide).Name}", trial.Plan));
            Alert($"В бою выберите «{FieldTrial.Support}» в списке «Чьи сведения» (Page Down).\n{trial.Brief.Split('\n')[0]}");
        };
        Preview();
        A.ShowDialog(this, dialog, content);
    }

    private void ShowTrial(VBoxContainer summary, Build build, FieldTrial trial, DeviceStatus[] functions)
    {
        var lead = trial.Plan.Actors[0];
        var helper = trial.Plan.Actors[1];
        var brief = trial.Brief.Split('\n', 2);
        List<string> controls = [];
        if (helper.CanDrive) controls.Add("движение");
        if (helper.CanUsePayload) controls.Add("нагрузка");
        if (helper.CanManageNodes) controls.Add("выносные узлы");
        string role = controls.Count == 0 ? "Управление не назначено" : "Управление · " + string.Join(", ", controls);
        string duties = $"В бою выберите «{helper.Actor}» в списке «Чьи сведения» (Page Down).\n{role}";
        if (helper.CanDrive) duties += $"     Точка маршрута · X {helper.Destination.X} · Y {helper.Destination.Y}";
        TrialSection(summary, $"«{helper.Vehicle}» · {AssignmentCaption(build)}", duties, A.Ink);
        TrialSection(summary, "Что проверить", brief[0], A.Teal, A.Sage);

        List<string> warnings = [];
        if (helper.CanDrive && functions.FirstOrDefault(f => f.Function == FunctionKind.Drive)?.Problem is { } drive)
            warnings.Add($"Привод на старте · {drive}.");
        var sensors = functions.Where(f => f.Function == FunctionKind.Camera).ToArray();
        if (sensors.All(s => s.Problem != null) && sensors.FirstOrDefault()?.Problem is { } issue)
            warnings.Add($"Датчики на старте недоступны · {issue}.");
        if (warnings.Count > 0) TrialSection(summary, "Ограничения", string.Join(" ", warnings), A.Rust);

        TrialSection(summary, $"Судья · в зачёт вашей стороны идёт только машина «{lead.Vehicle}»",
            $"На старте ею управляет «{lead.Actor}». В конце минуты машина должна быть в зоне. " +
            "Нужна исправная нагрузка с питанием, каналом управления и хотя бы одним зарядом.",
            A.Ink, A.Warm);
        TrialSection(summary, $"Действия · {helper.Actor}", brief[1], A.Teal);
        if (lead.Feeds.Any(f => f.Source == helper.Vehicle && f.Live))
            TrialSection(summary, $"Где смотреть · {lead.Actor} → Сообщения",
                $"Состояние машин — «Телеметрия / {lead.Vehicle}» и «Телеметрия / {helper.Vehicle}». " +
                $"Если появится «Поток / {helper.Vehicle} → {lead.Actor}», проверьте время получения последнего пакета и число наблюдений. " +
                "«Наблюдений 0» означает, что пакет пришёл без наблюдений.", A.Teal);
    }

    private static void TrialSection(VBoxContainer summary, string heading, string body, Color color, Color? fill = null)
    {
        var text = A.DialogText(0, 0);
        text.FitContent = true;
        text.ScrollActive = false;
        text.MouseFilter = MouseFilterEnum.Pass;
        text.FocusMode = FocusModeEnum.Click;
        if (fill is { } background)
        {
            var panel = Box(background);
            panel.SetContentMarginAll(10);
            text.AddThemeStyleboxOverride("normal", panel);
        }
        text.PushFont(A.Bold, 17);
        text.PushColor(color);
        text.AddText(heading);
        text.Pop();
        text.Pop();
        text.AddText("\n" + body);
        summary.AddChild(text);
    }
}
