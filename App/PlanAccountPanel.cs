using Godot;

namespace Nrtk;

// Exercise the actual controls with synthetic accounts and no browser or network.
internal sealed record PlanAccountActions(
    Func<CancellationToken, Task<IReadOnlyList<PlanAccount>>> Accounts,
    Func<string?, Func<Uri, CancellationToken, Task>, bool, CancellationToken, Task<PlanAccount>> SignIn,
    Func<string, CancellationToken, Task<PlanAccount>> Use,
    Func<string, CancellationToken, Task<PlanSignOut>> SignOut,
    Func<string, CancellationToken, Task<IReadOnlyList<ResponsesModel>>> Models,
    Func<Uri, CancellationToken, Task> OpenBrowser)
{
    public static PlanAccountActions Official => new(
        token => PlanAuth.Shared.Accounts(token),
        (registration, browser, enable, token) => PlanAuth.Shared.SignIn(registration, browser, enable, token),
        (registration, token) => PlanAuth.Shared.Use(registration, token),
        (registration, token) => PlanAuth.Shared.SignOut(registration, token),
        (registration, token) => ResponsesSession.Models(PlanAuth.Shared.Bind(registration), token),
        (uri, token) =>
        {
            token.ThrowIfCancellationRequested();
            if (OS.ShellOpen(uri.AbsoluteUri) != Error.Ok)
                throw new InvalidOperationException("Не удалось открыть браузер. Проверьте браузер по умолчанию и повторите вход.");
            return Task.CompletedTask;
        });
}

internal sealed partial class PlanAccountPanel : VBoxContainer
{
    public static readonly Uri Usage = new("https://chatgpt.com/settings/usage");
    readonly PlanAccountActions actions;
    readonly Func<bool> context;
    readonly OptionButton account = new() { Name = "PlanAccount", AccessibilityName = "Аккаунт ChatGPT", FitToLongestItem = false, ClipText = true };
    readonly OptionButton model = new() { Name = "PlanModel", AccessibilityName = "Модель командования", FitToLongestItem = false, ClipText = true };
    readonly Label status = Wrapped(""), modelStatus = Wrapped("");
    readonly Button signIn, reauthorize, signOut, refresh, cancel, usage;
    readonly CancellationTokenSource lifetime = new();
    CancellationTokenSource? operation;
    PlanAccount[] accounts = [];
    ResponsesModel[] models = [];
    string? selected, selectedModel, pinned, requiredModel;
    long revision;
    bool active, busy, limitReached;

    public event Action? Changed;
    public Action? BeforeSignOut { get; init; }
    public string? Registration => CanContinue ? selected : null;
    public string? Model => CanContinue ? selectedModel : null;
    public string? AccountLabel => Selected?.Label;
    public bool Busy => busy;
    public bool CanContinue => Current(lifetime.Token) && !busy && Selected is { Connected: true, PlanEnabled: true } &&
        selectedModel != null && models.Any(m => m.Slug == selectedModel);
    PlanAccount? Selected => accounts.FirstOrDefault(a => a.Registration == selected);

