using Godot;

namespace Nrtk;

public partial class Workshop
{
    private int communicationTab;
    private string? groupName, boardScope;

    private void Communication(ActorProfile a)
    {
        form.AddChild(Navigate("Communication",
            ["Адресная книга", "Группы связи", "Данные машин", "Общая картина", "Начальное донесение"],
            communicationTab, i => communicationTab = i));
        switch (communicationTab)
        {
            case 0: Addresses(a); break;
            case 1: Groups(); break;
            case 2: Feeds(a); break;
            case 3: Publications(a); break;
            case 4: BriefingForm(a); break;
        }
    }

    private MailGroup[] SideGroups => scenario.Groups.Where(g => g.Members.All(People.Contains)).ToArray();

    private void Addresses(ActorProfile a)
    {
        var receive = YesNo("Принимать сообщения", a.ReceiveMail);
        Note($"Отправитель — «{a.Actor}». «Только известен» не даёт права отправки. Для каждого адресата, в том числе в группе, нужны связь и разрешение на приём. Право ставить задачи задаётся отдельно.");
        Note("Для доклада укажите в «Текстах и сведениях» команду «Доложи <адрес>». Встроенная программа отправляет письмом свежую оценку положения объекта. Одного направления на звук недостаточно.");
        var groups = SideGroups.Select(g => g.Name).ToArray();
        var list = a.Addresses.Select(m => m.Address).Union(People.Where(id => id != a.Actor)).Union(groups);
        var fields = new Dictionary<string, OptionButton>();
        foreach (var id in list)
        {
            var previous = a.Addresses.FirstOrDefault(m => m.Address == id);
            fields[id] = SelectField(groups.Contains(id) ? $"Группа · {id}" : id,
                ["Неизвестен", "Только известен", "Отправка разрешена"], previous == null ? 0 : previous.CanSend ? 2 : 1);
        }
        readPlan = () =>
        {
            if (a.Briefing != null && fields[a.Briefing.Address].Selected == 0)
                throw new InvalidDataException("Сначала измените адрес или снимите начальное донесение.");
            UpdatePlan(WithActor(a with
            {
                ReceiveMail = receive.Selected == 1,
                Addresses = fields.Where(f => f.Value.Selected != 0).Select(f => new MailAddress(f.Key, f.Value.Selected == 2)).ToArray()
            }));
        };
    }

    private void Groups()
    {
        var groups = SideGroups;
        var group = groups.FirstOrDefault(g => g.Name == groupName) ?? (groupName == "" ? null : groups.FirstOrDefault());
        Labeled("Группа", Navigate("Group", [.. groups.Select(g => g.Name), "+ Новая группа"],
            group == null ? groups.Length : Array.IndexOf(groups, group), i => groupName = i == groups.Length ? "" : groups[i].Name));
        var name = group == null ? Entry("Адрес группы", "") : null;
        Note("Отметьте получателей своей стороны. Затем откройте «Адресную книгу» отправителя и разрешите отправку группе.");
        var members = People.ToDictionary(id => id, id => YesNo(id, group?.Members.Contains(id) == true));
        if (group != null) form.AddChild(Removal("Удалить группу из адресных книг", () =>
        {
            if (scenario.Actors.Any(a => a.Briefing?.Address == group.Name))
                throw new InvalidDataException("Сначала измените адрес начального донесения группе.");
            groupName = null;
            UpdatePlan(scenario with
            {
                Groups = GroupsWithout(group),
                Actors = scenario.Actors.Select(a => a with
                    { Addresses = a.Addresses.Where(m => m.Address != group.Name).ToArray() }).ToArray()
            });
        }));
        MailGroup[] GroupsWithout(MailGroup? previous) => scenario.Groups.Where(g => g != previous).ToArray();
        readPlan = () =>
        {
            string id = group?.Name ?? name!.Text.Trim();
            if (group == null) CheckAddress(id);
            var selected = members.Where(m => m.Value.Selected == 1).Select(m => m.Key).ToArray();
            if (selected.Length == 0) throw new InvalidDataException("Включите в группу хотя бы одного актора.");
            groupName = id;
            UpdatePlan(scenario with { Groups = [.. GroupsWithout(group), new(id, selected)] });
        };
    }

