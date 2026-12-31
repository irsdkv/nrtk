using Godot;

namespace Nrtk;

public partial class Battle
{
    private FirstBattle? home;
    private bool HasSession => episode is { TechnicallyStopped: false };

    private AtlasReturn? SessionReturn => !HasSession ? null :
        archiveView ? new(AtlasPage.Session, "К просмотру архива") :
        episode.Finished ? new(AtlasPage.Results, "К итогам") :
        new(AtlasPage.Session, "Вернуться в бой");

    private void Navigate(AtlasPage destination)
    {
        switch (destination)
        {
            case AtlasPage.Home: ShowHome(); break;
            case AtlasPage.Session: ReturnToMap(); break;
            case AtlasPage.Results:
                if (SessionReturn?.Destination != AtlasPage.Results) return;
                ReturnToMap();
                ShowResults();
                break;
            default: EnterWorkshop(destination); break;
        }
    }

    private void ShowHome()
    {
        if (home == null)
        {
            home = new FirstBattle();
            AddChild(home);
            var opening = PreparedBattles.Grove(ReadPreset("pass"), FieldCatalog.Extend(Scenario.Read<Catalog>(catalogJson)), null);
            home.Build(Navigate, () => PrepareFirst(), () => PrepareFirst(exercise: true), LoadBattle, opening);
        }
        ShowPageOnly(home);
        var session = SessionReturn;
        if (session == null) home.Present(null, "", "");
        else
        {
            var position = CurrentPosition;
            string source = archiveView ? "Архив" : "Текущий бой";
            string state = archiveView ? "Просмотр" : episode.Finished ? "Завершён" :
                NeedsProgram || episode.Cycle.TechnicalPause ? "Откройте «Сеанс»" :
                saveRequested ? "Запись ожидается" : "На паузе";
            home.Present(session, $"{source}   ·   Esc к карте\n{position.Map}",
                $"{state}\n{position.Detail}");
        }
        if (MissingSave() is { } reason) ForgetSavePosition(reason);
        else home.ShowSave(null, savedPosition?.Detail);
    }

    private void PrepareFirst(bool exercise = false)
    {
        try
        {
            EnterWorkshop(AtlasPage.Setup);
            if (workshop?.Visible == true) workshop.PrepareOpening(home!.Side, exercise);
        }
        catch (Exception error)
        {
            ExplainNavigation($"Не удалось открыть подготовку. {LocalFile.Explain(error)}");
        }
    }

    private void ShowPageOnly(Control page)
    {
        if (episode != null) episode.Paused = true;
        SetProcess(false);
        foreach (var child in GetChildren().OfType<Control>()) child.Visible = child == page;
    }

    private void ExplainNavigation(string message)
    {
        if (home?.Visible == true) home.Explain(message);
        else Notify(message, true);
    }

    private enum Replacement { NewBattle, Restart, Load }

    private void ConfirmReplacement(Action proceed, Replacement action = Replacement.NewBattle)
    {
        if (!HasSession || episode.Finished)
        {
            proceed();
            return;
        }

        episode.Paused = true;
        if (workshop?.Visible != true && home?.Visible != true)
        {
            RefreshControls();
            if (saveRequested) SavePending();
        }
        var (section, title, confirm) = action switch
        {
            Replacement.Load => ("СОХРАНЁННЫЙ БОЙ", "Загрузить бой из файла?", "Загрузить из файла"),
            Replacement.Restart => ("ПОВТОР БОЯ", "Вернуть исходные условия боя?", "Начать сначала"),
            _ => ("НОВЫЙ БОЙ", "Заменить текущий бой новым?", "Открыть новый бой")
        };
        var dialog = new ConfirmationDialog
        {
            Title = title, OkButtonText = confirm, CancelButtonText = "Отмена"
        };
        var body = new VBoxContainer();
        body.AddThemeConstantOverride("separation", 14);
        var positions = new HBoxContainer();
        positions.AddThemeConstantOverride("separation", 12);
        body.AddChild(positions);
        positions.AddChild(PositionCard(episode.Cycle.TechnicalPause ? "Техническая пауза" : "Сейчас на паузе",
            CurrentPosition, AtlasUi.White));
        if (action == Replacement.Load)
            positions.AddChild(PositionCard(savedPosition == null ? "Файл F9" : LastSaveCaption, savedPosition, AtlasUi.Sage));

        var warning = AtlasUi.DialogText(620, saveRequested ? 112 : 56);
        warning.Text = "Несохранённые изменения текущего боя будут потеряны.\nСохранение на диске не изменится.";
        if (saveRequested)
            warning.Text += "\nЗапись не завершена. При замене запрос будет отменён.\n" + PendingSaveHint();
        body.AddChild(warning);
        dialog.Confirmed += proceed;
        AtlasUi.ShowDialog(this, dialog, body, section);
    }

