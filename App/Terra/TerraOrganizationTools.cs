using System.Text.Json;

namespace Nrtk;

internal sealed class TerraOrganizationTools : ITerraToolModule
{
    const string Empty = """{"type":"object","properties":{},"additionalProperties":false}""";
    const string DetachmentSchema = """
        {"type":"object","properties":{"actor":{"type":"string"},"name":{"type":"string"},"prompt":{"type":"string"},"operators":{"type":"array","items":{"type":"string"}},"vehicles":{"type":"array","items":{"type":"string"}},"reserve":{"type":"array","items":{"type":"object","properties":{"item":{"type":"string"},"quantity":{"type":"integer","minimum":1}},"required":["item","quantity"],"additionalProperties":false}},"terminal":{"type":"string"}},"required":["actor"],"additionalProperties":false}
        """;

    public IReadOnlyList<TerraTool> Tools { get; } = [
        new("roster", "Своя организация: непосредственное подчинение, принадлежность машин, управляющие функций и личные задачи. Принадлежность не даёт управление функцией.", TerraToolJson.Schema(Empty), Research: true),
        new("resources", "При подготовке — объявленные силы, складские запасы, закреплённый резерв и маршруты. В бою — только полученный складской учёт, свои запросы и последние подтверждённые результаты.", TerraToolJson.Schema(Empty), Research: true),
        new("communications", "Личные адреса и права. До старта доступны терминалы для размещения лейтенантов. В бою local показывает свой терминал, занятость общей очереди в байтах и свои ожидания подтверждения с номером попытки. streams показывает возраст и путь полученных данных. linkEvents группирует события связи на начало решения. Эти сведения не устанавливают причину молчания удалённой машины.", TerraToolJson.Schema(Empty), Research: true),
        new("unit", "Объявленная комплектация своей доступной машины и только полученные донесения о ней. Отсутствие донесений не означает исправность или отсутствие машины.",
            TerraToolJson.Schema("""{"type":"object","properties":{"vehicle":{"type":"string"}},"required":["vehicle"],"additionalProperties":false}"""), Research: true),
        new("assign_control", "Назначить допущенного кандидата на функцию (handover). При подготовке меняет начальное назначение и снимает затронутую готовность; в бою распоряжение доставляется машине и проходит её проверку/подготовку. expectedNumber берётся из roster.Controls. candidate=null освобождает функцию; принадлежность машины не меняется.",
            TerraToolJson.Schema("""{"type":"object","properties":{"vehicle":{"type":"string"},"function":{"type":"string","enum":["Drive","Payload","Controller","Camera","Mechanics"]},"expectedNumber":{"type":"integer","minimum":1},"candidate":{"type":["string","null"]}},"required":["vehicle","function","expectedNumber","candidate"],"additionalProperties":false}"""), Mutates: true),
        new("permission_change", "Изменить только разрешение из списка Administered через существующую доставку и проверку редакции. Текст и принадлежность отряду сами по себе прав не создают.",
            TerraToolJson.Schema("""{"type":"object","properties":{"key":{"type":"object","properties":{"actor":{"type":"string"},"kind":{"type":"string"},"endpoint":{"type":"string"},"function":{"type":"string"},"scope":{"type":"string"}},"required":["actor","kind","endpoint"]},"expectedRevision":{"type":"integer","minimum":1},"allow":{"type":"boolean"}},"required":["key","expectedRevision","allow"],"additionalProperties":false}"""), Mutates: true),
        new("send_message", "Отправить замысел, вопрос или ответ по обычной игровой связи на личный/групповой адрес. Группа фиксирует адресатов при отправке. Свободный текст оператору не запускает программу.",
            TerraToolJson.Schema("""{"type":"object","properties":{"address":{"type":"string"},"text":{"type":"string"},"confirm":{"type":"boolean"}},"required":["address","text"],"additionalProperties":false}"""), Mutates: true),
        new("stock_request", "Оформить реальную выдачу своего закреплённого резерва или распоряжение штаба складу. Подготовка не выдаёт ресурс мгновенно: заявка отправится при старте. При нехватке/чужом закреплении склад откажет; stock_query/resources дают известный результат.",
            TerraToolJson.Schema("""{"type":"object","properties":{"id":{"type":"string"},"warehouse":{"type":"string"},"item":{"type":"string"},"recipient":{"type":"string"},"quantity":{"type":"integer","minimum":1},"cancel":{"type":"boolean"},"workId":{"type":"string"}},"required":["id","warehouse","item","recipient"],"additionalProperties":false}"""), Mutates: true),
        new("stock_query", "Запросить учёт конкретного раздела склада по игровой связи. Ответ может запаздывать; ресурсы показывает resources. Запрос не меняет остатков.",
            TerraToolJson.Schema("""{"type":"object","properties":{"warehouse":{"type":"string"},"scope":{"type":"string"}},"required":["warehouse","scope"],"additionalProperties":false}"""), Mutates: true),
        new("create_detachment", "До старта создать лейтенанта с личным prompt, операторами, техникой и закреплённым reserve. До пяти отрядов; терминал своей стороны выбирается явно или используется станция штаба. Изменение снимает затронутую готовность.", TerraToolJson.Schema(DetachmentSchema), Mutates: true),
        new("change_detachment", "До старта изменить указанные поля отряда. В бою подчинение и принадлежность меняются отдельными доставляемыми распоряжениями reparent/transfer_vehicle.", TerraToolJson.Schema(DetachmentSchema), Mutates: true),
        new("disband_detachment", "До старта удалить отряд. В бою поставить доставляемые передачи его операторов и машин штабу; личность лейтенанта и журнал сохраняются.",
            TerraToolJson.Schema("""{"type":"object","properties":{"actor":{"type":"string"}},"required":["actor"],"additionalProperties":false}"""), Mutates: true),
        new("allocate", "До старта заменить закреплённый reserve отряда. В бою quantity задаёт желаемый незадействованный остаток на складе, 0 освобождает его; expectedRevision берётся из resources.Reserves. Существующие поставки не переназначаются. Каждый ресурс имеет отдельный складской результат.",
            TerraToolJson.Schema("""{"type":"object","properties":{"actor":{"type":"string"},"id":{"type":"string"},"reserve":{"type":"array","items":{"type":"object","properties":{"item":{"type":"string"},"quantity":{"type":"integer","minimum":0},"expectedRevision":{"type":"integer","minimum":1}},"required":["item","quantity"],"additionalProperties":false}}},"required":["actor","reserve"],"additionalProperties":false}"""), Mutates: true),
        new("assign_mission", "Личное поручение лейтенанту. До старта обновляет prompt и готовность; в бою идёт штатным сообщением. Свободный текст задаёт замысел лейтенанту, а не программу оператору.",
            TerraToolJson.Schema("""{"type":"object","properties":{"actor":{"type":"string"},"instructions":{"type":"string"},"id":{"type":"string"}},"required":["actor","instructions"],"additionalProperties":false}"""), Mutates: true),
        new("reparent", "Передать оператору распоряжение сменить непосредственного командира. ExpectedRevision берётся из roster. Старое право отзывается у получателя после доставки; принятая задача продолжает действовать.",
            TerraToolJson.Schema("""{"type":"object","properties":{"recipient":{"type":"string"},"expectedRevision":{"type":"integer","minimum":1},"superior":{"type":"string"},"division":{"type":"string"}},"required":["recipient","expectedRevision","superior"],"additionalProperties":false}"""), Mutates: true),
        new("transfer_vehicle", "Передать принадлежность машины другому своему штабу/отряду через её терминал. Действующие управляющие функций сохраняются; смена управляющего требует отдельного handover.",
            TerraToolJson.Schema("""{"type":"object","properties":{"vehicle":{"type":"string"},"expectedRevision":{"type":"integer","minimum":1},"commander":{"type":"string"}},"required":["vehicle","expectedRevision","commander"],"additionalProperties":false}"""), Mutates: true),
        new("request_resources", "Лейтенант просит общий резерв: что, сколько, для какой задачи и к какому сроку. В бою заявка доставляется штабу. Закреплённым резервом можно распоряжаться штатной stock-заявкой без одобрения.",
            TerraToolJson.Schema("""{"type":"object","properties":{"id":{"type":"string"},"warehouse":{"type":"string"},"item":{"type":"string"},"recipient":{"type":"string"},"quantity":{"type":"integer","minimum":1},"task":{"type":"string"},"neededByUs":{"type":"integer","minimum":0}},"required":["id","warehouse","item","recipient","quantity","task"],"additionalProperties":false}"""), Mutates: true),
        new("respond_request", "Штаб одобряет известную заявку полностью/частично, предлагает замену item/recipient или отказывает quantity=0 с reason. Склад отдельно проверяет остаток; одобрение не гарантирует выдачи. Две заявки на последний экземпляр не создают копию.",
            TerraToolJson.Schema("""{"type":"object","properties":{"requester":{"type":"string"},"id":{"type":"string"},"expectedRevision":{"type":"integer","minimum":1},"quantity":{"type":"integer","minimum":0},"reason":{"type":"string"},"item":{"type":"string"},"recipient":{"type":"string"}},"required":["requester","id","expectedRevision","quantity","reason"],"additionalProperties":false}"""), Mutates: true)
    ];