    private void Feeds(ActorProfile a)
    {
        Note($"Получатель — «{a.Actor}». Телеметрия сообщает состояние машины, поток передаёт наблюдения датчиков. Работающий контроллер формирует эти данные раз в секунду. Почта при этом может быть пустой.");
        Note("Доступ к данным не даёт права командовать. При обрыве связи или отзыве доступа полученные сведения остаются.");
        if (!a.Program.External && a.Role is ActorRole.Operator or ActorRole.Onboard)
            Note($"Для команд встроенной программе нужна телеметрия моложе {Seconds(a.MaxAgeUs)} с от замера.");
        var row = Row();
        row.AddChild(Act("Настроить сеть связи", OpenNetwork));
        row.AddChild(Act("Распорядители прав", () => { rightsTab = 2; ShowPlanDetails(6); }));
        var fields = new Dictionary<string, OptionButton>();
        var ready = ReadyBuilds;
        foreach (var v in scenario.Vehicles.Where(v => v.Side == Side))
        {
            string vehicle = v.Vehicle;
            bool primary = vehicle == a.Vehicle;
            var feed = a.Feeds.FirstOrDefault(f => f.Source == vehicle);
            int flags = feed == null ? 0 : 1 + (feed.Telemetry ? 1 : 0) + (feed.Live ? 2 : 0);
            var choice = SelectField(vehicle,
                [primary ? "По умолчанию · телеметрия основной машины" : "Не подключено",
                    "Запрет обоих", "Телеметрия", "Поток наблюдений", "Телеметрия и поток"], flags);
            fields[vehicle] = choice;
            var radio = ready.FirstOrDefault(b => b.Id == v.BuildId && b.Version == v.Version)?.Radio;
            var details = Row();
            var cost = Text("", 15, Muted);
            cost.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            cost.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            details.AddChild(cost);
            string path = FeedPath(a, vehicle, details);
            void ShowCost()
            {
                bool telemetry = choice.Selected is 2 or 4 || choice.Selected == 0 && primary;
                bool live = choice.Selected is 3 or 4;
                details.Visible = telemetry || live;
                if (!details.Visible) return;
                var packets = new List<string>();
                if (telemetry) packets.Add(radio == null ? "Уточните версию для телеметрии" :
                    $"Снимок {radio.ReadingBytes} Б, срок {Seconds(radio.LifetimeUs)} с");
                if (live)
                {
                    bool raw = primary && a.Interpretation != null;
                    string type = raw ? "Поток с исходными сигналами" : "Поток";
                    packets.Add($"{type} {scenario.Live.PortionBytes(raw)} Б, срок {Seconds(scenario.Live.LifetimeUs)} с");
                }
                cost.Text = string.Join(" · ", packets) + ". " + path;
            }
            choice.ItemSelected += _ => ShowCost();
            ShowCost();
        }
        Note("Для каждого пакета указан срок доставки. На каждом участке он занимает место в очереди и расходует полосу. «Запрет обоих» оставляет источник для выдачи прав во время боя.");
        readPlan = () =>
        {
            var next = WithActor(a with
            {
                Feeds = fields.Where(f => f.Value.Selected > 0).Select(f => new Feed(f.Key,
                    f.Value.Selected is 2 or 4, f.Value.Selected is 3 or 4)).ToArray()
            });
            RequireAdminKeys(next);
            UpdatePlan(next);
        };
    }

    private string FeedPath(ActorProfile a, string source, HBoxContainer details)
    {
        if (a.Local && source == a.Vehicle) return "На борту, без расхода канала.";
        if (scenario.Terminals.Length == 0)
            return source == a.Vehicle ? "Автоматическая сеть основной машины." : "Для другой машины настройте сеть.";
        string? Port(string address) => scenario.Terminals.FirstOrDefault(t => t.Addresses?.Contains(address) == true)?.Id;
        if (Port(source) is not { } from) return "Назначьте терминал машины в сети.";
        if (Port(a.Actor) is not { } to) return "Назначьте терминал получателя в «Участниках».";
        string direction = $"«{from}» → «{to}»";
        var links = scenario.Links.Where(l => l.From == from && l.To == to).ToArray();
        if (links.Length == 0)
            return $"Нет прямого направления {direction}. Проверьте сеть и ретрансляцию.";
        if (links.Length > 1)
            return $"{direction} · прямых направлений — {links.Length}. Сравните их в разделе «Направления».";
        var link = links[0];
        details.AddChild(Act("Открыть направление", () =>
        {
            networkTab = 3;
            channelId = link.Id;
            channelMode = outageIndex = 0;
            ShowPlanDetails(0, 10);
        }));
        return $"Задано направление {direction}" +
            (scenario.Outages.Any(o => o.Link == link.Id) ? " · есть перерывы" : "") +
            (scenario.Networks.Any(n => n.Link == link.Id) ? " · есть окно связи" : "") + ".";
    }

