namespace Nrtk;

static class CatalogChecks
{
    public static void Run()
    {
        string json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", "catalog.json"));
        var catalog = Scenario.Read<Catalog>(json);
        var original = catalog.Get("Гранит", 1);
        var draft = original with { Version = 3, Design = original.Design.Move("camera", "hull", "spare", default) };
        var published = catalog.Publish(draft);
        draft.Design.Parts[0] = draft.Design.Get("camera");
        var reopened = Scenario.Read<Catalog>(Scenario.Write(published));
        Check.That(reopened.Get("Гранит", 1).Design.Get("camera").Mount == "front" &&
            reopened.Get("Гранит", 3).Design.Root.Id == "hull" &&
            reopened.Get("Гранит", 3).Design.Get("camera").Mount == "spare",
            "Publishing and editing a draft must not change any saved version.");
        var missing = System.Text.Json.Nodes.JsonNode.Parse(json)!;
        missing["Builds"]![0]!.AsObject().Remove("Design");
        try
        {
            Scenario.Read<Catalog>(missing.ToJsonString());
            throw new InvalidOperationException("A missing installation must not silently receive standard equipment.");
        }
        catch (System.Text.Json.JsonException) { }
        try
        {
            reopened.Publish(original with { Version = 4, Design = null! });
            throw new InvalidOperationException("A null design cannot be published.");
        }
        catch (InvalidDataException) { }
        try { reopened.Publish(original); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException("Publishing over an existing version must fail.");
    }
}
