namespace Nrtk;

public sealed partial record AssemblyDesign
{
    public void Validate(bool launch = true)
    {
        if (Parts.Any(p => p is null || string.IsNullOrWhiteSpace(p.Id) || p.Profile is null)
            || Parts.Select(p => p.Id).Distinct().Count() != Parts.Length)
            throw new ArgumentException("Нужны части с разными непустыми идентификаторами и профилями.");
        if (Parts.Count(p => p.Profile.Kind == PartKind.Platform) != 1 || Root.Parent != null)
            throw new ArgumentException("Укажите одну корневую платформу без родителя.");
        if (Root.Local is not { X: 0, Y: 0, Yaw: 0 })
            throw new ArgumentException("Координаты X, Y и поворот платформы задаёт сценарий. В сборке они должны быть нулевыми.");
        if (!Positive(ReferenceKg) || !double.IsFinite(CapacityKg) || CapacityKg < 0)
            throw new ArgumentException("Проверьте опорную массу и допустимую нагрузку платформы.");

        foreach (var part in Parts) CheckProfile(part);
        foreach (var part in Parts)
        {
            if (!PoseOf(part.Id).Finite()) throw new ArgumentException($"Проверьте размещение «{part.Id}».");
            if (part.Parent == null)
            {
                if (part.Cargo || part.Mount != null)
                    throw new ArgumentException($"У свободной части «{part.Id}» не должно быть крепления или признака груза.");
                continue;
            }
            var port = PortOf(part.Parent, part.Mount!);
            if (!port.Services.Contains(Service.Mount) || port.Direction == PortDirection.In ||
                !part.Profile.Ports.Any(p => p.Services.Contains(Service.Mount) &&
                    p.Direction != PortDirection.Out && p.Mode == port.Mode))
                throw new ArgumentException($"«{part.Id}» и крепление «{part.Parent}/{part.Mount}» несовместимы.");
            if (IsTow(part) && (part.Parent != Root.Id || !Positive(part.Profile.TowJoulesPerMeter)))
                throw new ArgumentException($"Для буксировки «{part.Id}» нужны сцепка платформы и сопротивление движению.");
            if (Math.Abs(Math.IEEERemainder(part.Local.Yaw, Math.Tau)) > port.MaxYaw)
                throw new ArgumentException($"Недопустимый угол «{part.Id}» на креплении «{port.Id}».");
        }

        foreach (var group in Parts.Where(p => p.Parent != null).GroupBy(p => (p.Parent, p.Mount)))
            CheckMount(group.Key.Parent!, group.Key.Mount!, group.ToArray());

        if (Included.Distinct().Count() != Included.Length || Included.Any(id => !Installed(id)) ||
            launch && (!Included.Contains(Root.Id) ||
                Math.Abs(Included.Sum(id => Get(id).Profile.MassKg) - ReferenceKg) > ReferenceKg * 1e-12))
            throw new ArgumentException("Опорная масса должна соответствовать перечисленным постоянным частям с платформой.");
        if (LoadKg > CapacityKg * (1 + 1e-12))
            throw new ArgumentException("Превышена допустимая нагрузка всей платформы.");

        CheckConnections();
        if (launch && Parts.SelectMany(p => p.Profile.Functions).GroupBy(f => f)
            .Any(g => g.Key is not (FunctionKind.Camera or FunctionKind.Payload) && g.Count() > 1))
            throw new ArgumentException("Разрешён один контроллер, один движитель и одна основная радиостанция.");
    }

    private static bool Positive(double n) => double.IsFinite(n) && n > 0;

    public static bool Supports(PartKind kind, FunctionKind function) => kind switch
    {
        PartKind.Module or PartKind.Platform => function != FunctionKind.Mechanics,
        PartKind.Controller => function == FunctionKind.Controller,
        PartKind.Drive => function == FunctionKind.Drive,
        PartKind.Camera => function == FunctionKind.Camera,
        PartKind.Payload => function == FunctionKind.Payload,
        PartKind.Radio => function == FunctionKind.Radio,
        _ => false
    };

