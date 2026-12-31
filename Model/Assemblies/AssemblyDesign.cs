using System.Text.Json.Serialization;

namespace Nrtk;

public enum PartKind { Platform, Controller, Drive, Camera, Payload, Radio, Battery, Generator, Converter, Joint, Winch, Cargo, Module }
public enum Service { Mount, Power, Data, Control }
public enum PortDirection { In, Out, Both }
public enum JointAxis { Yaw, Lift, Winch, Slide }

public sealed record JointProfile(JointAxis Axis, double Min, double Max, double Rate, double Watts);

// Local axes are metres with Z up. Positive yaw turns +X toward +Y.
[method: JsonConstructor]
public readonly record struct Transform3(double X, double Y, double Z, double Yaw = 0)
{
    public Transform3 Then(Transform3 local)
    {
        var (s, c) = Math.SinCos(Yaw);
        return new(X + c * local.X - s * local.Y, Y + s * local.X + c * local.Y,
            Z + local.Z, Yaw + local.Yaw);
    }

    internal bool Finite() => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z) && double.IsFinite(Yaw);
}

public sealed record Port(string Id, string Mode, Service[] Services, PortDirection Direction, Transform3 At,
    int Slots = 1, double MaxKg = 0, double MaxSizeM = 0, double Watts = 0, double BytesPerSecond = 0,
    double MaxYaw = 0, bool Releasable = true);

public sealed partial record PartProfile(string Name, PartKind Kind, double MassKg, double LengthM,
    double WidthM, double HeightM, Port[] Ports, FunctionKind[] Functions, string Skin = "#608494",
    string Maintenance = "", string Control = "", int Version = 1, double TowJoulesPerMeter = 0,
    JointProfile? Joint = null);

// Local is relative to the parent's mount. For an authored loose root, XY and yaw
// use the start frame and Z is the centre height above terrain at its own XY.
// Loose roots in a running assembly or save use world coordinates.
// (Vehicle, Id) identifies the assembly slot as a part moves. A stock exchange
// keeps this slot and changes the physical serial returned by Episode.PartState.
public sealed record Part(string Id, PartProfile Profile, string? Parent, string? Mount,
    Transform3 Local, bool Cargo = false, double Offset = 0);

public sealed record Connection(string From, string FromPort, string To, string ToPort, Service Service,
    bool BreakOnDetach = true, string? Line = null, double Efficiency = 1);

public sealed record AssemblyRuntime(string Vehicle, AssemblyDesign Design)
{
    public AssemblyDesign Design { get; set; } = Design;

    public static AssemblyRuntime Create(string vehicle, Build build) =>
        new(vehicle, Scenario.Read<AssemblyDesign>(Scenario.Write(build.Design)));
}