    private static ColorRect PositionCard(string title, BattlePosition? position, Color fill)
    {
        var card = new ColorRect
        {
            Color = fill, CustomMinimumSize = new(304, 106), SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        AtlasUi.Place(card, AtlasUi.Text(title, 16, AtlasUi.Ink, true), 16, 10, 272, 24);
        string mark = position is { } p ? $"{p.Time} · {p.Role}" : "Отметка неизвестна";
        int size = AtlasUi.Display.GetStringSize(mark, fontSize: 20).X <= 272 ? 20 : 17;
        var value = AtlasUi.Place(card, AtlasUi.Heading(mark, size), 16, 36, 272, 30);
        value.ClipText = true;
        value.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        card.TooltipText = position?.Detail ?? mark;
        string map = position?.Map ?? "Подробности после загрузки";
        AtlasUi.Place(card, AtlasUi.Text(map, 15, AtlasUi.Muted), 16, 69, 272, 24);
        return card;
    }

    private void ShowWorkshop(bool prepare = false) =>
        EnterWorkshop(prepare ? AtlasPage.Setup : AtlasPage.Constructor);

    private void EnterWorkshop(AtlasPage destination, Episode? copy = null)
    {
        if (workshop == null)
        {
            var panel = new Workshop { ConfirmStart = start => ConfirmReplacement(start), Visible = false };
            AddChild(panel);
            try
            {
                panel.Initialize(catalogJson, cutReturnUs);
            }
            catch (Exception error)
            {
                panel.QueueFree();
                ExplainNavigation($"Не удалось открыть каталог. {LocalFile.Explain(error)}");
                return;
            }
            panel.Closed += Navigate;
            panel.TerraStarted += (next, game) =>
            {
                if (Open(next)) terraGame = game;
                else game.Dispose();
            };
            panel.Started += (next, prepared) =>
            {
                Open(next, prepared);
                if (!next.Finished) return;
                try { Finish(); }
                catch (Exception error) { Fail(error); }
            };
            workshop = panel;
        }

        if (copy != null)
        {
            if (copy.CutReturnUs != cutReturnUs)
            {
                Notify("В редакторе другой режим обрыва связи. «Повторить бой» сохранит исходный режим.", true);
                return;
            }
            if (!workshop.HasPlayedBuilds(copy))
            {
                Notify("Исходные версии сборок отсутствуют или отличаются. Используйте «Повторить бой» в итогах.", true);
                return;
            }
        }
        bool fromHome = home?.Visible == true;
        var session = SessionReturn;
        var origin = fromHome ? AtlasPage.Home : copy != null && session?.Destination == AtlasPage.Results
            ? AtlasPage.Results : AtlasPage.Session;
        ShowPageOnly(workshop);
        workshop.Enter(destination, origin, session,
            fromHome ? home!.Side : episode.PlayerSide, fromHome ? Terrain.Id : episode.Terrain.MapId);
        if (copy != null) workshop.LoadPlayedPlan(copy.Scenario);
    }

    private void ReturnToMap()
    {
        if (!HasSession) return;
        foreach (var control in GetChildren().OfType<Control>())
            control.Visible = control != workshop && control != home && control != notice;
        RefreshControls();
        if (saveRequested) SavePending();
        SetProcess(true);
    }
}
