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
        var summary = new RichTextLabel { CustomMinimumSize = new(555, 306) };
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
                string role = helper.CanDrive ? $"За движение машины «{helper.Vehicle}» отвечает" :
                    $"За оборудование машины «{helper.Vehicle}» отвечает";
                string roles = $"На старте «{lead.Actor}» управляет машиной «{lead.Vehicle}». " +
                    $"К концу минуты она должна быть в зоне с рабочей нагрузкой.\n{role} «{helper.Actor}» (Page Down).";
                if (helper.CanDrive && functions.FirstOrDefault(f => f.Function == FunctionKind.Drive)?.Problem is { } drive)
                    roles += $" Привод на старте · {drive}.";
                if (lead.Feeds.Any(f => f.Source == helper.Vehicle && f.Live))
                {
                    var sensors = functions.Where(f => f.Function == FunctionKind.Camera).ToArray();
                    if (sensors.All(s => s.Problem != null) && sensors.FirstOrDefault()?.Problem is { } issue)
                        roles += $" Датчики на старте недоступны · {issue}.";
                    roles += $"\n\n«{lead.Actor}» → «Сообщения». «Снимок получен» — телеметрия машины «{lead.Vehicle}». " +
                        $"Если появится «Поток / {helper.Vehicle}», проверьте время получения и число наблюдений. Их может быть 0.";
                }
                summary.Text = $"{roles}\n\n«{helper.Vehicle}» · {AssignmentCaption(build)}\n{trial.Brief}\n\n" +
                    "Подготовка не запускает бой. Предыдущий план можно вернуть отменой правки.";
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