    internal static void CheckProfile(Part part)
    {
        var p = part.Profile;
        p.Suppression?.Validate(p);
        if (p.Version <= 0 || string.IsNullOrWhiteSpace(p.Name) || !Enum.IsDefined(p.Kind) ||
            !Positive(p.MassKg) || !Positive(p.LengthM) || !Positive(p.WidthM) || !Positive(p.HeightM) ||
            !double.IsFinite(p.TowJoulesPerMeter) || p.TowJoulesPerMeter < 0)
            throw new ArgumentException($"Проверьте имя, версию, массу, сопротивление и размеры «{part.Id}».");
        if (p.Functions.Any(f => !Enum.IsDefined(f) || !Supports(p.Kind, f)) ||
            p.Functions.Distinct().Count() != p.Functions.Length)
            throw new ArgumentException($"Недопустимые или повторные функции «{part.Id}».");

        if (!double.IsFinite(part.Offset) || (p.Joint is { } j
            ? !Enum.IsDefined(j.Axis) || !double.IsFinite(j.Min) || !double.IsFinite(j.Max) ||
                j.Min > 0 || j.Max < 0 || j.Min >= j.Max || part.Offset < j.Min || part.Offset > j.Max ||
                !Positive(j.Rate) || !Positive(j.Watts) || (j.Axis == JointAxis.Winch
                    ? p.Kind != PartKind.Winch || j.Min != 0 : p.Kind != PartKind.Joint)
            : part.Offset != 0))
            throw new ArgumentException($"Проверьте ход, скорость, положение и мощность привода «{part.Id}».");

        if (p.Ports.Any(x => x == null) || p.Ports.Select(x => x.Id).Distinct().Count() != p.Ports.Length)
            throw new ArgumentException($"Проверьте список и уникальность точек «{part.Id}».");
        foreach (var port in p.Ports)
        {
            if (string.IsNullOrWhiteSpace(port.Id) || string.IsNullOrWhiteSpace(port.Mode) ||
                port.Slots <= 0 || !port.At.Finite() || !Enum.IsDefined(port.Direction) ||
                port.Services.Length == 0 || port.Services.Any(s => !Enum.IsDefined(s)) ||
                port.Services.Distinct().Count() != port.Services.Length ||
                port.Services.Contains(Service.Mount) && port.Direction != PortDirection.In &&
                    (!Positive(port.MaxKg) || !Positive(port.MaxSizeM) || !double.IsFinite(port.MaxYaw) || port.MaxYaw < 0) ||
                port.Services.Contains(Service.Power) && (!Positive(port.Watts) || port.Watts > 1e6) ||
                port.Services.Contains(Service.Data) && !Positive(port.BytesPerSecond))
                throw new ArgumentException($"Проверьте режим, услуги и пределы точки «{part.Id}/{port.Id}».");
        }
    }

    private void CheckMount(string parent, string mount, Part[] children)
    {
        var port = PortOf(parent, mount);
        if (children.Length > port.Slots) throw new ArgumentException($"Крепление «{parent}/{mount}» занято.");
        if (children.Sum(p => MassKg(p.Id)) > port.MaxKg * (1 + 1e-12))
            throw new ArgumentException($"Превышена нагрузка на крепление «{parent}/{mount}».");

        // Project each supported box into the socket's own frame, including nested parts.
        var origin = MountPose(parent, mount);
        var (s, c) = Math.SinCos(origin.Yaw);
        foreach (var part in Parts.Where(p => Branch(p.Id).Any(a => a.Parent == parent && a.Mount == mount)))
        {
            var pose = PoseOf(part.Id);
            var (sin, cos) = Math.SinCos(pose.Yaw - origin.Yaw);
            double x = pose.X - origin.X, y = pose.Y - origin.Y, bound = port.MaxSizeM + 1e-6;
            var shape = part.Profile;
            if (2 * Math.Abs(c * x + s * y) + Math.Abs(cos) * shape.LengthM + Math.Abs(sin) * shape.WidthM > bound ||
                2 * Math.Abs(c * y - s * x) + Math.Abs(sin) * shape.LengthM + Math.Abs(cos) * shape.WidthM > bound ||
                2 * Math.Abs(pose.Z - origin.Z) + shape.HeightM > bound)
                throw new ArgumentException($"«{part.Id}» выходит за габарит крепления «{parent}/{mount}».");
        }
    }

    private void CheckConnections()
    {
        var used = new Dictionary<(string, string, Service), int>();
        var pairs = new HashSet<(string, string, string, string, Service)>();
        foreach (var c in Connections)
        {
            if (c == null || c.Service == Service.Mount || c.From == c.To ||
                c.Line != null && string.IsNullOrWhiteSpace(c.Line) ||
                !double.IsFinite(c.Efficiency) || c.Efficiency is < 0.01 or > 1 ||
                !pairs.Add((c.From, c.FromPort, c.To, c.ToPort, c.Service)))
                throw new ArgumentException("Проверьте участников, услугу, линию и КПД соединения.");
            var source = PortOf(c.From, c.FromPort);
            var sink = PortOf(c.To, c.ToPort);
            if (source.Direction == PortDirection.In || sink.Direction == PortDirection.Out ||
                source.Mode != sink.Mode || !source.Services.Contains(c.Service) || !sink.Services.Contains(c.Service))
                throw new ArgumentException($"Несовместимое соединение «{c.From}/{c.FromPort} → {c.To}/{c.ToPort}».");
            CheckEnd(c.From, source, c.To, c.Service);
            CheckEnd(c.To, sink, c.From, c.Service);
        }

        void CheckEnd(string id, Port port, string peer, Service service)
        {
            var key = (id, port.Id, service);
            if ((used[key] = used.GetValueOrDefault(key) + 1) > port.Slots)
                throw new ArgumentException($"Достигнут предел подключений «{id}/{port.Id}».");
            if (port.Services.Contains(Service.Mount) &&
                !(Get(peer).Parent == id && Get(peer).Mount == port.Id || Get(id).Parent == peer &&
                    PortOf(peer, Get(id).Mount!).Mode == port.Mode))
                throw new ArgumentException($"Составная точка «{id}/{port.Id}» требует общего крепления с «{peer}».");
        }
    }
}
