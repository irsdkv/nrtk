namespace Nrtk;

// Go is the original waypoint command. Stop cancels the route but keeps
// the drive enabled. Off cancels it and releases the power allocation.
public enum GroundOrder { Go, Reverse, Stop, Off }

public sealed partial record Request { public GroundOrder? Ground { get; init; } }
public sealed partial record Command { public GroundOrder? Ground { get; init; } }
public sealed partial record Telemetry { public GroundOrder? Ground { get; init; } }
public sealed partial record Machine { public GroundOrder? Ground { get; init; } }

internal sealed partial class BattleUnit
{
    public GroundOrder? Ground;
    public bool DriveEnabled => Ground != GroundOrder.Off;

    // Authority and the controller are checked on delivery. A controller can
    // discard its route even when the motor has temporarily lost power.
    public ActionResult AdmitGround(Command command, PowerPlan power, long nowUs)
    {
        if (Ground == null) return new(command.Id, false, "Нет наземного привода", nowUs);
        var order = command.Ground ?? GroundOrder.Go;
        if (!DriveEnabled && order != GroundOrder.Off)
        {
            power = Allocate(driving: true);
            if (Unavailable(FunctionKind.Controller, power) != null)
                return new(command.Id, false, "Не хватает питания контроллеру", nowUs);
        }
        bool move = order is GroundOrder.Go or GroundOrder.Reverse;
        if (move && DeviceProblem(FunctionKind.Drive, power) != null)
            return new(command.Id, false, "Привод недоступен", nowUs);

        Target = move && command.Target != Pose.Position ? command.Target : null;
        Ground = move && Target == null ? GroundOrder.Stop : order;
        string result = Ground switch
        {
            GroundOrder.Off => "Привод выключен",
            GroundOrder.Stop => "Движение остановлено",
            GroundOrder.Reverse => "Задний ход принят",
            _ => "Движение принято"
        };
        return new(command.Id, true, result, nowUs);
    }
}
