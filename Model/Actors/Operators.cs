namespace Nrtk;

// One fixed operator per vehicle. The camera samples automatically.
public sealed partial record ActorProfile(string Side, string Actor, string Vehicle, Point Destination,
    bool CanDrive, bool CanUsePayload, long MaxAgeUs, bool Local);

public sealed partial record Request(FunctionKind Function, Point Target);
public sealed record Decision(Request? Request, string Reason);

public static class Operators
{
    public static void Validate(ActorProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.Side) || string.IsNullOrWhiteSpace(profile.Actor) ||
            string.IsNullOrWhiteSpace(profile.Vehicle))
            throw new ArgumentException("Нужны сторона, оператор и назначенная машина.");
        if (!double.IsFinite(profile.Destination.X) || !double.IsFinite(profile.Destination.Y) ||
            profile.MaxAgeUs <= 0)
            throw new ArgumentException("Нужны конечные координаты цели и положительный срок актуальности данных.");
    }

    public static Decision Decide(ActorProfile profile, ActorView view)
    {
        var decision = Choose(profile, view);
        return decision.Request is { } order && view.Self?.Control.For(order.Function).Active == false
            ? new(null, "Управление приостановлено")
            : decision;
    }

    private static Decision Choose(ActorProfile profile, ActorView view)
    {
        bool Fresh(long sampleUs, long? receivedUs) =>
            sampleUs <= receivedUs && receivedUs <= view.NowUs && view.NowUs - sampleUs < profile.MaxAgeUs;

        if (view.Actor != profile.Actor || view.Self is not { } self || self.Vehicle != profile.Vehicle)
            return new(null, "Нет телеметрии назначенной машины");
        if (!Fresh(self.SampleUs, view.SelfReceivedUs))
            return new(null, "Нужна свежая телеметрия");

        if (!self.NavigationAvailable) return new(null, "Нет текущей оценки положения");
        Decision? payload = FieldEffects.Decide(profile, view);

        // Near the waypoint, an accepted drive continues while the operator uses the payload.
        double remaining = self.Pose.Position.DistanceTo(profile.Destination);
        bool drive = self.Flight == null && profile.CanDrive && self.Drive && remaining > 1;
        if (payload == null && (!drive || remaining <= 5) && profile.CanUsePayload && self.Payload && self.Charges > 0 &&
            view.Contact is { } contact && contact.Source == profile.Vehicle &&
            Fresh(contact.SampleUs, view.ContactReceivedUs))
            payload = new(new Request(FunctionKind.Payload, contact.Estimate) { TargetZ = contact.AltitudeM }, "Воздействие по свежей отметке");

        if (Flight.Decide(profile, view, payload) is { } flight) return flight;
        if (payload != null) return payload;
        if (drive)
            return new(new(FunctionKind.Drive, profile.Destination), "Движение к цели");
        if (!profile.CanUsePayload)
            return new(null, "Нет права на воздействие");
        if (!self.HasPayload)
            return new(null, "Нагрузка не установлена");
        if (self.Charges <= 0)
            return new(null, "Заряды закончились");
        if (!self.Payload)
            return new(null, "Нагрузка недоступна");
        return new(null, "Нет свежей отметки");
    }

    // Called with the receiver's assignment at arrival, before checking equipment and spending resources.
    public static string? Rejection(ActorProfile profile, Command command, long nowUs)
    {
        if (command.Actor != profile.Actor)
            return "Команда от другого оператора";
        if (command.Vehicle != profile.Vehicle)
            return "Команда для другой машины";
        if (nowUs < command.IssuedUs || nowUs >= command.ExpiresUs)
            return "Команда вне срока действия";
        if (command.Flight != null && command.Function != FunctionKind.Drive)
            return "Задание полёта требует команды приводу";
        if (command.Remote != null && command.Function != FunctionKind.Controller)
            return "Для выносного узла нужна команда контроллеру";
        return command.Function switch
        {
            FunctionKind.Drive when profile.CanDrive => null,
            FunctionKind.Payload when profile.CanUsePayload => null,
            FunctionKind.Controller when profile.CanManageNodes && command.Remote != null => null,
            _ => "Нет права управлять функцией"
        };
    }
}