public sealed partial record AssemblyDesign(Part[] Parts, Connection[] Connections, string[] Included,
    double ReferenceKg, double CapacityKg)
{
    [JsonIgnore]
    public Part Root => Parts.FirstOrDefault(p => p.Profile.Kind == PartKind.Platform)
        ?? throw new ArgumentException("Нет платформы.");

    public Part Get(string id)
    {
        foreach (var part in Parts) if (part.Id == id) return part;
        throw new ArgumentException($"Нет части «{id}».");
    }

    public Port PortOf(string id, string port)
    {
        foreach (var p in Get(id).Profile.Ports) if (p.Id == port) return p;
        throw new ArgumentException($"Нет точки «{port}» у части «{id}».");
    }

    public IEnumerable<Part> Providers(FunctionKind function) =>
        Parts.Where(p => p.Profile.Functions.Contains(function));

    public Part? Owner(FunctionKind function)
    {
        foreach (var part in Parts) if (part.Profile.Functions.Contains(function)) return part;
        return null;
    }

    private IEnumerable<Part> Branch(string id)
    {
        var part = Get(id);
        for (int depth = 0; depth < Parts.Length; depth++)
        {
            yield return part;
            if (part.Parent is null) yield break;
            part = Get(part.Parent);
        }
        throw new ArgumentException($"Цикл размещения части «{id}».");
    }

    private Transform3 MountOffset(string id, string port)
    {
        var parent = Get(id);
        var joint = parent.Profile.Joint?.Axis switch
        {
            JointAxis.Yaw => new Transform3(0, 0, 0, parent.Offset),
            JointAxis.Lift => new Transform3(0, 0, parent.Offset),
            JointAxis.Slide => new Transform3(0, parent.Offset, 0),
            JointAxis.Winch => new Transform3(0, 0, -parent.Offset),
            _ => default
        };
        return joint.Then(PortOf(id, port).At);
    }

    public Transform3 MountPose(string id, string port) => PoseOf(id).Then(MountOffset(id, port));

    public Transform3 PoseOf(string id)
    {
        var pose = new Transform3();
        foreach (var part in Branch(id))
        {
            pose = part.Local.Then(pose);
            if (part.Parent != null) pose = MountOffset(part.Parent, part.Mount!).Then(pose);
        }
        return pose;
    }

    private bool IsTow(Part p) => p.Parent != null && PortOf(p.Parent, p.Mount!).Mode == "tow";
    public bool Towed(string id)
    {
        var part = Get(id);
        for (int depth = 0; depth < Parts.Length; depth++)
        {
            if (IsTow(part)) return true;
            if (part.Parent == null) return false;
            part = Get(part.Parent);
        }
        throw new ArgumentException($"Цикл размещения части «{id}».");
    }

    public bool OnBoard(string id)
    {
        var part = Get(id);
        for (int depth = 0; depth < Parts.Length; depth++)
        {
            if (part.Parent == null) return part.Id == Root.Id && !Towed(id);
            part = Get(part.Parent);
        }
        throw new ArgumentException($"Цикл размещения части «{id}».");
    }

    public bool InCargo(string id)
    {
        var part = Get(id);
        for (int depth = 0; depth < Parts.Length; depth++)
        {
            if (part.Cargo) return true;
            if (part.Parent == null) return false;
            part = Get(part.Parent);
        }
        throw new ArgumentException($"Цикл размещения части «{id}».");
    }
    public bool Installed(string id) => OnBoard(id) && !InCargo(id);

    // A tether can keep an off-board sensor connected. Cargo never grants a function.
    internal bool SensorPosition(string id) => !InCargo(id) && !Towed(id);

    // Internal supplies are rebuilt from active trips, never cloned into a build or a save.
    [JsonIgnore] internal double StockKg { get; init; }
    [JsonIgnore]
    public double LoadKg => StockKg + Parts.Where(p => !Included.Contains(p.Id) && OnBoard(p.Id)).Sum(p => p.Profile.MassKg);

    public double MassKg(string id) => id == Root.Id
        ? ReferenceKg + LoadKg
        : Parts.Where(p => Branch(p.Id).Any(a => a.Id == id)).Sum(p => p.Profile.MassKg);

    public bool Linked(string from, string to, Service service, Func<string, bool>? operational = null)
    {
        var pending = new Queue<string>();
        var seen = new HashSet<string>();
        pending.Enqueue(from);
        while (pending.TryDequeue(out var id))
        {
            if (!seen.Add(id) || operational?.Invoke(id) == false) continue;
            if (id == to) return true;
            foreach (var edge in Connections)
                if (edge.From == id && edge.Service == service) pending.Enqueue(edge.To);
        }
        return false;
    }

    public AssemblyDesign Cut(Connection connection) => this with
    {
        Connections = Connections.Where(c => c != connection &&
            (connection.Line == null || c.Line != connection.Line)).ToArray()
    };

    public AssemblyDesign Move(string id, string? parent, string? mount, Transform3 local, bool cargo = false)
    {
        var original = Get(id);
        var moved = original with { Parent = parent, Mount = mount, Local = local, Cargo = cargo };
        var result = this with { Parts = Parts.Select(p => p.Id == id ? moved : p).ToArray() };
        if (original.Parent is string old && (old != parent || original.Mount != mount))
        {
            if (Included.Contains(id) || !PortOf(old, original.Mount!).Releasable)
                throw new ArgumentException($"Для снятия «{id}» требуется другая опорная комплектация или разъёмное крепление.");
            var subtree = Parts.Where(p => Branch(p.Id).Any(a => a.Id == id)).Select(p => p.Id).ToHashSet();
            foreach (var c in Connections)
            {
                if (subtree.Contains(c.From) == subtree.Contains(c.To)) continue;
                bool usesMount = c.From == old && c.FromPort == original.Mount ||
                    c.To == old && c.ToPort == original.Mount ||
                    c.From == id && PortOf(id, c.FromPort).Services.Contains(Service.Mount) ||
                    c.To == id && PortOf(id, c.ToPort).Services.Contains(Service.Mount);
                if (usesMount || old != parent && c.BreakOnDetach) result = result.Cut(c);
            }
        }
        result.Validate(launch: false);
        return result;
    }
}