    public PlanAccountPanel(Func<bool> context, PlanAccountActions? actions = null)
    {
        this.context = context;
        this.actions = actions ?? PlanAccountActions.Official;
        Name = "ChatGptPlanAccount";
        AddThemeConstantOverride("separation", 8);
        AddChild(Wrapped("Лимит ChatGPT · прямое подключение к OpenAI", true));
        AddChild(Wrapped("Подходящие запросы используют лимит вашего плана ChatGPT или баланс кредитов. Вход не отправляет данные боя. Остаток лимита здесь не рассчитывается."));
        AtlasUi.StyleChoice(account); AddChild(account);
        account.ItemSelected += index =>
        {
            if (busy) return;
            if (index <= 0) { selected = selectedModel = null; models = []; Render(); return; }
            string registration = accounts[(int)index - 1].Registration;
            Run(async token =>
            {
                await this.actions.Use(registration, token);
                if (!Current(token)) return;
                selected = registration;
                await Reload(token);
            });
        };
        var buttons = new HBoxContainer(); AddChild(buttons);
        signIn = AtlasUi.ActionButton("Continue with ChatGPT", () => Authorize(null), AtlasAction.Secondary);
        signIn.Name = "PlanSignIn"; buttons.AddChild(signIn);
        reauthorize = AtlasUi.ActionButton("Войти повторно", () => Authorize(selected), AtlasAction.Secondary);
        reauthorize.Name = "PlanReauthorize"; buttons.AddChild(reauthorize);
        signOut = AtlasUi.ActionButton("Выйти", () =>
        {
            if (selected == null || busy) return;
            string registration = selected;
            Run(async token =>
            {
                BeforeSignOut?.Invoke();
                var result = await this.actions.SignOut(registration, token);
                if (!Current(token)) return;
                await Reload(token);
                if (Current(token)) status.Text = result.RemoteRevocationConfirmed
                    ? "Вы вышли из аккаунта. Для продолжения войдите повторно."
                    : "Локальный выход выполнен. Отзыв доступа на сервере не подтверждён. Отключите НРТК в настройках ChatGPT.";
            });
        }, AtlasAction.Secondary);
        signOut.Name = "PlanSignOut"; buttons.AddChild(signOut);
        status.Name = "PlanAccountStatus"; AddChild(status);
        AtlasUi.StyleChoice(model); AddChild(model);
        model.ItemSelected += index =>
        {
            if (busy || requiredModel != null) return;
            selectedModel = index > 0 ? models[(int)index - 1].Slug : null;
            Render();
        };
        modelStatus.Name = "PlanModelStatus"; AddChild(modelStatus);
        var bottom = new HBoxContainer(); AddChild(bottom);
        usage = AtlasUi.ActionButton("Лимиты и кредиты ChatGPT ↗", () => Run(token => this.actions.OpenBrowser(Usage, token)), AtlasAction.Link);
        usage.Name = "PlanManageUsage"; bottom.AddChild(usage);
        refresh = AtlasUi.ActionButton("Обновить", () => Run(Reload), AtlasAction.Secondary);
        refresh.Name = "PlanRefresh"; bottom.AddChild(refresh);
        cancel = AtlasUi.ActionButton("Отменить ожидание", () =>
        {
            CancelOperation();
            status.Text = "Действие отменено. Данные боя не отправлены. Обновите состояние аккаунта для продолжения.";
            Render();
        }, AtlasAction.Secondary);
        cancel.Name = "PlanCancel"; bottom.AddChild(cancel);
        TreeExiting += () => { active = false; CancelOperation(); lifetime.Cancel(); };
        Visible = false;
        Render();
    }

    static Label Wrapped(string text, bool strong = false)
    {
        var label = AtlasUi.Text(text, 15, AtlasUi.Ink, strong);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        return label;
    }

    public void Activate(string? registration = null, string? savedModel = null)
    {
        if (active && pinned == registration && requiredModel == savedModel) return;
        CancelOperation();
        active = Visible = true;
        pinned = registration; requiredModel = savedModel;
        selected = registration; selectedModel = savedModel;
        Run(Reload);
    }

    public void Deactivate()
    {
        active = Visible = false;
        CancelOperation();
        Render();
    }

    bool Current(CancellationToken token) => active && !token.IsCancellationRequested &&
        IsInsideTree() && !IsQueuedForDeletion() && context();

    void CancelOperation()
    {
        revision++;
        operation?.Cancel();
        operation = null;
        busy = false;
        models = [];
    }

    async void Run(Func<CancellationToken, Task> work)
    {
        if (!Current(lifetime.Token) || busy) return;
        long request = ++revision;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        operation = stop; busy = true; limitReached = false; Render();
        try { await work(stop.Token); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (request == revision && Current(stop.Token))
            {
                limitReached = error is ResponsesFailure { Code: "subscription_sharing_usage_limit_exceeded" };
                status.Text = error is ResponsesFailure ? error.Message : LocalFile.Explain(error);
            }
        }
        finally
        {
            if (request == revision && Current(stop.Token))
            {
                operation = null; busy = false; Render();
            }
        }
    }

