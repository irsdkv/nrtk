using System.IO.Compression;

namespace Nrtk;

static class ArchiveChecks
{
    public static void Run()
    {
        string Read(string file) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scenario", file));
        string root = Directory.CreateTempSubdirectory().FullName;
        string path = Path.Combine(root, "battle.nrtk");
        try
        {
            using var battle = Episode.Load(Read("catalog.json"), Read("communications.json"));
            battle.Advance(45);
            Check.That(battle.Events.Count > Journal.Capacity, "Exercise a sealed history page and the live tail.");
            battle.Save(path);
            using var branch = Episode.LoadSave(path);
            var early = branch.EventsFor("Кадр").Single(e => e.Input?.NowUs == 4_000_000);
            var delayed = branch.EventsFor("Эхо").Single(e => e.Input?.NowUs == 4_000_000);
            Check.That(early.Input!.Inbox.Count == 1 && delayed.Input!.Inbox.Count == 0 &&
                branch.View("Эхо").Inbox.Count == 1 && battle.Snapshot() == branch.Snapshot(),
                "The same transmission reached actors at different times. Restore each actual input.");

            // A complete but invalid candidate must fail verification before replacing the old slot.
            var goal = battle.Scenario.Goals[0];
            battle.Scenario.Goals[0] = goal with { RadiusM = -1 };
            try
            {
                battle.Save(path);
                throw new Exception("Invalid state must not replace a good checkpoint.");
            }
            catch (InvalidDataException) { }
            finally { battle.Scenario.Goals[0] = goal; }
            Check.That(Directory.GetFiles(root).Length == 1, "Discard the failed temporary archive.");
            using var original = Episode.LoadSave(path);
            branch.SetReceiveMail("Кадр", false);
            branch.RunToEnd();
            branch.Save(path);
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Update)) zip.GetEntry("history")!.Comment = "";
            try
            {
                using var damaged = Episode.LoadSave(path);
                throw new Exception("Reject a damaged journal.");
            }
            catch (InvalidDataException) { }

            File.Delete(path);
            original.RunToEnd();
            battle.RunToEnd();
            Check.That(original.Snapshot() == battle.Snapshot() && branch.Snapshot() != battle.Snapshot(),
                "An overwritten or deleted slot must not mix branches or lose prior evidence.");
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
