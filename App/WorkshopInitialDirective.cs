using Godot;
using A = Nrtk.AtlasUi;

namespace Nrtk;

public partial class Workshop
{
    private void ShowInitialDirective(ActorProfile actor, bool chooseApproach = false)
    {
        if (!FieldsReady() || !actor.Program.AcceptsText) return;
        var plan = scenario;
        Action? cancelVoice = null;
        var dialog = new ConfirmationDialog
        {
            Name = "InitialDirectiveDialog", Title = "Исходное указание",
            OkButtonText = "Применить", CancelButtonText = "Отмена"
        };
        var content = new VBoxContainer { CustomMinimumSize = new(560, 0) };
        content.AddThemeConstantOverride("separation", 8);
        Label Caption(string text, int size = 15, bool strong = false, Color? color = null, VBoxContainer? host = null)
        {
            var label = A.Text(text, size, color ?? A.Ink, strong);
            label.CustomMinimumSize = new(560, 0);
            label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            (host ?? content).AddChild(label);
            return label;
        }
        var recipient = Caption($"Участник «{actor.Actor}» · {Organization.RoleName(actor.Role)}", 17, true);
        recipient.Name = "InitialDirectiveRecipient";
        Caption(actor.Vehicle == "" ? "Основная машина не назначена." : $"Основная машина · «{actor.Vehicle}»");
        if (placementId is { } selected && selected != actor.Vehicle)
            Caption($"На обзоре выбрана машина «{selected}». Указание получит «{actor.Actor}».", 14, color: A.Muted);
        Caption("Изменится только исходное указание. Устав и доклады сохранятся.", 14, color: A.Muted);

        var actions = new HBoxContainer { Name = "InitialDirectiveVoiceActions" };
        var fieldCaption = A.Text("Текст указания", 15, A.Ink, true);
        fieldCaption.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        actions.AddChild(fieldCaption);
        content.AddChild(actions);
        var editBody = new VBoxContainer();
        editBody.AddThemeConstantOverride("separation", 8);
        content.AddChild(editBody);
        var voiceReview = new VBoxContainer { Name = "InitialDirectiveVoiceReview" };
        content.AddChild(voiceReview);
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
        editBody.AddChild(field);
        field.ClearUndoHistory();
        void ChangeDraft(string text)
        {
            cancelVoice?.Invoke();
            field.BeginComplexOperation();
            field.SelectAll();
            field.InsertTextAtCaret(text);
            field.EndComplexOperation();
            field.GrabFocus();
        }

        bool drives = actor.Program == ProgramSpec.Reference && actor.Role is ActorRole.Operator or ActorRole.Onboard &&
            plan.Functions.Any(f => f.Vehicle == actor.Vehicle && f.Function == FunctionKind.Drive && f.Actor == actor.Actor);
        bool mapPick = chooseApproach && drives && ReferenceHints.CanName(actor.Vehicle);

        if (actor.Program == ProgramSpec.Reference)
        {
            var feedback = Caption("", 14, color: A.Muted, host: editBody);
            feedback.Name = "InitialDirectiveFeedback";
            feedback.CustomMinimumSize = new(560, 50);
            feedback.MaxLinesVisible = 3;
            var terrain = new Terrain(plan.Map);
            void Feedback()
            {
                var hint = ReferenceHints.Feedback(field.Text, terrain, live: true, directiveRole: actor.Role,
                    empty: actor.Directive == null
                        ? "Без дополнительного указания участник действует по исходному поручению."
                        : "Исходное указание будет снято. Устав и задачи сохранятся.");
                feedback.Text = hint.Text;
                feedback.TooltipText = hint.Text + "\n" + hint.Tooltip;
                feedback.AddThemeColorOverride("font_color", hint.Warning ? A.Rust : A.Muted);
            }
            field.TextChanged += Feedback;
            field.TextSet += Feedback;
            Feedback();
            if (drives && !mapPick)
            {
                string route = FormattableString.Invariant($"К точке {actor.Destination.X:0.######} {actor.Destination.Y:0.######}");
                var example = A.ActionButton("Добавить маршрут из плана", () =>
                {
                    ChangeDraft(field.Text.Length == 0 ? route : field.Text + "\n" + route);
                    field.SetCaretLine(field.GetLineCount() - 1);
                }, AtlasAction.Link);
                example.Name = "InitialDirectiveExample";
                example.TooltipText = route + "\nТочка в метрах. Координаты можно изменить в тексте.";
                example.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
                editBody.AddChild(example);
            }
        }
        else Caption("Текст прочитает подключённая программа участника.", 14, color: A.Muted, host: editBody);

        var edits = new HBoxContainer();
        edits.AddThemeConstantOverride("separation", 10);
        var clear = A.ActionButton("Очистить указание", () => ChangeDraft(""), AtlasAction.Secondary);
        clear.Name = "InitialDirectiveClear";
        clear.TooltipText = "После «Применить» исходное указание будет снято. Устав и задачи сохранятся.";
        var undoText = A.ActionButton("Шаг назад", () => { cancelVoice?.Invoke(); field.Undo(); field.GrabFocus(); }, AtlasAction.Link);
        undoText.Name = "InitialDirectiveUndo";
        undoText.TooltipText = "Отменить последнюю правку текста. План изменится только после «Применить».";
        undoText.AddThemeColorOverride("font_disabled_color", A.Muted);
        foreach (var button in new[] { clear, undoText })
        {
            button.CustomMinimumSize = new(0, 34);
            edits.AddChild(button);
        }
        clear.CustomMinimumSize = new(166, 34);
        void EditState()
        {
            if (!GodotObject.IsInstanceValid(field) || !GodotObject.IsInstanceValid(undoText)) return;
            clear.Disabled = field.Text.Length == 0;
            undoText.Disabled = !field.HasUndo();
        }
        field.TextChanged += () => Callable.From(EditState).CallDeferred();
        field.TextSet += () => Callable.From(EditState).CallDeferred();
        EditState();
        editBody.AddChild(edits);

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
        string Target() => $"Исходное указание · участник «{actor.Actor}» · машина «{actor.Vehicle}» · " +
            (bindings[binding?.Selected ?? 0] is { } task ? $"задача «{task}»" : "без привязки к задаче");
        cancelVoice = VoiceInput.Attach(actions, voiceReview, field, Current, Target,
            actor.Program == ProgramSpec.Reference ? RussianVoice.SuggestCommand : null,
            reviewActive: active =>
            {
                editBody.Visible = !active;
                dialog.GetOkButton().Disabled = active;
            });
        if (binding != null) binding.ItemSelected += _ => cancelVoice();
        dialog.Canceled += cancelVoice;
        dialog.Confirmed += () =>
        {
            cancelVoice();
            if (!Current())
            {
                status.Text = "План изменился. Закройте окно и выберите участника заново. Текст не применён.";
                status.AddThemeColorOverride("font_color", A.Rust);
                return;
            }
            PlayerDirective? next = string.IsNullOrWhiteSpace(field.Text) ? null :
                new(field.Text, bindings[binding?.Selected ?? 0]);
            ClosePreparationDialog(dialog);
            if (next != actor.Directive)
                UpdatePlan(plan with
                {
                    Actors = plan.Actors.Select(a => a.Actor == actor.Actor ? a with { Directive = next } : a).ToArray()
                });
        };
        Control body = content;
        if (mapPick)
        {
            var columns = new HBoxContainer();
            columns.AddThemeConstantOverride("separation", 20);
            columns.AddChild(InitialDirectiveMap(actor, plan, field, ChangeDraft, Current));
            columns.AddChild(content);
            body = columns;
        }
        A.ShowDialog(this, dialog, body, "ПОДГОТОВКА · НЕОБЯЗАТЕЛЬНО", closeOnConfirm: false);
        field.CallDeferred(Control.MethodName.GrabFocus);
    }
}
