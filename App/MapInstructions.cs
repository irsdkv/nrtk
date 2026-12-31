using Godot;
using System.Globalization;

namespace Nrtk;

public partial class Battle
{
    private sealed record RouteChoice(Episode Episode, ActorView Actor, string Vehicle,
        Point? Point = null, InboxItem? Report = null, bool InComposer = false);
    private RouteChoice? routeChoice;
    private Button routeAlternative = null!;
    private readonly List<Rect2> mapDraftCovered = [];
    private (float Scale, Vector2 Offset, Vector2 Size) mapDraftTransform;

    // Use the currently drawn map, not another participant's retained label geometry.
    private bool CanPrepareMapDraft => routeChoice == null && !deskExpanded && sheet == null &&
        diagnostics == null && !legend && !layersOpen && view?.Map != null && roster.Length > 0 &&
        CanHudRoute(Selected) && ReferenceEquals(pickEpisode, episode) && pickActor == view.Actor &&
        mapDraftTransform == (ScaleM, offset, mapCanvas.Size) &&
        !FindChildren("*", "Window", true, false).OfType<Window>().Any(window => window.Visible);

    private bool TryPrepareMapDraft(Vector2 cursor)
    {
        if (!CanPrepareMapDraft) return false;
        var point = Coordinates(cursor);
        if (!episode.Terrain.Contains(point)) return false;
        var local = cursor - Origin;
        if (mapDraftCovered.Any(box => box.HasPoint(local)) || mapNotes.Any(note => note.Box.HasPoint(local)) ||
            HasOverviewGroups && overviewGroups.Any(group => group.Hit(local))) return false;
        bool Near(Point mark) => episode.Terrain.Contains(mark) && MapPoint(mark).DistanceTo(local) <= 13;
        // Protect symbols, not uncertainty areas or the public objective circle.
        if (KnownEstimates(view!).Any(mark => Near(mark.Area.Estimate)) ||
            view!.Marks.Any(mark => Near(mark.Mark.Position))) return false;
        if (showTask && (roster.Any(row => row.Guidance is { } route && Near(route) ||
                row.Destination is { } destination && Near(destination)) ||
            view.Brief.Tasks.Any(task => task is { State: TaskState.Active, Destination: { } destination } && Near(destination)) ||
            view.Objective is { } goal && KnownZones(goal).Any(zone => zone.Flag && Near(zone.Center)))) return false;
        ArmRouteChoice();
        return TryPickInstructionPoint(point);
    }

    private void SetupMapInstructions()
    {
        routeAlternative = MakeButton("", 832, 584, 312, 23, () =>
        {
            if (routeChoice != null) CancelRouteChoice();
            else ArmRouteChoice();
            RefreshControls();
        });
        routeAlternative.Name = "RouteAlternative";
        routeAlternative.AddThemeFontSizeOverride("font_size", 13);
        routeAlternative.ClipText = true;
        AtlasUi.Paint(routeAlternative, AtlasAction.Link);
        mapFrame.VisibilityChanged += () => { if (!mapFrame.Visible) CancelRouteChoice(); };
    }

