namespace Nrtk;

// An empty vehicle name means that this actor has no primary machine.
public sealed partial record ActorProfile(string Side, string Actor, string Vehicle, Point Destination,
    bool CanDrive, bool CanUsePayload, long MaxAgeUs, bool Local);

public sealed partial record Request(FunctionKind Function, Point Target);
public sealed record Briefing(string Address, string Text, string? Scope = null);
public sealed partial record ActorProfile { public Briefing? Briefing { get; init; } }
public sealed record Decision(Request? Request, string Reason, Briefing? Briefing = null);

public static class Operators
{
    public static void Validate(ActorProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.Side) || string.IsNullOrWhiteSpace(profile.Actor) ||
            profile.Vehicle == null || (profile.Local || profile.Vehicle.Length > 0) && string.IsNullOrWhiteSpace(profile.Vehicle))
            throw new ArgumentException("Укажите сторону и имя актора. Бортовому актору нужна машина.");
        if (!double.IsFinite(profile.Destination.X) || !double.IsFinite(profile.Destination.Y) ||
            profile.MaxAgeUs <= 0)
            throw new ArgumentException("Нужны конечные координаты цели и положительный срок актуальности данных.");
    }

    public static Decision Decide(ActorProfile profile, ActorView view, bool workOnly = false) =>
        Decide(profile, view, workOnly, null);

    internal static Decision Decide(ActorProfile profile, ActorView view, bool workOnly, Request? device,
        GroundOrder? groundOrder = null, (string? Part, long SentUs)? previous = null)
    {
        var decision = Choose(profile, view, workOnly, device, groundOrder, previous);
        if (view.NowUs == 0 && profile.Actor == view.Actor && profile.Briefing is { } note &&
            view.Addresses.Any(a => a.Address == note.Address && a.CanSend))
            decision = decision with { Briefing = note };
        return decision;
    }

    private static Decision Choose(ActorProfile profile, ActorView view, bool workOnly, Request? device,
        GroundOrder? groundOrder, (string? Part, long SentUs)? previous)
    {
        bool Fresh(long sampleUs, long? receivedUs) =>
            sampleUs <= receivedUs && receivedUs <= view.NowUs && view.NowUs - sampleUs < profile.MaxAgeUs;

        if (view.Actor != profile.Actor || view.Self is not { } self || self.Vehicle != profile.Vehicle)
            return new(null, "Нет телеметрии назначенной машины");
        if (!Fresh(self.SampleUs, view.SelfReceivedUs))
            return new(null, "Нужна свежая телеметрия");

        if (device?.Sensor is { } sensor)
        {
            if (!self.Devices.Any(d => d.Function == FunctionKind.Camera && d.Part == sensor.Part))
                return new(null, "Нет сведений об указанном датчике");
            return new(device, $"{(sensor.Enabled ? "Включить" : "Выключить")} датчик «{sensor.Part}»");
        }

        if (device?.Mechanical is { } operation)
        {
            var part = self.Mechanisms.FirstOrDefault(m => m.Part == operation.PartId);
            if (part == null) return new(null, "Нет сведений об указанном механизме или креплении");
            return operation.Action switch
            {
                MechanicalAction.Move when part.Joint is { } joint =>
                    operation.Target < joint.Min || operation.Target > joint.Max
                        ? new(null, "Положение за пределами хода")
                        : new(device, FormattableString.Invariant(
                            $"Переместить «{part.Part}» до {operation.Target} {(joint.Axis == JointAxis.Yaw ? "рад" : "м")}")),
                MechanicalAction.Place when part.CanPlace => new(device, $"Установить «{part.Part}» лебёдкой"),
                MechanicalAction.Release when part.Releasable => new(device, $"Освободить «{part.Part}»"),
                MechanicalAction.Cancel when part.Active != null => new(device, $"Отменить операцию с «{part.Part}»"),
                _ => new(null, $"Нет такой операции для «{part.Part}»")
            };
        }

        if (device?.Function == FunctionKind.Payload)
        {
            if (!profile.CanUsePayload) return new(null, "Нет поручения или назначения на нагрузку");
            if (!self.NavigationAvailable) return new(null, "Нет текущей оценки положения");
            // Only a single-use instruction supplies a point. A drop has no remote destination.
            bool drop = device.TargetZ == null;
            var mode = drop ? DeliveryMode.Drop : DeliveryMode.SingleUse;
            if (self.Devices.Where(d => d.Function == FunctionKind.Payload && d.Part == device.Part &&
                (device.Load == null || d.Load == device.Load) && d.Use?.Mode == mode).ToArray() is not [var selected])
                return new(null, "Уточните устройство, нагрузку и способ применения");
            if (selected.Problem != null) return new(null, selected.Problem);
            if (selected.Charges <= 0 || !self.Payload) return new(null, "Нагрузка недоступна");
            if (selected.BusyUntilUs > view.NowUs) return new(null, "Нагрузка занята");
            return new(device with { Load = selected.Load, Target = drop ? self.Pose.Position : device.Target },
                $"{(drop ? "Сбросить груз" : "Применить одноразовый носитель")} · {selected.Part} / {selected.Load}");
        }

        // Only an explicit route can restart a switched-off drive. Changing
        // direction matters even when the previous waypoint is still in force.
        if (groundOrder is GroundOrder.Stop or GroundOrder.Off or GroundOrder.Reverse ||
            groundOrder == GroundOrder.Go && self.Ground is GroundOrder.Off or GroundOrder.Reverse)
        {
            if (self.Ground == null) return new(null, "Нет наземного привода");
            if (!profile.CanDrive) return new(null, "Нет назначения на движение");
            if (groundOrder is GroundOrder.Stop or GroundOrder.Off)
                return new(new Request(FunctionKind.Drive, default) { Ground = groundOrder },
                    groundOrder == GroundOrder.Stop ? "Остановить движение" : "Выключить привод");
            if (!self.NavigationAvailable) return new(null, "Нет текущей оценки положения");
            if (!self.Drive && self.Ground != GroundOrder.Off) return new(null, "Привод недоступен");
            if (self.Guidance == profile.Destination && self.Ground == groundOrder)
                return new(null, "Маршрут уже принят");
            if (self.Ground == GroundOrder.Stop && self.Pose.Position.DistanceTo(profile.Destination) <= 1)
                return new(null, "Машина у цели");
            return new(new Request(FunctionKind.Drive, profile.Destination) { Ground = groundOrder },
                groundOrder == GroundOrder.Reverse ? "Задний ход к цели" : "Передний ход к цели");
        }

        // Temporary radio silence alone is not evidence of a broken node.
        if (profile.Local && profile.CanManageNodes &&
            self.Nodes.Any(n => n.Selected && (!n.Connected || n.State == TerminalState.Destroyed)) &&
            !self.Nodes.Any(n => n.RemainingUs > 0))
        {
            var spare = self.Nodes.FirstOrDefault(n => !n.Selected && n.Connected && n.State != TerminalState.Destroyed)
                ?? self.Nodes.FirstOrDefault(n => n.Stowed && n.State != TerminalState.Destroyed);
            if (spare != null)
                return new(new Request(FunctionKind.Controller, default) { Remote = new(spare.Part, spare.Stowed) },
                    spare.Stowed ? "Развернуть запасной узел" : "Переключить выносной узел");
        }

        if (!self.NavigationAvailable) return new(null, "Нет текущей оценки положения");
        // A work instruction does not send the machine to a default waypoint while its tool is busy.
        bool hasTool = self.Devices.Any(d => d.WorkReachM > 0);
        bool work = workOnly || profile.CanUsePayload && profile.FieldTarget != null && hasTool;
        bool ground = !work && self.Flight == null && profile.CanDrive && self.Drive;
        if (ground && self.Guidance is { } old && old != profile.Destination)
            return new(new(FunctionKind.Drive, profile.Destination), "Изменение маршрута");

        Decision? payload = profile.CanUsePayload ? FieldEffects.Decide(profile, view) : null;

        // Near the waypoint, an accepted drive continues while the operator uses the payload.
        double remaining = self.Pose.Position.DistanceTo(profile.Destination);
        bool drive = ground && remaining > 1;
        if (payload == null && !work && (!drive || remaining <= 5) && profile.CanUsePayload && self.Payload && self.Charges > 0 &&
            view.Contact is { Environmental: false } contact && contact.Source == profile.Vehicle &&
            Fresh(contact.SampleUs, view.ContactReceivedUs))
            payload = new(new Request(FunctionKind.Payload, contact.Estimate) { TargetZ = contact.AltitudeM }, "Воздействие по свежей отметке");

        bool Ready(DeviceStatus part)
        {
            bool available = part.BusyUntilUs <= view.NowUs;
            if (profile.FieldTarget != null || previous is not { } sent || sent.Part != null && sent.Part != part.Part)
                return available;

            // SentUs is the frozen input time. The action only leaves at the end of the decision.
            long elapsed = view.NowUs - sent.SentUs;
            if (self.LastResult is not { } result || result.Part != part.Part || result.AtUs <= sent.SentUs ||
                result.AtUs - sent.SentUs < view.DecisionIntervalUs)
                return available && elapsed >= profile.MaxAgeUs;

            // Space decisions by the observed recovery. The controller still checks actual arrival.
            return result.Accepted ? elapsed >= part.BusyUntilUs - result.AtUs : available;
        }

        // A configured point identifies a conditional load only when it is the sole
        // declared option. Running out of another load cannot grant that choice.
        if (payload?.Request is { } request && (work || hasTool ||
            profile.FieldTarget == null && self.Devices.Any(d => d.Use != null) ||
            self.Devices.Count(d => d.Function == FunctionKind.Payload) > 1))
        {
            var selected = self.Devices.FirstOrDefault(d => d.Function == FunctionKind.Payload &&
                d.Use == null && (d.WorkReachM > 0) == work &&
                d.Charges > 0 && d.Problem == null && Ready(d));
            if (selected != null)
                payload = payload with { Request = request with { Part = selected.Part, Load = selected.Load } };
            else if (work) payload = new(null, "Нет доступного инструмента");
            else if (self.Devices.Any(d => d.Use != null && d.Charges > 0))
                payload = new(null, "Для сброса или расхода носителя нужно отдельное указание");
            else payload = new(null, "Нет свободной нагрузки для воздействия");
        }

        if (Flight.Decide(profile, view, payload) is { } flight && flight.Request?.Function != FunctionKind.Payload)
            return flight;
        // Waiting on the sole implicit device must not turn an action into a new drive command.
        if (payload?.Request is { Part: null } && profile.FieldTarget == null &&
            self.Devices.Any(d => d.Function == FunctionKind.Payload && !Ready(d)))
            return new(null, "Ожидание готовности нагрузки");
        if (payload?.Request != null) return payload;
        if (drive)
            return self.Guidance == profile.Destination ? new(null, "Маршрут уже принят") :
                new(new(FunctionKind.Drive, profile.Destination), "Движение к цели");
        if (payload != null) return payload;
        if (!profile.CanUsePayload)
            return new(null, "Воздействие не поручено");
        if (!self.HasPayload)
            return new(null, "Нагрузка не установлена");
        if (self.Charges <= 0)
            return new(null, "Заряды закончились");
        if (!self.Payload)
            return new(null, "Нагрузка недоступна");
        return new(null, "Нет свежей отметки");
    }

    // Compact profiles expose only the initial operator flags. In an episode the
    // controller checks the actual assignment, then calls the same command validation.
    public static string? Rejection(ActorProfile profile, Command command, long nowUs)
    {
        if (command.Actor != profile.Actor)
            return "Команда от другого оператора";
        if (command.Vehicle != profile.Vehicle)
            return "Команда для другой машины";
        if (CommandError(command, nowUs) is { } error) return error;
        return command.Function switch
        {
            FunctionKind.Drive when profile.CanDrive => null,
            FunctionKind.Payload when profile.CanUsePayload => null,
            FunctionKind.Controller when profile.CanManageNodes => null,
            _ => "Нет права управлять функцией"
        };
    }

    internal static string? CommandError(Command command, long nowUs)
    {
        if (nowUs < command.IssuedUs || nowUs >= command.ExpiresUs)
            return "Команда вне срока действия";
        if ((command.Part != null || command.Load != null) && command.Function != FunctionKind.Payload)
            return "Выбор нагрузки требует команды устройству";
        if (command.Ground is { } ground && (command.Function != FunctionKind.Drive ||
            !Enum.IsDefined(ground) || command.Flight != null || command.TargetZ != null))
            return "Недопустимая команда наземного движения";
        if (command.Flight != null && command.Function != FunctionKind.Drive)
            return "Задание полёта требует команды приводу";
        if ((command.Remote != null) != (command.Function == FunctionKind.Controller))
            return "Для выносного узла нужна команда контроллеру";
        if ((command.Sensor != null) != (command.Function == FunctionKind.Camera) ||
            command.Sensor is { } sensor && (string.IsNullOrWhiteSpace(sensor.Part) || command.TargetZ != null))
            return "Укажите датчик и его режим";
        if ((command.Mechanical != null) != (command.Function == FunctionKind.Mechanics) ||
            command.Mechanical is { } operation && (string.IsNullOrWhiteSpace(operation.PartId) ||
                !Enum.IsDefined(operation.Action) || !double.IsFinite(operation.Target) || command.TargetZ != null))
            return "Укажите механизм и допустимую операцию";
        return null;
    }
}