    sealed record ReserveChoice(string Item, int Quantity, long? ExpectedRevision = null);
    sealed record DetachmentArgs(string Actor, string? Prompt = null, string[]? Operators = null,
        string[]? Vehicles = null, ReserveChoice[]? Reserve = null, string? Name = null, string? Terminal = null, string? Id = null);
    sealed record MissionArgs(string Actor, string Instructions, string? Id = null);
    sealed record UnitArgs(string Vehicle);

    public object Invoke(TerraToolContext context, string name, JsonElement args)
    {
        try
        {
            var own = context.View.CommandOrganization;
            if (name == "unit")
            {
                string vehicle = TerraToolJson.Get<UnitArgs>(args).Vehicle;
                var equipment = context.View.OperatorEquipment.FirstOrDefault(e => e.Vehicle == vehicle);
                if (equipment == null) throw new ArgumentException("Нет доступной объявленной комплектации этой машины.");
                var known = context.Episode.CommandSituationOf(context.Actor, includeCurrent: false);
                return TerraToolJson.Success(new { equipment,
                    latest = TerraBriefing.Vehicles(known, context.View).FirstOrDefault(v => v.Source == vehicle)?.Card(),
                    reports = known.Reports.Where(r => r.Report.Source == vehicle),
                    travel = context.View.TravelProfiles.FirstOrDefault(p => p.Vehicle == vehicle),
                    control = context.View.Controls.Where(c => c.Vehicle == vehicle) });
            }
            if (name == "assign_control")
            {
                var order = TerraToolJson.Get<Handover>(args);
                if (context.Preparing && context.Preparation is { } prep)
                {
                    prep.AssignFunction(context.Actor, order);
                    return TerraToolJson.Success(applied: true);
                }
                context.Stage(new() { Handover = order });
                return TerraToolJson.Success(new { staged = true });
            }
            if (name is "send_message" or "stock_request" or "stock_query" or "permission_change")
            {
                if (name == "send_message" && context.Preparing && context.Preparation is { } preparation)
                {
                    var message = TerraToolJson.Get<MailSend>(args);
                    preparation.SendMessage(context.Actor, message.Address, message.Text);
                    return TerraToolJson.Success(new { recorded = true, preparation = true }, applied: true);
                }
                if (name == "stock_request")
                {
                    var order = TerraToolJson.Get<StockOrder>(args);
                    if (string.IsNullOrWhiteSpace(order.Id) || string.IsNullOrWhiteSpace(order.Warehouse) ||
                        string.IsNullOrWhiteSpace(order.Item) || string.IsNullOrWhiteSpace(order.Recipient) || order.Quantity <= 0)
                        throw new ArgumentException("Для склада нужны id, warehouse, item, recipient и положительное quantity.");
                }
                context.Stage(name switch
                {
                    "send_message" => new() { Send = TerraToolJson.Get<MailSend>(args) },
                    "stock_request" => new() { Stock = TerraToolJson.Get<StockOrder>(args) },
                    "stock_query" => new() { StockQuery = TerraToolJson.Get<StockQuery>(args) },
                    _ => new ActorAction { PermissionChange = TerraToolJson.Get<PermissionChange>(args) }
                });
                return TerraToolJson.Success(new { staged = true });
            }
            if (name == "roster") return TerraToolJson.Success(new
            {
                organization = own, context.View.Controls, context.View.Permissions, context.View.Brief, context.View.TravelProfiles,
                operators = context.Episode.Scenario.Actors.Where(a => own.Members.Any(m => m.Actor == a.Actor))
                    .Select(a => new { a.Actor, a.Role, a.Vehicle, a.Local, a.Human })
            });
            if (name == "resources")
            {
                var scenario = context.Preparation?.Scenario ?? context.Episode.Scenario;
                string side = scenario.Actors.Single(a => a.Actor == context.Actor).Side;
                if (context.Preparing) return TerraToolJson.Success(new
                {
                    stock = scenario.Stock.Where(i => scenario.Boards.Any(b => b.Address == i.Warehouse && b.Side == side)),
                    allocations = scenario.CommandReserves.Where(r => scenario.Actors.Any(a => a.Actor == r.Commander && a.Side == side)),
                    routes = scenario.SupplyRoutes.Where(r => scenario.Boards.Any(b => b.Address == r.Warehouse && b.Side == side)),
                    budget = scenario.Budget?.Side == side ? scenario.Budget : null,
                    preparationMessages = context.Preparation?.Messages(context.Actor)
                });
                return TerraToolJson.Success(new { context.View.Stock, own.Reserves, own.Requests });
            }
            if (name == "communications")
            {
                var scenario = context.Preparation?.Scenario ?? context.Episode.Scenario;
                string side = scenario.Actors.Single(a => a.Actor == context.Actor).Side;
                if (!context.Preparing)
                {
                    var known = context.Episode.CommandSituationOf(context.Actor, includeCurrent: false);
                    var linkEvents = context.DecisionWindow?.Reasons.Where(w => w.Kind is
                        "overflow" or "expired" or "interrupted" or "unconfirmed" or "periodic-data" or "freshness");
                    return TerraToolJson.Success(new
                    {
                        context.View.Addresses, context.View.Permissions,
                        local = context.Episode.CommunicationsOf(context.Actor),
                        streams = TerraBriefing.Vehicles(known, context.View).Select(v => v.Link()),
                        linkEvents = (linkEvents ?? []).GroupBy(w => (w.Kind, w.Source))
                            .Select(g => new { g.Key.Kind, g.Key.Source, count = g.Count(), lastUs = g.Last().TimeUs,
                                last = g.Last().Detail, position = g.Last().Position })
                    });
                }
                return TerraToolJson.Success(new { context.View.Addresses, context.View.Permissions,
                    terminals = scenario.Terminals.Where(t => t.Station is { } station
                        ? station.Side == side && station.Available && station.EnergyUj > 0
                        : scenario.Vehicles.Any(v => v.Vehicle == t.Vehicle && scenario.SideOf(v.Vehicle) == side)) });
            }
            if (name is "create_detachment" or "change_detachment" or "allocate")
            {
                if (name == "allocate" && !context.Preparing)
                {
                    var allocation = TerraToolJson.Get<DetachmentArgs>(args);
                    if (context.View.Brief.Role != ActorRole.Commander || allocation.Reserve == null)
                        throw new ArgumentException("Резерв закрепляет штаб; задайте actor и reserve.");
                    List<ActorAction> changes = [];
                    foreach (var reserve in allocation.Reserve)
                    {
                        var item = context.Episode.Scenario.Stock.SingleOrDefault(i => i.Id == reserve.Item &&
                            context.Episode.Scenario.Boards.Any(b => b.Address == i.Warehouse &&
                                b.Side == context.Episode.Scenario.Actors.Single(a => a.Actor == context.Actor).Side))
                            ?? throw new ArgumentException("Нет такого объявленного ресурса своей стороны.");
                        long revision = reserve.ExpectedRevision ?? own.Reserves.FirstOrDefault(r =>
                            r.Item == reserve.Item && r.Commander == allocation.Actor)?.Revision ?? 1;
                        changes.Add(new() { ReserveAllocationChange = new(
                            allocation.Id == null ? $"reserve/{allocation.Actor}/{item.Id}/{revision}/{context.View.NowUs}" : $"{allocation.Id}/{item.Id}",
                            item.Warehouse, item.Id, allocation.Actor, reserve.Quantity, revision) });
                    }
                    foreach (var action in changes) context.Stage(action);
                    return TerraToolJson.Success(new { staged = true, independentResults = true });
                }
                if (!context.Preparing || context.Preparation is not { } prep)
                    throw new InvalidOperationException("Состав черновика меняется до старта; в бою используйте reparent, transfer_vehicle и заявки.");
                var change = TerraToolJson.Get<DetachmentArgs>(args);
                if (name == "allocate" && (change.Reserve == null || change.Prompt != null || change.Operators != null ||
                        change.Vehicles != null || change.Name != null || change.Terminal != null))
                    throw new ArgumentException("allocate принимает только actor и reserve.");
                var list = prep.Detachments(context.Actor).ToList();
                int index = list.FindIndex(d => d.Leader.Actor == change.Actor);
                if (name == "create_detachment" && index >= 0 || name != "create_detachment" && index < 0)
                    throw new ArgumentException("Проверьте наличие и уникальное имя лейтенанта.");
                var headquarters = prep.Scenario.Actors.Single(a => a.Actor == context.Actor && a.Role == ActorRole.Commander);
                if (index < 0)
                {
                    if (string.IsNullOrWhiteSpace(change.Prompt)) throw new ArgumentException("Задайте личный prompt лейтенанту.");
                    list.Add(new(new(headquarters.Side, change.Actor, "", default, false, false, headquarters.MaxAgeUs, false)
                    {
                        Role = ActorRole.Leader, Superior = context.Actor, Division = change.Name ?? change.Actor,
                        InitialInfo = change.Prompt, Charter = change.Prompt, Program = TerraGame.LieutenantProgram(headquarters.Program),
                        ReceivePublicObjective = true, OpponentFileSha256 = headquarters.OpponentFileSha256
                    }, [], [], []));
                    index = list.Count - 1;
                }
                var prior = list[index];
                list[index] = prior with
                {
                    Leader = prior.Leader with { InitialInfo = change.Prompt ?? prior.Leader.InitialInfo,
                        Charter = change.Prompt ?? prior.Leader.Charter, Division = change.Name ?? prior.Leader.Division },
                    Operators = change.Operators ?? prior.Operators, Vehicles = change.Vehicles ?? prior.Vehicles,
                    Reserve = change.Reserve?.Select(r => new ReserveAllocation(r.Item, change.Actor, r.Quantity)).ToArray() ?? prior.Reserve,
                    Terminal = change.Terminal ?? prior.Terminal
                };
                prep.SetDetachments(context.Actor, [.. list]);
                return TerraToolJson.Success(new { revision = prep.Revision(context.Actor), detachment = list[index] }, applied: true);
            }
            if (name == "disband_detachment")
            {
                var change = TerraToolJson.Get<DetachmentArgs>(args);
                if (context.Preparing && context.Preparation is { } prep)
                {
                    var current = prep.Detachments(context.Actor);
                    if (!current.Any(d => d.Leader.Actor == change.Actor)) throw new ArgumentException("Нет такого своего отряда.");
                    prep.SetDetachments(context.Actor, [.. current.Where(d => d.Leader.Actor != change.Actor)]);
                    return TerraToolJson.Success(applied: true);
                }
                if (context.View.Brief.Role != ActorRole.Commander || !own.Members.Any(m => m.Actor == change.Actor && m.Superior == context.Actor))
                    throw new ArgumentException("Нет такого подчинённого лейтенанта.");
                foreach (var member in own.Members.Where(m => m.Superior == change.Actor))
                    context.Stage(new() { Reparent = new(member.Actor, member.Revision, context.Actor) });
                foreach (var v in own.Vehicles.Where(v => v.Commander == change.Actor))
                    context.Stage(new() { TransferVehicle = new(v.Vehicle, v.Revision, context.Actor) });
                foreach (var r in own.Reserves.Where(r => r.Commander == change.Actor))
                {
                    var item = context.Episode.Scenario.Stock.Single(i => i.Id == r.Item);
                    context.Stage(new() { ReserveAllocationChange = new($"disband/{change.Actor}/{r.Item}/{r.Revision}",
                        item.Warehouse, item.Id, change.Actor, 0, r.Revision) });
                }
                context.Stage(new() { CloseDetachment = new(change.Actor, own.Members.Single(m => m.Actor == change.Actor).Revision) });
                return TerraToolJson.Success(new { staged = true,
                    note = "Закрытие примется после фактической передачи всех ресурсов. Частичный результат и препятствие придут по связи; незавершённую передачу можно повторить. История сохраняется." });
            }
            if (name == "assign_mission")
            {
                var mission = TerraToolJson.Get<MissionArgs>(args);
                if (string.IsNullOrWhiteSpace(mission.Instructions)) throw new ArgumentException("Личное поручение не может быть пустым.");
                if (context.Preparing && context.Preparation is { } prep)
                {
                    prep.AssignMission(context.Actor, mission.Actor, mission.Instructions);
                    return TerraToolJson.Success(applied: true);
                }
                context.Stage(new() { Task = new(mission.Actor, mission.Id ?? $"mission/{context.View.NowUs}", mission.Instructions) });
                return TerraToolJson.Success(new { staged = true });
            }
            if (context.Preparing && context.Preparation is { } draft && name is "request_resources" or "respond_request")
            {
                if (name == "request_resources")
                {
                    var request = TerraToolJson.Get<ReinforcementRequest>(args);
                    if (context.View.Brief.Role != ActorRole.Leader || context.View.Brief.Superior is not { } commander ||
                        string.IsNullOrWhiteSpace(request.Id) || string.IsNullOrWhiteSpace(request.Task) || request.Quantity <= 0)
                        throw new ArgumentException("Задайте заявку лейтенанта своему штабу: id, количество и задачу.");
                    draft.SendMessage(context.Actor, commander, Scenario.Write(request), "resource-request");
                }
                else
                {
                    var decision = TerraToolJson.Get<ReinforcementDecision>(args);
                    if (context.View.Brief.Role != ActorRole.Commander || decision.Quantity < 0 || string.IsNullOrWhiteSpace(decision.Reason))
                        throw new ArgumentException("Для ответа штаба нужны количество и причина.");
                    draft.SendMessage(context.Actor, decision.Requester, Scenario.Write(decision), "resource-decision");
                }
                return TerraToolJson.Success(new { recorded = true, preparation = true,
                    next = "Согласованный начальный резерв закрепляет штаб через allocate. Переписка не создаёт ресурсов и не заменяет закрепление." }, applied: true);
            }
            if (context.Preparing) throw new InvalidOperationException("До старта используйте состав отряда и allocate; доставка заявок начинается в бою.");
            switch (name)
            {
                case "reparent": context.Stage(new() { Reparent = TerraToolJson.Get<CommandReparent>(args) }); break;
                case "transfer_vehicle": context.Stage(new() { TransferVehicle = TerraToolJson.Get<CommandVehicleTransfer>(args) }); break;
                case "request_resources": context.Stage(new() { ReserveRequest = TerraToolJson.Get<ReinforcementRequest>(args) }); break;
                case "respond_request": context.Stage(new() { ReserveDecision = TerraToolJson.Get<ReinforcementDecision>(args) }); break;
                default: throw new ArgumentException("Неизвестный инструмент организации.");
            }
            return TerraToolJson.Success(new { staged = true });
        }
        catch (Exception ex) when (ex is ArgumentException or JsonException or InvalidOperationException or InvalidDataException)
        {
            return TerraToolJson.Error("organization_request", "parameters", ex.Message,
                "Уточните состав и редакцию в roster/resources/communications, затем исправьте вызов.", "help(" + name + ")");
        }
    }
}
