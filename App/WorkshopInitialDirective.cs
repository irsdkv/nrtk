using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

public partial class Workshop
{
    private void ShowInitialDirective(ActorProfile actor)
    {
        if (!FieldsReady() || !actor.Program.AcceptsText) return;
        var plan = scenario;
        var dialog = new ConfirmationDialog
        {
            Name = "InitialDirectiveDialog", Title = "Исходное указание",
            OkButtonText = "Применить", CancelButtonText = "Отмена"
        };
        var content = new VBoxContainer { CustomMinimumSize = new(560, 0) };
        content.AddThemeConstantOverride("separation", 8);
        Label Caption(string text, int size = 15, bool strong = false, Color? color = null)
        {
            var label = A.Text(text, size, color ?? A.Ink, strong);
            label.CustomMinimumSize = new(560, 0);
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            content.AddChild(label);
            return label;
        }
        var recipient = Caption($"Участник «{actor.Actor}» · {Organization.RoleName(actor.Role)}", 17, true);
        recipient.Name = "InitialDirectiveRecipient";
        Caption(actor.Vehicle == "" ? "Основная машина не назначена." : $"Основная машина · «{actor.Vehicle}»");
        if (placementId is { } selected && selected != actor.Vehicle)
            Caption($"На обзоре выбрана машина «{selected}». Указание получит «{actor.Actor}».", 14, color: A.Muted);
        Caption("Текст войдёт в исходный план. Пустое поле снимает указание.", 14, color: A.Muted);

        var actions = new HBoxContainer { Name = "InitialDirectiveVoiceActions" };
        var fieldCaption = A.Text("Текст указания", 15, A.Ink, true);
        fieldCaption.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        actions.AddChild(fieldCaption);
        content.AddChild(actions);
        var field = new TextEdit
        {
            Name = "InitialDirectiveText", Text = actor.Directive?.Text ?? "",
            CustomMinimumSize = new(560, 118), WrapMode = TextEdit.LineWrappingMode.Boundary,
            AccessibilityName = $"Исходное указание для участника «{actor.Actor}»"
        };
        var frame = new StyleBoxFlat { BgColor = A.White, BorderColor = A.Edge };
        frame.SetBorderWidthAll(1);
        frame.SetCornerRadiusAll(4);
        frame.SetContentMarginAll(10);
        field.AddThemeStyleboxOverride("normal", frame);
        field.AddThemeFontOverride("font", A.Body);
        field.AddThemeFontSizeOverride("font_size", 16);
        field.AddThemeColorOverride("font_color", A.Ink);
        field.AddThemeColorOverride("caret_color", A.Teal);
        field.AddThemeColorOverride("selection_color", Mint);
        field.AddThemeColorOverride("font_selected_color", A.Ink);
        content.AddChild(field);

        if (actor.Program == ProgramSpec.Reference)
        {
            var feedback = Caption("", 14, color: A.Muted);
            feedback.Name = "InitialDirectiveFeedback";
            feedback.CustomMinimumSize = new(560, 50);
            feedback.MaxLinesVisible = 3;
            var terrain = new Terrain(plan.Map);
            void Feedback()
            {
                var hint = ReferenceHints.Feedback(field.Text, terrain, live: true, directiveRole: actor.Role,
                    empty: "Указание будет снято. Устав и задачи сохранятся.");
                feedback.Text = hint.Text;
                feedback.TooltipText = hint.Text + "\n" + hint.Tooltip;
                feedback.AddThemeColorOverride("font_color", hint.Warning ? A.Rust : A.Muted);
            }
            field.TextChanged += Feedback;
            field.TextSet += Feedback;
            Feedback();
            bool drives = actor.Role is ActorRole.Operator or ActorRole.Onboard &&
                plan.Functions.Any(f => f.Vehicle == actor.Vehicle && f.Function == FunctionKind.Drive && f.Actor == actor.Actor);
            if (drives)
            {
                string route = FormattableString.Invariant($"К точке {actor.Destination.X:0.######} {actor.Destination.Y:0.######}");
                var example = A.ActionButton("Добавить маршрут из плана", () =>
                {
                    field.Text = string.IsNullOrWhiteSpace(field.Text) ? route : field.Text.TrimEnd() + "\n" + route;
                    field.GrabFocus();
                    field.SetCaretLine(field.GetLineCount() - 1);
                }, AtlasAction.Link);
                example.Name = "InitialDirectiveExample";
                example.TooltipText = route + "\nТочка в метрах. Координаты можно изменить в тексте.";
                example.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
                content.AddChild(example);
            }
        }
        else Caption("Текст прочитает подключённая программа участника.", 14, color: A.Muted);

        string?[] bindings = [null, .. actor.InitialTasks.Select(t => t.Id)];
        if (actor.Directive?.TaskId is { } bound && !bindings.Contains(bound)) bindings = [.. bindings, bound];
        OptionButton? binding = null;
        if (bindings.Length > 1)
        {
            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 12);
            row.AddChild(A.Text("К задаче", 14, A.Muted));
            binding = new OptionButton
            {
                Name = "InitialDirectiveTask", SizeFlagsHorizontal = SizeFlags.ExpandFill,
                FitToLongestItem = false, ClipText = true, AccessibilityName = "Привязка указания к задаче"
            };
            foreach (string? id in bindings)
            {
                var task = actor.InitialTasks.FirstOrDefault(t => t.Id == id);
                binding.AddItem(id == null ? "Без привязки" : task == null ? id : $"{id} · {task.Text}");
            }
            binding.Select(Array.IndexOf(bindings, actor.Directive?.TaskId));
            row.AddChild(binding);
            content.AddChild(row);
        }
        var status = Caption("Применение вернёт вас к обзору подготовки.", 14, color: A.Muted);
        status.Name = "InitialDirectiveStatus";
        status.CustomMinimumSize = new(560, 24);
        bool Current() => GodotObject.IsInstanceValid(dialog) && dialog.Visible && setup.IsVisibleInTree() && !planEditor.Visible &&
            ReferenceEquals(scenario, plan);
        dialog.Confirmed += () =>
        {
            if (!Current())
            {
                status.Text = "План изменился. Закройте окно и выберите участника заново. Текст не применён.";
                status.AddThemeColorOverride("font_color", A.Rust);
                return;
            }
            PlayerDirective? next = string.IsNullOrWhiteSpace(field.Text) ? null :
                new(field.Text, bindings[binding?.Selected ?? 0]);
            if (next != actor.Directive)
                UpdatePlan(plan with
                {
                    Actors = plan.Actors.Select(a => a.Actor == actor.Actor ? a with { Directive = next } : a).ToArray()
                });
            ClosePreparationDialog(dialog);
        };
        A.ShowDialog(this, dialog, content, "ПОДГОТОВКА · НЕОБЯЗАТЕЛЬНО", closeOnConfirm: false);
        field.CallDeferred(Control.MethodName.GrabFocus);
    }
}
