using Godot;

namespace Nrtk;

public partial class Workshop
{
    private string? resourceId, channelId;
    private int channelMode, outageIndex;

    private static string ChannelLabel(TransportLink link)
    {
        string direction = $"{link.From} → {link.To}";
        return link.Id == direction ? direction : $"{direction} · {link.Id}";
    }

    private void TransmissionResources()
    {
        var all = scenario.Resources;
        var current = all.FirstOrDefault(r => r.Id == resourceId) ?? (resourceId == "" ? null : all.FirstOrDefault());
        Labeled("Ресурс обеих сторон", Navigate("TransmissionResource",
            [.. all.Select(r => $"{r.Id} · {r.BytesPerSecond} Б/с"), "+ Новый ресурс"],
            current == null ? all.Length : Array.IndexOf(all, current), i => resourceId = i == all.Length ? "" : all[i].Id));
        Note("Ресурсы общие для сценария. Изменение скорости затронет все направления, которые занимают этот ресурс. Они передают по очереди.");
        var name = current == null ? Entry("Имя ресурса", "") : null;
        var speed = NumericEntry("Предел, Б/с", (current?.BytesPerSecond ?? 1024).ToString());
        if (current != null)
        {
            form.AddChild(Removal("Удалить ресурс", () => UpdatePlan(scenario.RemoveResource(current))));
            var links = scenario.Links.Where(l => l.Resources.Contains(current.Id)).ToArray();
            if (links.Length == 0) Note("Свободен. Выберите его в «Направлениях».");
            foreach (var link in links)
            {
                var source = scenario.Terminals.Single(t => t.Id == link.From);
                string team = source.Station?.Side ?? scenario.SideOf(source.Vehicle);
                Note($"{TeamPresentation.Name(team)} · {ChannelLabel(link)}");
            }
        }
        readPlan = () =>
        {
            string id = current?.Id ?? name!.Text.Trim();
            var next = scenario.PutResource(current, new(id, Parse<double>(speed.Text, "Предел")));
            resourceId = id;
            UpdatePlan(next);
        };
    }

