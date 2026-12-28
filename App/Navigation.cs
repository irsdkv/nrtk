using Godot;

namespace Nrtk;

public partial class Battle
{
    private FirstBattle? home;
    private bool HasSession => episode is { TechnicallyStopped: false };

    private void Navigate(AtlasPage destination)
    {
        switch (destination)
        {
            case AtlasPage.Home: ShowHome(); break;
            case AtlasPage.Session: ReturnToMap(); break;
            default: EnterWorkshop(destination); break;
        }
    }

    private void ShowHome()
    {
        if (home == null)
        {
            home = new FirstBattle();
            AddChild(home);
            home.Build(Navigate, () => ConfirmReplacement(StartFirst), LoadBattle);
        }
        ShowPageOnly(home);
        home.Present(Navigate, HasSession);
        if (MissingSave() is { } reason) ForgetSavePosition(reason);
        else home.ShowSave(null, savedPosition?.Detail);
    }

    private void StartFirst()
    {
        try
        {
            var first = ReadPreset("pass") with { PlayerSide = home!.Side };
            Open(Episode.Load(catalogJson, Scenario.Write(first)));
        }
        catch (Exception error)
        {
            ExplainNavigation($"Не удалось начать бой. {LocalFile.Explain(error)}");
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

    private void ConfirmReplacement(Action proceed, string? loadTime = null)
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
        var dialog = new ConfirmationDialog
        {
            Title = loadTime == null ? "Заменить текущий бой?" : $"Загрузить бой с отметки {loadTime}?",
            OkButtonText = "Заменить бой", CancelButtonText = "Отмена",
            DialogText = saveRequested
                ? "Сохранение ещё не завершено. При замене запрос будет отменён.\nЧтобы сохранить бой, вернитесь на карту и продолжите его."
                : "Несохранённый ход боя будет потерян.\nСохранение на диске не изменится."
        };
        AddChild(dialog);
        dialog.Confirmed += () => { dialog.QueueFree(); proceed(); };
        dialog.Canceled += dialog.QueueFree;
        dialog.PopupCentered();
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
        ShowPageOnly(workshop);
        workshop.Enter(destination, fromHome ? AtlasPage.Home : AtlasPage.Session, HasSession,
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
