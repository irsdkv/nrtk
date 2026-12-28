using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Nrtk;

public sealed partial record Scenario
{
    internal static JsonSerializerOptions SaveOptions => Options;
}

public sealed partial class Episode
{
    // Compact, deterministic in-memory form for short model comparisons.
    // The application streams a self-contained archive instead.
    public string Snapshot()
    {
        var saved = Capture();
        using var buffer = new MemoryStream();
        journal.Write(buffer);
        return Scenario.Write(saved with { History = buffer.ToArray() });
    }

    public static Episode Resume(string json)
    {
        SavedBattle saved;
        try { saved = Scenario.Read<SavedBattle>(json); }
        catch (JsonException error) { throw IncompatibleSave(error); }
        using var data = new MemoryStream(saved.History ?? throw new InvalidDataException("Нет журнала боя."));
        return OpenBattle(saved, log => log.Read(data, data.Length, saved.NowUs));
    }

    public void Save(string path)
    {
        var saved = Capture();
        string temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
                {
                    Write(archive, "state.json", CompressionLevel.Fastest,
                        stream => JsonSerializer.Serialize(stream, saved, Scenario.SaveOptions));
                    Write(archive, "history", CompressionLevel.NoCompression, journal.Write);
                }
                file.Flush(flushToDisk: true);
            }
            // Exercise actual load, including controller state and pending work.
            // No program is run and the prior slot is untouched on any failure.
            using (LoadSave(temp)) { }
            File.Move(temp, path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static Episode LoadSave(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        SavedBattle? saved = null;
        try
        {
            Read(archive, "state.json", (stream, _) =>
                saved = JsonSerializer.Deserialize<SavedBattle>(stream, Scenario.SaveOptions));
        }
        catch (JsonException error) { throw IncompatibleSave(error); }
        if (saved == null || saved.History != null)
            throw new InvalidDataException("Проверьте состояние сохранённого боя.");
        return OpenBattle(saved, log => Read(archive, "history",
            (stream, size) => log.Read(stream, size, saved.NowUs)));
    }

    private static InvalidDataException IncompatibleSave(JsonException error) =>
        new("Сохранение повреждено или несовместимо. Нужен формат 6. Откройте прежний бой в создавшей его версии приложения.", error);

    private static Episode OpenBattle(SavedBattle saved, Action<Journal> read)
    {
        var history = new Journal();
        var battle = RestoreBattle(saved, history);
        try
        {
            foreach (var view in saved.Knowledge) history.Bind(view);
            read(history);
            return battle;
        }
        catch
        {
            battle.Dispose();
            throw;
        }
    }

    private static void Write(ZipArchive archive, string name, CompressionLevel compression, Action<Stream> emit)
    {
        var entry = archive.CreateEntry(name, compression);
        using var hash = SHA256.Create();
        using (var stream = new CryptoStream(entry.Open(), hash, CryptoStreamMode.Write)) emit(stream);
        entry.Comment = Convert.ToHexString(hash.Hash!);
    }

    private static void Read(ZipArchive archive, string name, Action<Stream, long> consume)
    {
        var entry = archive.GetEntry(name) ?? throw new InvalidDataException("Неполное сохранение боя.");
        using var hash = SHA256.Create();
        using var stream = new CryptoStream(entry.Open(), hash, CryptoStreamMode.Read);
        consume(stream, entry.Length);
        if (stream.ReadByte() != -1 || entry.Comment != Convert.ToHexString(hash.Hash!))
            throw new InvalidDataException("Повреждено сохранение боя.");
    }
}

public sealed partial class Journal
{
    private sealed record DirectoryIndex(Page[] Pages, JournalIndex Events);

    internal void Bind(ActorView view) => mail[view.Actor] = view.Inbox;

    internal void Write(Stream output)
    {
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        var index = JsonSerializer.SerializeToUtf8Bytes(new DirectoryIndex([.. pages], Index));
        writer.Write(index.Length);
        writer.Write(index);
        foreach (var page in pages) writer.Write(Bytes(page));
        writer.Write(Pack(tail));
    }

    internal void Read(Stream source, long length, long nowUs)
    {
        using var reader = new BinaryReader(source, Encoding.UTF8, leaveOpen: true);
        int size = reader.ReadInt32();
        long remaining = length - sizeof(int) - size;
        if (size <= 0 || remaining <= 0)
            throw new InvalidDataException("Неверный размер указателя журнала.");
        var index = reader.ReadBytes(size);
        var directory = JsonSerializer.Deserialize<DirectoryIndex>(index);
        if (directory?.Pages == null || directory.Events == null)
            throw new InvalidDataException("Нет указателя событий журнала.");
        Index = directory.Events;
        foreach (var page in directory.Pages)
        {
            if (page.Bytes <= 0 || page.Bytes >= remaining || page.Offset != (storage?.Length ?? 0) ||
                page.Audience.Any(kv => kv.Value <= 0) || page.Audience.Values.Sum() > Capacity)
                throw new InvalidDataException("Неверный указатель блока журнала.");
            var data = reader.ReadBytes(page.Bytes);
            if (!SHA256.HashData(data).AsSpan().SequenceEqual(page.Digest))
                throw new InvalidDataException("Повреждён блок журнала.");
            Store(data, page.Audience);
            remaining -= page.Bytes;
        }
        tail = Unpack(reader.ReadBytes(checked((int)remaining)));
        foreach (var actor in tail.Visible.Keys) Recipient(actor);
        if (tail.All.Count is 0 or > Capacity || Entries[0] is not { Kind: "start", TimeUs: 0 } ||
            Index.Counts.Values.Sum(v => (long)v) != Entries.Count ||
            Index.Highlights().Any(h => h.Order <= 0 || h.Order > Entries.Count || h.TimeUs < 0 || h.TimeUs > nowUs) ||
            tail.All[^1].TimeUs > nowUs || tail.All[^1].Order != Entries.Count)
            throw new InvalidDataException("Нарушен порядок сохранённой истории.");
    }
}
