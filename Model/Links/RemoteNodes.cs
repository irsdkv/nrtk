using System.Collections.Immutable;

namespace Nrtk;

internal sealed record RemoteJob(long CommandId, RemoteCommand Order, long RemainingUs);
internal sealed record RemoteState(string? Selected, RemoteJob? Job);

internal sealed partial class Terminals
{
    private readonly HashSet<string> working = [];

    private static string Controller(BattleUnit u) => u.Design.Owner(FunctionKind.Controller)!.Id;

    private static bool Wired(BattleUnit u, string part)
    {
        string controller = Controller(u);
        return u.Design.Connections.Any(c => c.Service == Service.Data && c.Line != null &&
            (c.From == part && c.To == controller || c.To == part && c.From == controller)) &&
            u.Design.Connections.Any(c => c.Service == Service.Power && c.To == part);
    }

    private static bool Connected(BattleUnit u, string part) =>
        u.Design.Get(part).Parent == null && Wired(u, part);

    // Research inspection and radio goals concern the local two-way function.
    // A peer or a usable external route is not required for a working radio.
    public string? RadioProblem(BattleUnit u)
    {
        string vehicle = u.Actor.Vehicle;
        if (kits[vehicle].Selected is not { } part) return "Не выбран выносной узел";
        string controller = Controller(u);
        if (!bound.TryGetValue((vehicle, controller), out string? bus) || State(bus) != TerminalState.Ready)
            return "Контроллер недоступен";
        string remote = bound[(vehicle, part)];
        if (State(remote) != TerminalState.Ready) return $"Недоступен выносной узел «{part}»";
        if (!profiles[remote].Relay) return "На выносном узле отключена ретрансляция";
        bool Data(string from, string to) => u.Design.Connections.Any(c => c.Service == Service.Data &&
            c.Line != null && c.From == from && c.To == to);
        if (!Data(part, controller)) return "Нет канала данных для команд";
        if (!Data(controller, part)) return "Нет канала данных для телеметрии";

        // The two transmitters work on successive hops. Probe each separately,
        // without reserving power or charging a transmitter already in use.
        bool Powered(string id, string other)
        {
            if (sending.Contains(id)) return true;
            var watts = new Dictionary<string, double>(u.TerminalWatts);
            if (sending.Contains(other))
            {
                var previous = profiles[other];
                Adjust(watts, previous.Part, -previous.TransmitWatts);
            }
            var node = profiles[id];
            Adjust(watts, node.Part, node.TransmitWatts);
            var power = u.Equipment.Plan(u.Transmitting, true, u.Mechanics.Requests, watts);
            return watts.Keys.All(power.HasPower) && power.Supplied(controller) && (!u.Transmitting || power.Radio);
        }
        return Powered(bus, remote) && Powered(remote, bus) ? null : "Не хватает мощности передатчику";
    }

    public ImmutableArray<RemoteStatus> Inspect(string vehicle)
    {
        if (!kits.TryGetValue(vehicle, out var state)) return [];
        var u = carriers[vehicle];
        return [.. u.Build.RemoteNodes!.Parts.Select(part =>
        {
            return new RemoteStatus(part, u.Design.Get(part).Cargo, state.Selected == part,
                Connected(u, part), State(bound[(vehicle, part)]), state.Job?.Order.Part == part ? state.Job.RemainingUs : 0);
        })];
    }

    private bool Ready(BattleUnit u, string part)
    {
        var plan = u.Allocate();
        return u.Unavailable(FunctionKind.Controller, plan) == null && u.Equipment.HasSupply(part, plan);
    }

    // Admission by authority, identity and lifetime belongs to the common command receiver.
    public ActionResult Request(Command command, long nowUs)
    {
        ActionResult Reject(string reason) => new(command.Id, false, reason, nowUs);
        if (command.Function != FunctionKind.Controller || command.Remote is not { } order ||
            !kits.TryGetValue(command.Vehicle, out var state))
            return Reject("Нет комплекта выносных узлов или задания контроллеру.");
        var u = carriers[command.Vehicle];
        var kit = u.Build.RemoteNodes!;
        if (state.Job != null) return Reject("Контроллер занят операцией с выносным узлом.");
        if (!kit.Parts.Contains(order.Part)) return Reject("Нет такого узла в комплекте.");
        if (state.Selected == order.Part) return Reject("Узел уже выбран.");
        if (order.Deploy != u.Design.Get(order.Part).Cargo)
            return Reject(order.Deploy ? "Узел уже размещён." : "Сперва разместите узел.");
        if (!Wired(u, order.Part) || !Ready(u, order.Part))
            return Reject("Недоступен контроллер, узел, провод или питание.");
        if (order.Deploy && !Placement(u, order.Part, out _))
            return Reject("Нет места для размещения под креплением.");

        SetWorking(u, true);
        if (!Granted(u, u.Allocate()) || !Ready(u, order.Part))
        {
            SetWorking(u, false);
            return Reject("Недостаточно мощности для операции с узлом.");
        }
        long duration = order.Deploy ? kit.DeployUs : kit.SwitchUs;
        kits[command.Vehicle] = state with { Job = new(command.Id, order, duration) };
        return new(command.Id, true, order.Deploy ? $"Начато размещение {order.Part}." :
            $"Начато переключение на {order.Part}.", nowUs);
    }