    // The chosen point is a millimetre grid value shared by the marker and editable
    // command. This is below a tenth of a pixel even at the closest supported zoom.
    private static Point RoutePoint(Point at) => new(Math.Round(at.X, 3), Math.Round(at.Y, 3));
    private static string RouteNumber(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    private static string RouteText(RouteChoice choice) =>
        $"Действуй;\nМашина {choice.Vehicle};\nК точке {RouteNumber(choice.Point!.Value.X)} {RouteNumber(choice.Point.Value.Y)}";

    private string? RouteProblem(RouteChoice choice)
    {
        if (!ReferenceEquals(routeChoice, choice)) return "Выбор места отменён. Подготовьте новый черновик.";
        if (!ReferenceEquals(episode, choice.Episode) || view?.Actor != choice.Actor.Actor ||
            roster.ElementAtOrDefault(selected)?.Vehicle != choice.Vehicle)
            return "Сеанс, участник или машина изменились. Выберите место заново.";
        var current = episode.View(choice.Actor.Actor);
        if (current.Brief != choice.Actor.Brief || !current.Controls.SequenceEqual(choice.Actor.Controls) ||
            !current.Permissions.SequenceEqual(choice.Actor.Permissions) || !CanHudRoute(Selected))
            return "Вводные, права или свежесть данных изменились. Выберите место заново.";
        var sample = current.Assignment?.Vehicle == choice.Vehicle ? current.Self :
            current.Peers.FirstOrDefault(p => p.State.Vehicle == choice.Vehicle)?.State;
        if (sample is not { Drive: true, NavigationAvailable: true } ||
            PositionTime(sample) != sample.SampleUs || Stale(sample.SampleUs, current) ||
            !current.Feeds.Any(f => f.Source == choice.Vehicle && f.Telemetry))
            return "Нет свежих данных для маршрута этой машины. Выберите действие заново.";
        if (choice.Report is { Forwarded: { } mark } report &&
            (!current.Inbox.Contains(report) || current.Assignment is not { } assignment ||
             episode.NowUs - mark.SampleUs >= assignment.MaxAgeUs ||
             episode.NowUs - report.ReceivedUs >= assignment.MaxAgeUs))
            return "Отметка больше не свежая. Получите новое донесение или выберите другое место.";
        return null;
    }

    private void CancelRouteChoice()
    {
        routeChoice = null;
        MouseDefaultCursorShape = CursorShape.Arrow;
        if (mapCanvas != null) mapCanvas.QueueRedraw();
    }

    private void ArmRouteChoice()
    {
        if (roster.Length == 0 || !CanHudRoute(Selected))
        {
            Notify("Для маршрута нужны свежий снимок, доступный привод и подтверждённое право управления.", true);
            return;
        }
        episode.Paused = true;
        routeChoice = new(episode, view!, Selected.Vehicle);
        mapPress = null;
        mapDragged = false;
        legend = layersOpen = false;
        MouseDefaultCursorShape = CursorShape.Cross;
        RefreshControls();
    }

    private bool TryPickInstructionPoint(Point at)
    {
        if (routeChoice is not { Point: null } choice) return false;
        if (RouteProblem(choice) is { } problem)
        {
            CancelRouteChoice();
            Notify(problem, true);
            RefreshControls();
            return true;
        }
        var point = RoutePoint(at);
        if (!episode.Terrain.Contains(at) || !episode.Terrain.Contains(point))
        {
            Notify("Выберите место внутри карты. Esc — отмена.");
            return true;
        }
        routeChoice = choice with { Point = point };
        MouseDefaultCursorShape = CursorShape.Arrow;
        RefreshControls();
        return true;
    }

    private void ChooseReportRoute()
    {
        if (roster.Length == 0 || !CanHudRoute(Selected) || FreshHudReport() is not { Forwarded: { } mark } report ||
            !episode.Terrain.Contains(mark.Estimate)) return;
        episode.Paused = true;
        routeChoice = new(episode, view!, Selected.Vehicle, RoutePoint(mark.Estimate), report);
        RefreshControls();
    }

    private void OpenRouteDraft()
    {
        if (routeChoice is not { Point: not null } choice) return;
        if (RouteProblem(choice) is { } problem)
        {
            CancelRouteChoice();
            Notify(problem, true);
            RefreshControls();
            return;
        }
        choice = choice with { InComposer = true };
        routeChoice = choice;
        ShowCommunication(false, draft: RouteText(choice), recipient: choice.Actor.Actor,
            draftProblem: () => RouteProblem(choice));
        var dialog = FindChild("Communication", true, false) as ConfirmationDialog;
        if (dialog != null)
        {
            dialog.Canceled += () => { CancelRouteChoice(); RefreshControls(); };
            dialog.TreeExiting += CancelRouteChoice;
        }
    }

    private void UpdateRouteChoice()
    {
        if (routeAlternative == null) return;
        if (routeChoice is { InComposer: false } choice && RouteProblem(choice) is { } problem)
        {
            CancelRouteChoice();
            Notify(problem);
        }
        bool available = roster.Length > 0 && CanHudRoute(Selected);
        bool report = available && FreshHudReport() is { Forwarded: { } mark } && episode.Terrain.Contains(mark.Estimate);
        routeAlternative.Visible = !deskExpanded && (routeChoice?.Point != null || report && routeChoice == null);
        routeAlternative.Text = routeChoice?.Point != null ? "‹ Отменить выбранную точку · Esc" : "Выбрать другое место на карте…";
        routeAlternative.TooltipText = "Карта готовит редактируемый черновик. Выбор точки не передаёт указание.";
        if (routeAlternative.Visible) hudRecipient.Hide();
        if (routeChoice is { } current)
        {
            hudPrimary.Text = current.Point == null ? "Отменить выбор места · Esc" : $"Проверить указание · {current.Actor.Actor}";
            hudPrimary.TooltipText = $"«{current.Actor.Actor}» → «{current.Vehicle}». Ничего не передано.";
            hudFeedback.Clear();
            if (current.Point is { } target)
            {
                hudFeedback.AddText(current.Report is { Forwarded: { } estimate } note
                    ? $"Оценка из донесения «{note.Sender}» · {HudAge(estimate.SampleUs)} назад · ±{Measure(estimate.ErrorM)} м\n"
                    : "Точка на карте выбрана.\n");
                hudFeedback.AddText($"X {RouteNumber(target.X)} · Y {RouteNumber(target.Y)} м. Проверьте черновик; он ещё не передан.");
            }
            else hudFeedback.AddText($"Щёлкните место на карте для «{current.Vehicle}».\nУказание получит «{current.Actor.Actor}». Esc — отмена.");
            Paint(hudPrimary, current.Point == null ? AtlasUi.Pale : AtlasUi.Gold, Ink);
        }
        else if (available)
        {
            hudPrimary.Text = report ? $"К отметке · {view!.Actor}" : $"Путь на карте · {view!.Actor}";
            hudPrimary.TooltipText = report ? "Подготовить путь к конкретной полученной оценке. Источник и возраст будут показаны до черновика." :
                $"Выбрать место для «{Selected.Vehicle}». Редактируемое указание получит «{view!.Actor}».";
            Paint(hudPrimary, AtlasUi.Gold, Ink);
        }
        else Paint(hudPrimary, Teal, AtlasUi.White);
    }

    private void OpenGeneralCommunication()
    {
        CancelRouteChoice();
        ShowCommunication(true);
    }

    private void DrawInstructionPoint()
    {
        if (routeChoice is not { } choice || RouteProblem(choice) != null) return;
        string instruction = choice.Point == null ? $"Выберите место · «{choice.Vehicle}» · Esc — отмена" :
            $"Черновик маршрута · «{choice.Vehicle}» · ничего не передано";
        var box = new Rect2(12, 53, mapCanvas.Size.X - 24, 30);
        mapCanvas.DrawRect(box, new Color("fff4d4ef"));
        mapCanvas.DrawString(AtlasUi.Bold, box.Position + new Vector2(10, 20), instruction,
            HorizontalAlignment.Left, box.Size.X - 20, 13, Ink);
        if (choice.Point is not { } target || !MapBounds.HasPoint(MapPoint(target))) return;
        var at = MapPoint(target);
        mapCanvas.DrawCircle(at, 15, AtlasUi.Gold, false, 3, true);
        mapCanvas.DrawLine(at + new Vector2(-9, 0), at + new Vector2(9, 0), Ink, 2, true);
        mapCanvas.DrawLine(at + new Vector2(0, -9), at + new Vector2(0, 9), Ink, 2, true);
        Caption(at, choice.Report == null ? "Выбранная точка · черновик" : "Полученная оценка · черновик", Ink, 4, 18);
    }
}
