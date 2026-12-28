using Godot;

namespace Nrtk;

public partial class Workshop
{
    private void PrepareTrial(Build build)
    {
        var pass = Battle.ReadPreset("pass");
        string[] sides = [.. pass.Goals.Select(g => g.Side)];
        var sideChoice = Choice(sides.Select(s => $"Игра за «{s}»"));
        sideChoice.Name = "TrialSide";
        sideChoice.Select(Math.Max(0, Array.IndexOf(sides, scenario?.PlayerSide ?? firstSide)));
        var dialog = new ConfirmationDialog
        {
            Title = "Пробный бой · Лесостепь", OkButtonText = "К подготовке", CancelButtonText = "Отмена"
        };
        var content = new VBoxContainer();
        dialog.AddChild(content);
        content.AddThemeConstantOverride("separation", 12);
        content.AddChild(sideChoice);
        var summary = new RichTextLabel { CustomMinimumSize = new(620, 396) };
        content.AddChild(summary);
        AddChild(dialog);
        var functions = WorkshopAssessment.Inspect(build).Functions;
        FieldTrial? trial = null;
        void Preview()
        {
            try
            {
                trial = FieldTrial.Prepare(pass, new(supplied.Format, ReadyBuilds), build, sides[sideChoice.Selected]);
                var lead = trial.Plan.Actors[0];
                var helper = trial.Plan.Actors[1];
                var brief = trial.Brief.Split('\n', 2);
                List<string> controls = [];
                if (helper.CanDrive) controls.Add("движение");
                if (helper.CanUsePayload) controls.Add("нагрузка");
                if (helper.CanManageNodes) controls.Add("выносные узлы");
                string role = controls.Count == 0 ? "без назначений на управление" : string.Join(", ", controls);
                string intro = $"«{helper.Vehicle}» · {AssignmentCaption(build)}\n{brief[0]}\n" +
                    $"На старте «{lead.Actor}» управляет машиной «{lead.Vehicle}».\n" +
                    $"«{helper.Actor}» (Page Down) · «{helper.Vehicle}» — {role}.\n" +
                    $"Цель к концу минуты · машина «{lead.Vehicle}» в зоне с рабочей нагрузкой.\n" +
                    "«К подготовке» откроет план без запуска боя.";
                if (helper.CanDrive && functions.FirstOrDefault(f => f.Function == FunctionKind.Drive)?.Problem is { } drive)
                    intro += $"\nПривод на старте · {drive}.";
                var sensors = functions.Where(f => f.Function == FunctionKind.Camera).ToArray();
                if (sensors.All(s => s.Problem != null) && sensors.FirstOrDefault()?.Problem is { } issue)
                    intro += $"\nДатчики на старте недоступны · {issue}.";
                string details = brief[1];
                if (lead.Feeds.Any(f => f.Source == helper.Vehicle && f.Live))
                    details += $"\n«{lead.Actor}» → «Сообщения». Состояние машин — «Телеметрия / {lead.Vehicle}» и «Телеметрия / {helper.Vehicle}». " +
                        $"Если появится «Поток / {helper.Vehicle} → {lead.Actor}», проверьте время получения последнего пакета и число наблюдений. " +
                        "«Наблюдений 0» означает, что пакет пришёл без наблюдений.";
                summary.Text = $"{intro}\n\nПодробности ↓\n{details}\nВернуть прежний план можно отменой правки.";
                summary.ScrollToLine(0);
            }
            catch (Exception error) when (error is InvalidDataException or ArgumentException)
            {
                trial = null;
                summary.Text = $"«{AssignmentCaption(build)}»\n\n{error.Message}";
            }
            dialog.GetOkButton().Disabled = trial == null;
        }
        sideChoice.ItemSelected += _ => Preview();
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            dialog.QueueFree();
            if (trial == null) return;
            Go(AtlasPage.Setup);
            LoadPlan(new($"Проба · {Caption(build)} · {trial.Plan.PlayerSide}", trial.Plan));
            Alert($"В бою выберите «{FieldTrial.Support}» в списке «Чьи сведения» (Page Down).\n{trial.Brief.Split('\n')[0]}");
        };
        Preview();
        dialog.PopupCentered();
    }
}
