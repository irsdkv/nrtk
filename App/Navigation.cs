using Godot;

namespace Nrtk;

public partial class Battle
{
    private FirstBattle? home;
    private bool workshopFromHome;
    private bool HasSession => episode is { TechnicallyStopped: false };

    private void Navigate(AtlasPage destination)
    {
        switch (destination)
        {
            case AtlasPage.Home: ShowHome(); break;
            case AtlasPage.Setup: ShowWorkshop(true); break;
            case AtlasPage.Catalog:
            case AtlasPage.Constructor: ShowWorkshop(); break;
            case AtlasPage.Session: ReturnToMap(); break;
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
        home.Present(Navigate, HasSession, MissingSave());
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

    private void ConfirmReplacement(Action proceed)
    {
        if (!HasSession || episode.Finished)
        {
            proceed();
            return;
        }

        episode.Paused = true;
        if (workshop?.Visible != true && home?.Visible != true) RefreshControls();
        var dialog = new ConfirmationDialog
        {
            Title = "Заменить текущий бой?", OkButtonText = "Заменить бой", CancelButtonText = "Отмена",
            DialogText = saveRequested
                ? "Сохранение ещё не завершено. При замене запрос будет отменён.\nЧтобы сохранить бой, вернитесь на карту и продолжите его."
                : "Несохранённый ход боя будет потерян.\nСохранение на диске не изменится."
        };
        AddChild(dialog);
        dialog.Confirmed += () => { dialog.QueueFree(); proceed(); };
        dialog.Canceled += dialog.QueueFree;
        dialog.PopupCentered();
    }

    private void ShowWorkshop(bool prepare = false)
    {
        if (workshop == null)
        {
            var panel = new Workshop { ConfirmStart = ConfirmReplacement };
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
            panel.Closed += () =>
            {
                if (workshopFromHome) ShowHome();
                else ReturnToMap();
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

        workshopFromHome = home?.Visible == true;
        workshop.FirstSide = workshopFromHome ? home!.Side : episode.PlayerSide;
        ShowPageOnly(workshop);
        if (prepare) workshop.Prepare(workshopFromHome ? Terrain.Id : episode.Terrain.MapId);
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