    // Keep the previous selection until successful completion. An outage pauses
    // the job without debiting power; a destroyed component cannot resume.
    private void SetWorking(BattleUnit u, bool active)
    {
        if (active ? working.Add(u.Actor.Vehicle) : working.Remove(u.Actor.Vehicle))
            Adjust(u.TerminalWatts, Controller(u), (active ? 1 : -1) * u.Build.RemoteNodes!.WorkWatts);
    }

    public void Refresh(long nowUs)
    {
        foreach (var (vehicle, state) in kits)
        {
            if (state.Job is not { } job) continue;
            var u = carriers[vehicle];
            string part = job.Order.Part;
            if (u.Payload.Destroyed(u.Design.Root.Id) || u.Payload.Destroyed(Controller(u)) ||
                u.Payload.Destroyed(part) || !Wired(u, part))
            {
                SetWorking(u, false);
                kits[vehicle] = state with { Job = null };
                journal.Add(nowUs, "terminal.failed", vehicle, $"Операция с {part} прервана", job.CommandId);
            }
            else SetWorking(u, Ready(u, part));
        }
    }

    private bool Working(BattleUnit u) => working.Contains(u.Actor.Vehicle) && u.Power.HasPower(Controller(u));

    // A stowed module is lowered vertically from its actual mount at completion.
    // Recheck the full stroke because another body may have moved in the meantime.
    private bool Placement(BattleUnit u, string id, out Transform3 destination)
    {
        var part = u.Design.Get(id);
        var world = u.World(id);
        var body = Obstacle.From(world, part.Profile);
        destination = default;
        if (!terrain.HasSupport(body.Center) || !Contacts.OnGround(u, terrain)) return false;
        double lift = terrain.HeightAt(body.Center) - body.Bottom(terrain);
        destination = world with { Z = world.Z + lift };
        var blockers = u.Design.Parts.Where(p => p.Id != id)
            .Select(p => Obstacle.From(u.World(p.Id), p.Profile)).Concat(others(u)).ToArray();
        return lift <= 0 && terrain.Sweep(body, body.Center, 0, lift, blockers) == 1 &&
            terrain.CanStand(Obstacle.From(destination, part.Profile), blockers);
    }

    private void AdvanceJob(BattleUnit u, RemoteState state, long elapsedUs, long nowUs)
    {
        var job = state.Job!;
        string vehicle = u.Actor.Vehicle;
        if (elapsedUs < job.RemainingUs)
        {
            kits[vehicle] = state with { Job = job with { RemainingUs = job.RemainingUs - elapsedUs } };
            return;
        }

        SetWorking(u, false);
        string id = job.Order.Part;
        if (job.Order.Deploy)
        {
            if (!Placement(u, id, out var world))
            {
                kits[vehicle] = state with { Job = null };
                journal.Add(nowUs, "terminal.failed", vehicle, $"Размещению {id} мешает препятствие", job.CommandId);
                return;
            }
            u.Assembly.Design = u.Design.Move(id, null, null, world);
        }
        kits[vehicle] = new(id, null);
        journal.Add(nowUs, "terminal.selected", vehicle, job.Order.Deploy
            ? $"Размещён и выбран {id}" : $"Выбран {id}", job.CommandId);
    }

    public TerminalSnapshot Capture() => new(new(stock), new(kits));

    public void Restore(TerminalSnapshot state)
    {
        if (stock.Count != state.StationUj.Count || kits.Count != state.Kits.Count)
            throw new InvalidDataException("Изменён состав терминалов или комплектов.");
        foreach (var (id, energy) in state.StationUj)
        {
            if (!stock.TryGetValue(id, out var capacity) || energy < 0 || energy > capacity)
                throw new InvalidDataException($"Проверьте запас терминала «{id}».");
            stock[id] = energy;
        }
        foreach (var (vehicle, saved) in state.Kits)
        {
            if (!kits.ContainsKey(vehicle) || saved == null)
                throw new InvalidDataException($"Неизвестный комплект «{vehicle}».");
            var u = carriers[vehicle];
            var kit = u.Build.RemoteNodes!;
            if (saved.Selected is string id && (!kit.Parts.Contains(id) || u.Design.Get(id).Parent != null) ||
                kit.Parts.Any(p => u.Design.Get(p).Parent != null && (!u.Design.Get(p).Cargo ||
                    u.Build.Design.Get(p).Parent != u.Design.Get(p).Parent)) ||
                saved.Job is { } job && (job.CommandId <= 0 || job.RemainingUs <= 0 ||
                    job.RemainingUs > (job.Order.Deploy ? kit.DeployUs : kit.SwitchUs) ||
                    !kit.Parts.Contains(job.Order.Part) || job.Order.Part == saved.Selected ||
                    job.Order.Deploy != u.Design.Get(job.Order.Part).Cargo || !Wired(u, job.Order.Part)))
                throw new InvalidDataException($"Неверное состояние комплекта «{vehicle}».");
            kits[vehicle] = saved;
            if (saved.Job is { } pending) SetWorking(u, Ready(u, pending.Order.Part));
        }
    }
}
