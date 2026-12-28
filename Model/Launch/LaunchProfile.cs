using System.Text.Json.Serialization;

namespace Nrtk;

public enum LaunchAction { None, Vertical, Runway, Guide, Release, Cancel }

public sealed record StartRun(double Watts, double Acceleration, double Deceleration, double Limit)
{
    internal void Validate()
    {
        double[] values = [Watts, Acceleration, Deceleration, Limit];
        if (values.Any(v => !double.IsFinite(v) || v <= 0))
            throw new InvalidDataException("Проверьте мощность, ускорение, торможение и предел скорости старта.");
    }

    internal (double Draw, double Acceleration) Drive(double speed, double available)
    {
        double request = speed < Limit ? Watts : speed == Limit
            ? Watts * Deceleration / (Acceleration + Deceleration) : 0;
        double draw = Math.Min(request, available);
        double fraction = draw / Watts;
        double acceleration = speed == Limit && draw == request ? 0 :
            fraction * Acceleration - (1 - fraction) * Deceleration;
        return (draw, speed == 0 ? Math.Max(0, acceleration) : acceleration);
    }
}

public sealed record LaunchProfile(bool Vertical = false, StartRun? Runway = null,
    bool Guide = false, bool Release = false)
{
    public void Validate(Build build)
    {
        if (build.Flight is not { } flight || !Vertical && Runway == null && !Guide && !Release ||
            Vertical && !flight.Supports(AirMode.Hover) || Runway != null && !flight.Supports(AirMode.Wing))
            throw new InvalidDataException("Способы старта несовместимы с воздушными режимами сборки.");
        Runway?.Validate();
    }
}

// The rail belongs to the carrier and draws from its propulsion circuit.
// The aircraft keeps its own power system, radio, controller and identity.
public sealed record LaunchMount(string Carrier, Transform3 Offset, double MaxMassKg, double MaxSizeM,
    StartRun? Guide = null, double LengthM = 0, int Priority = 0, string? Cradle = null);

public sealed partial record PartProfile
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool LaunchCradle { get; init; }
}

public sealed partial record AssemblyDesign
{
    // Each fixed release module supports one aircraft on its own free socket.
    public IEnumerable<LaunchMount> AirMounts(string carrier)
    {
        foreach (var part in Parts)
        {
            if (part.Profile is not { Kind: PartKind.Module, LaunchCradle: true, Power.DemandWatts: > 0 } ||
                !Installed(part.Id) || Branch(part.Id).Any(p => p.Profile.Joint != null)) continue;
            var sockets = part.Profile.Ports.Where(p => p.Services.Contains(Service.Mount) &&
                p.Direction != PortDirection.In && p.Releasable).ToArray();
            if (sockets.Length != 1 || Parts.Any(p => p.Parent == part.Id && p.Mount == sockets[0].Id)) continue;
            var socket = sockets[0];
            yield return new(carrier, MountPose(part.Id, socket.Id), socket.MaxKg, socket.MaxSizeM, Cradle: part.Id);
        }
    }
}

public sealed partial record Build
{
    public LaunchProfile? Launch { get; init; }
}

public sealed partial record Placement
{
    public LaunchMount? Mount { get; init; }
}

internal static partial class Launches
{
    public static string? Check(Build build, FlightOrder order)
    {
        if (build.Flight?.Supports(order.Mode) != true || !double.IsFinite(order.Speed + order.Climb) ||
            order.Speed < 0 || build.Launch is not { } profile) return "Проверьте режим и профиль старта";
        return order.Launch switch
        {
            LaunchAction.Vertical when profile.Vertical && order.Mode == AirMode.Hover && order.Climb > 0 => null,
            LaunchAction.Runway when profile.Runway != null && order.Mode == AirMode.Wing && order.Climb > 0 => null,
            LaunchAction.Guide when profile.Guide => null,
            LaunchAction.Release when profile.Release => null,
            LaunchAction.Cancel => null,
            _ => "Способ старта или запрос подъёма недопустим"
        };
    }
}