    private void ChannelForm()
    {
        var ports = ServicePorts();
        if (ports.Length < 2) { Note("Создайте хотя бы два терминала своей стороны."); return; }
        if (scenario.Resources.Length == 0) { Note("Сначала добавьте ресурс в «Ресурсы передачи»."); return; }
        var links = scenario.Links.Where(l => ports.Any(t => t.Id == l.From)).ToArray();
        var current = links.FirstOrDefault(l => l.Id == channelId) ?? (channelId == "" ? null : links.FirstOrDefault());
        Labeled("Направление", Navigate("Channel",
            [.. links.Select(ChannelLabel), "+ Новое направление"],
            current == null ? links.Length : Array.IndexOf(links, current), i =>
            {
                channelId = i == links.Length ? "" : links[i].Id;
                channelMode = outageIndex = 0;
            }));
        if (current != null)
        {
            var outages = scenario.Outages.Where(o => o.Link == current.Id).ToArray();
            var modes = new List<string> { "Соединение", $"Перерывы · {outages.Length}" };
            if (current.Line == null)
                modes.Add(scenario.Networks.Any(n => n.Link == current.Id) ? "Окно внешней сети · задано" : "Окно внешней сети");
            if (channelMode >= modes.Count) channelMode = 0;
            Labeled("Настройки", Navigate("ChannelMode", modes, channelMode, i => channelMode = i));
            if (channelMode == 1) { OutageForm(current.Id, outages); return; }
            if (channelMode == 2) { WindowFields(current.Id); return; }
            form.AddChild(Removal("Удалить направление", () => UpdatePlan(scenario.RemoveLink(current))));
        }
        Note("Соедините два терминала в одном направлении. Обратное направление для ответов и подтверждений создаётся отдельно.");
        var name = current == null ? Entry("Имя направления", "") : null;
        int Index(string? id, int fallback) => id == null ? fallback : Array.FindIndex(ports, t => t.Id == id);
        var from = SelectField("Откуда", ports.Select(t => t.Id), Index(current?.From, 0));
        var to = SelectField("Куда", ports.Select(t => t.Id), Index(current?.To, 1));
        var media = SelectField("Среда", [], -1);
        var speed = NumericEntry("Скорость, Б/с", (current?.BytesPerSecond ?? 1024).ToString());
        var delay = NumericEntry("Задержка, с", Seconds(current?.LatencyUs ?? 100_000), NumericVoiceKind.Seconds);
        var chance = NumericEntry("Вероятность · 0–1", (current?.Success ?? 1).ToString());
        var group = YesNo("Групповая передача", current?.Multicast ?? false);
        Note("Для общей радиопередачи нужны одинаковые скорость и набор ресурсов. Успех приёма определяется для каждого адресата отдельно.");
        var frame = Labeled("Занять ресурсы", new ScrollContainer
        {
            CustomMinimumSize = new(0, 116), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true
        });
        var list = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        frame.AddChild(list);
        var checks = new Dictionary<TransportResource, CheckBox>();
        var limit = Text("", 15, Teal, true);
        limit.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        form.AddChild(limit);
        (string? Line, double Limit)[] options = [];
        void Preview()
        {
            if (media.Selected < 0) { limit.Text = "Нет подходящей среды. Проверьте устройства и провод данных в выбранном направлении."; return; }
            var chosen = checks.Where(p => p.Value.ButtonPressed).Select(p => p.Key).ToArray();
            if (chosen.Length == 0) { limit.Text = "Нужен хотя бы один ресурс передачи."; return; }
            if (!double.TryParse(speed.Text.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture, out double rate)
                || !double.IsFinite(rate) || rate <= 0) { limit.Text = "Укажите положительную скорость."; return; }
            double cap = Math.Min(Math.Min(options[media.Selected].Limit, rate), chosen.Min(r => r.BytesPerSecond));
            limit.Text = $"Предел по настройкам — {cap:G5} Б/с. Одновременно заняты — {string.Join(", ", chosen.Select(r => r.Id))}.";
        }
        foreach (var r in scenario.Resources.OrderByDescending(r => current?.Resources.Contains(r.Id) == true))
        {
            var check = new CheckBox
            {
                Text = $"{r.Id} · {r.BytesPerSecond} Б/с", ClipText = true, TooltipText = r.Id,
                ButtonPressed = current?.Resources.Contains(r.Id) == true
            };
            foreach (string state in new[] { "font_color", "font_focus_color", "font_hover_color", "font_pressed_color", "font_hover_pressed_color" })
                check.AddThemeColorOverride(state, Ink);
            check.AddThemeFontSizeOverride("font_size", 15);
            check.Toggled += _ => { MarkFields(); Preview(); };
            list.AddChild(check);
            checks.Add(r, check);
        }
        var ready = ReadyBuilds;
        void Media()
        {
            media.Clear();
            options = from.Selected < 0 || to.Selected < 0 ? [] :
                scenario.LinkMedia(ports[from.Selected], ports[to.Selected], ready);
            foreach (var option in options) media.AddItem(option.Line == null ? "Радио" : $"Провод · {option.Line}");
            media.Disabled = options.Length == 0;
            if (options.Length == 0) media.Text = "Нет подходящей среды";
            else
            {
                int index = Array.FindIndex(options, m => m.Line == current?.Line);
                bool original = current != null && ports[from.Selected].Id == current.From && ports[to.Selected].Id == current.To;
                media.Select(original ? index : Math.Max(0, index));
                if (media.Selected < 0) media.Text = "Выберите среду заново";
            }
            Preview();
        }
        Media();
        from.ItemSelected += _ => Media();
        to.ItemSelected += _ => Media();
        media.ItemSelected += _ => Preview();
        speed.TextChanged += _ => Preview();
        readPlan = () =>
        {
            if (media.Selected < 0) throw new InvalidDataException("Выберите разные терминалы с подходящей средой передачи.");
            string id = current?.Id ?? name!.Text.Trim();
            var link = new TransportLink(id, ports[from.Selected].Id, ports[to.Selected].Id,
                [.. checks.Where(p => p.Value.ButtonPressed).Select(p => p.Key.Id)], Parse<double>(speed.Text, "Скорость"),
                Micros(delay, "Задержка"), Parse<double>(chance.Text, "Вероятность"), group.Selected == 1, options[media.Selected].Line);
            var next = scenario.PutLink(current, link, ready);
            channelId = id;
            UpdatePlan(next);
        };
    }

    private void OutageForm(string link, LinkOutage[] outages)
    {
        outageIndex = Math.Min(outageIndex, outages.Length);
        Labeled("Перерыв", Navigate("LinkOutage",
            [.. outages.Select(o => $"{Seconds(o.FromUs)} – {Seconds(o.UntilUs)} с"), "+ Новый перерыв"],
            outageIndex, i => outageIndex = i));
        var current = outages.ElementAtOrDefault(outageIndex);
        var start = NumericEntry("Начало, с от старта", Seconds(current?.FromUs ?? 0), NumericVoiceKind.Seconds);
        var end = NumericEntry("Конец, с от старта", current == null ? "" : Seconds(current.UntilUs), NumericVoiceKind.Seconds);
        Note("Перерыв отключает только это направление. С момента окончания оно доступно, если позволяют окно сети, другие перерывы и состояние техники.");
        if (current != null)
            form.AddChild(Removal("Удалить перерыв", () => UpdatePlan(scenario with
            {
                Outages = [.. scenario.Outages.Where(o => !ReferenceEquals(o, current))]
            })));
        readPlan = () =>
        {
            var next = new LinkOutage(link, Micros(start, "Начало"), Micros(end, "Конец"));
            if (next.FromUs < 0 || next.UntilUs <= next.FromUs)
                throw new InvalidDataException("Начало перерыва от 0 с, конец позже начала.");
            UpdatePlan(scenario with
            {
                Outages = current == null ? [.. scenario.Outages, next] :
                    [.. scenario.Outages.Select(o => ReferenceEquals(o, current) ? next : o)]
            });
        };
    }
}
