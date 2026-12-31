using Godot;

namespace Nrtk;

public partial class Workshop
{
    private readonly Control bench = new() { Name = "Workbench", Size = new(1160, 760) };
    private readonly ColorRect setup = new() { Name = "Setup", Color = AtlasUi.Ink, Size = new(1160, 760) };
    private readonly EquipmentCatalog catalogPage = new();
    private Control? benchHeader;
    private readonly List<AtlasPage> route = [];
    private AtlasReturn? sessionReturn;
    private bool openedConstructor;
    private string? firstSide;
    private string firstMap = Terrain.Id;
    private Build? catalogFocus;
    private bool catalogForPlacement;

    internal void Enter(AtlasPage destination, AtlasPage origin, AtlasReturn? session, string? side, string map)
    {
        firstSide = side;
        firstMap = map;
        if (benchHeader == null || sessionReturn != session)
        {
            if (benchHeader != null)
            {
                RemoveChild(benchHeader);
                benchHeader.QueueFree();
            }
            sessionReturn = session;
            benchHeader = AtlasUi.Header(AtlasPage.Constructor, Go, sessionReturn);
            AddChild(benchHeader);
        }
        route.Clear();
        route.Add(origin);
        Go(destination);
    }

    private void Back() => Go(route[^2], returning: true);

    private void Go(AtlasPage destination) => Go(destination, returning: false);

    private void Go(AtlasPage destination, bool returning)
    {
        if (preflight != null || destination == route[^1]) return;
        if (route[^1] == AtlasPage.Setup && selection == null && !FieldsReady()) return;
        if (destination is AtlasPage.Home or AtlasPage.Session or AtlasPage.Results or AtlasPage.Modes)
        {
            if (selection != null && pendingFields)
            {
                Go(AtlasPage.Setup);
                FieldsReady();
                return;
            }
            selection = null;
            if (destination != AtlasPage.Modes)
            {
                trusted.Clear();
                Closed!.Invoke(destination);
                return;
            }
        }

        // Returning to a page collapses the detour. Alternating tabs never builds a loop.
        int index = route.LastIndexOf(destination);
        // A picker returns to this form even when setup itself was opened from the catalog.
        if (selection != null && index < route.IndexOf(AtlasPage.Setup)) index = -1;
        if (index < 0) route.Add(destination);
        else if (!returning && route[^1] == AtlasPage.Modes && destination == AtlasPage.Catalog)
        {
            // The catalog can itself be the origin. Keep the mission as its new return address.
            route.RemoveAt(index);
            route.Add(destination);
        }
        else route.RemoveRange(index + 1, route.Count - index - 1);
        modes.Visible = destination == AtlasPage.Modes;
        setup.Visible = destination == AtlasPage.Setup;
        bench.Visible = destination == AtlasPage.Constructor;
        catalogPage.Visible = destination == AtlasPage.Catalog;
        benchHeader!.Visible = bench.Visible;
        switch (destination)
        {
            case AtlasPage.Modes:
                // Back reveals the same briefing or roster, including selection and price scroll.
                if (!returning) ShowModes();
                break;
            case AtlasPage.Constructor:
                openedConstructor = true;
                RefreshCopy();
                break;
            case AtlasPage.Setup:
                if (selection == null)
                {
                    // A home/mode detour can reopen an existing form. Refreshing
                    // it would discard uncommitted fields before the load guard.
                    if (!pendingFields) Prepare();
                }
                else
                {
                    // Keep the live form, including the name, location and radio of a new placement.
                    setup.FindChild(selection.ButtonName, true, false)?.CallDeferred(Control.MethodName.GrabFocus);
                    selection = null;
                }
                break;
            case AtlasPage.Catalog:
                // Keep filters, page and compared variant when the user just looked at a build.
                if (index < 0 || catalogFocus != null || catalogForPlacement != (selection != null))
                {
                    catalogForPlacement = selection != null;
                    catalogPage.Present(supplied, versions, drafts, Go, sessionReturn, OpenBuild, Back,
                        SelectionTarget(), catalogFocus, selection == null ? PrepareTrial : null, BrowseParts);
                    catalogFocus = null;
                }
                break;
        }
    }

    private void OpenBuild(Build build, bool isDraft) => ConfirmDiscard(() =>
    {
        Edit(build, isDraft);
        // The catalog is the return address even if it was opened from an older working copy.
        if (selection == null) route.Remove(AtlasPage.Constructor);
        Go(AtlasPage.Constructor);
    });

    private void ConfirmDiscard(Action replace)
    {
        if (!HasWorkshopChanges)
        {
            replace();
            return;
        }
        string step = trial != null ? "Примерка не завершена. " : dirty ? "В полях остались правки. " : "";
        ConfirmCopy("КОНСТРУКТОР", "Заменить рабочую копию?",
            $"{step}Несохранённые изменения в «{title.Text}» будут потеряны. " +
            "Чтобы оставить их, отмените замену и сохраните черновик.", "Заменить", replace);
    }

    public override void _UnhandledKeyInput(InputEvent input)
    {
        if (!Visible || input is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape }) return;
        if (preflight != null) preflight.Cancel();
        else if (modes.Visible && modeBack != null) modeBack();
        else if (setup.Visible && planEditor.Visible)
        {
            if (FieldsReady()) ShowPlanOverview();
        }
        else if (!bench.Visible || !CancelWorkshopStep()) Back();
        GetViewport().SetInputAsHandled();
    }
}