    async Task Reload(CancellationToken token)
    {
        var found = await actions.Accounts(token);
        if (!Current(token)) return;
        accounts = [.. found];
        selected = pinned ?? (accounts.Any(a => a.Registration == selected) ? selected :
            accounts.FirstOrDefault(a => a.Active)?.Registration);
        models = [];
        if (Selected is { Connected: true, PlanEnabled: true })
        {
            status.Text = "Подключён выбранный аккаунт ChatGPT. Загружаем доступные модели…";
            Render();
            var offered = await actions.Models(selected!, token);
            if (!Current(token)) return;
            models = [.. offered];
            selectedModel = requiredModel ?? (models.Any(m => m.Slug == selectedModel) ? selectedModel :
                models.Any(m => m.Slug == ResponsesSession.DefaultModel) ? ResponsesSession.DefaultModel : null);
            status.Text = "Подключён аккаунт ChatGPT. Запросы после согласия используют его лимит или кредиты.";
        }
        else status.Text = pinned != null && Selected == null
            ? "Закреплённый за боем аккаунт отсутствует на этом компьютере. Подключите тот же аккаунт повторно."
            : Selected is { Connected: true }
                ? "Разрешение использовать план ChatGPT не подтверждено. Войдите повторно и разрешите использование плана."
                : "Аккаунт ChatGPT не подключён. Войдите через официальный браузерный экран.";
    }

    void Authorize(string? registration)
    {
        if (busy) return;
        var known = accounts.Select(a => a.Registration).ToHashSet(StringComparer.Ordinal);
        Run(async token =>
        {
            status.Text = "Завершите вход в браузере. Можно отменить ожидание здесь.";
            bool enablePlan = registration == null || accounts.FirstOrDefault(a => a.Registration == registration) is
                { Connected: true, PlanEnabled: false };
            var connected = await actions.SignIn(registration, actions.OpenBrowser, enablePlan, token);
            if (!Current(token)) return;
            if (pinned != null && connected.Registration != pinned)
                throw new InvalidOperationException("Этот бой закреплён за другим аккаунтом. Войдите повторно в закреплённый аккаунт.");
            selected = connected.Registration;
            if (!known.Contains(connected.Registration))
            {
                var welcome = new AcceptDialog { Name = "PlanWelcome", Title = "Используется ваш план ChatGPT", OkButtonText = "Понятно" };
                var body = Wrapped("Подходящие запросы НРТК используют лимит вашего плана ChatGPT или кредиты. Просмотр и изменение лимитов доступны по ссылке «Лимиты и кредиты ChatGPT».");
                body.CustomMinimumSize = new(520, 100);
                AtlasUi.ShowDialog(this, welcome, body);
            }
            await Reload(token);
        });
    }

    void Render()
    {
        account.Clear(); account.AddItem("Выберите аккаунт ChatGPT");
        foreach (var item in accounts) account.AddItem(item.Label + (item.Connected ? "" : " · вход не выполнен"));
        int index = Array.FindIndex(accounts, a => a.Registration == selected);
        account.Select(index + 1);
        account.TooltipText = Selected?.Label ?? "Выберите аккаунт ChatGPT";
        account.Disabled = busy || pinned != null;
        signIn.Visible = pinned == null;
        signIn.Disabled = busy;
        reauthorize.Disabled = busy || Selected == null;
        reauthorize.Text = Selected is { Connected: true, PlanEnabled: false } ? "Разрешить план ChatGPT" : "Войти повторно";
        signOut.Disabled = busy || Selected is not { Connected: true };
        model.Clear(); model.AddItem("Выберите доступную модель");
        foreach (var item in models) model.AddItem(item.Name + " · " + item.Slug);
        model.Select(Array.FindIndex(models, m => m.Slug == selectedModel) + 1);
        model.TooltipText = selectedModel ?? "Выберите доступную модель";
        model.Disabled = busy || requiredModel != null || models.Length == 0;
        modelStatus.Text = requiredModel != null
            ? $"Модель сохранённого боя · {requiredModel}. Командир high, лейтенанты medium." +
                (models.Length > 0 && !models.Any(m => m.Slug == requiredModel) ? " Модель недоступна этому аккаунту. Автоматической замены нет." : "")
            : "Командир high, лейтенанты medium. Выбор действует для обеих сторон." +
                (models.Length > 0 && selectedModel == null ? " Выберите модель явно. Автоматической замены Terra нет." : "");
        if (!busy && Selected is { Connected: true, PlanEnabled: true } && models.Length == 0)
            modelStatus.Text += " Каталог моделей пуст или не загружен. Нажмите «Обновить». Подготовка недоступна.";
        refresh.Disabled = busy;
        AtlasUi.Paint(usage, limitReached ? AtlasAction.Primary : AtlasAction.Link);
        cancel.Visible = busy;
        Changed?.Invoke();
    }
}
