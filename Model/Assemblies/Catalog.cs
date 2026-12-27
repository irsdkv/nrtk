namespace Nrtk;

public sealed partial record Catalog
{
    // The draft and the published version must not share mutable profile arrays.
    private static Build Copy(Build build) => Scenario.Read<Build>(Scenario.Write(build));

    public Build Get(string id, int version)
    {
        var matches = Builds.Where(b => b.Id == id && b.Version == version).ToArray();
        if (matches.Length != 1)
            throw new InvalidDataException($"Нужна ровно одна версия {version} сборки «{id}».");
        return Copy(matches[0]);
    }

    public Catalog Publish(Build build)
    {
        if (Format != 2) throw new InvalidDataException("Неизвестная версия каталога.");
        if (Builds.Any(b => b.Id == build.Id && b.Version == build.Version))
            throw new ArgumentException($"Версия {build.Version} сборки «{build.Id}» уже существует.");
        build.Validate();
        return this with { Builds = [.. Builds, Copy(build)] };
    }
}