    private void Publications(ActorProfile a)
    {
        var board = scenario.Boards.FirstOrDefault(b => b.Side == Side);
        var ports = ServicePorts();
        if (ports.Length == 0)
        {
            Note("Для сервиса нужен терминал своей стороны. Сначала настройте сеть.");
            form.AddChild(Act("Настроить сеть связи", OpenNetwork));
            return;
        }
        var address = board == null ? Entry("Адрес сервиса", "") : null;
        int selected = Array.FindIndex(ports, t => t.Addresses?.Contains(board?.Address ?? a.Actor) == true);
        var station = SelectField("Терминал сервиса", ports.Select(t => t.Id), Math.Max(0, selected));
        if (board != null)
        {
            Note($"Сервис «{board.Address}». При переносе изменится путь к общей картине и складу для всей стороны.");
            form.AddChild(Act("Настроить выдачу запасов", OpenStockRights));
        }
        Note("Для склада достаточно адреса сервиса. Новый раздел общей картины можно оставить пустым. На общей станции обмен местный, между разными терминалами нужны каналы.");
        var scopes = board?.Grants.Select(g => g.Scope).Distinct().ToArray() ?? [];
        int index = Array.IndexOf(scopes, boardScope);
        if (index < 0) index = boardScope == "" ? scopes.Length : 0;
        Labeled("Раздел", Navigate("Scope", [.. scopes, "+ Новый раздел"], index,
            i => boardScope = i == scopes.Length ? "" : scopes[i]));
        string active = index < scopes.Length ? scopes[index] : "";
        var title = active == "" ? Entry("Название раздела", "") : null;
        var grant = board?.Grants.FirstOrDefault(g => g.Actor == person && g.Scope == active);
        var subscription = board?.Subscriptions.FirstOrDefault(s => s.Actor == person && s.Scope == active);
        var read = YesNo("Чтение", grant?.Read == true);
        var publish = YesNo("Публикация", grant?.Publish == true);
        var edit = YesNo("Правка публикаций", grant?.Edit == true);
        var seconds = NumericEntry("Период подписки, с", (subscription?.IntervalUs / 1_000_000m)?.ToString() ?? "", NumericVoiceKind.Seconds);
        Note("Без подписки оставьте период пустым. Запрет чтения не стирает уже полученные сведения.");
        readPlan = () =>
        {
            string service = board?.Address ?? address!.Text.Trim();
            if (board == null) CheckAddress(service);
            string scope = title?.Text.Trim() ?? active;
            var updated = board ?? new BoardProfile(Side, service, [], []);
            var next = scenario with { Terminals = AssignTerminal(service, ports[station.Selected]) };
            if (scope == "" && read.Selected == 0 && publish.Selected == 0 && edit.Selected == 0 && seconds.Text.Trim() == "")
            {
                UpdatePlan(board == null ? next with { Boards = [.. next.Boards, updated] } : next);
                return;
            }
            if (scope == "" || title != null && scopes.Contains(scope))
                throw new InvalidDataException("Задайте уникальное название раздела.");
            long interval = seconds.Text.Trim() == "" ? 0 :
                checked((long)decimal.Round(Parse<decimal>(seconds.Text, "Период подписки") * 1_000_000));
            if (interval <= 0 && seconds.Text.Trim() != "")
                throw new InvalidDataException("Период должен быть положительным.");
            var subs = updated.Subscriptions.Where(s => s != subscription).ToList();
            if (interval != 0) subs.Add(new(a.Actor, scope, interval));
            updated = updated with
            {
                Grants = [.. updated.Grants.Where(g => g != grant),
                    new(a.Actor, scope, read.Selected == 1, publish.Selected == 1, edit.Selected == 1)],
                Subscriptions = [.. subs]
            };
            boardScope = scope;
            UpdatePlan(next with { Boards = [.. scenario.Boards.Where(b => b != board), updated] });
        };
    }

    private void BriefingForm(ActorProfile a)
    {
        string[] recipients = a.Addresses.Select(m => m.Address).ToArray();
        string[] scopes = scenario.Boards.SelectMany(b => b.Grants).Where(g => g.Actor == person).Select(g => g.Scope).ToArray();
        var target = SelectField("Адрес", ["Не отправлять", .. recipients], Array.IndexOf(recipients, a.Briefing?.Address) + 1);
        var scope = SelectField("Раздел общей картины", ["Без публикации", .. scopes], Array.IndexOf(scopes, a.Briefing?.Scope) + 1);
        var text = Paragraph("Текст донесения", a.Briefing?.Text ?? "", 120);
        Note("Начальное донесение использует контрольная программа оператора или бортового актора. Для отправки и публикации нужны соответствующие разрешения.");
        readPlan = () =>
        {
            if (target.Selected != 0 && string.IsNullOrWhiteSpace(text.Text))
                throw new InvalidDataException("Введите текст донесения или выберите «Не отправлять».");
            UpdatePlan(WithActor(a with
            {
                Briefing = target.Selected == 0 ? null : new(recipients[target.Selected - 1], text.Text,
                    scope.Selected == 0 ? null : scopes[scope.Selected - 1])
            }));
        };
    }
}
