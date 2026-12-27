using System.Collections;
using System.Collections.Immutable;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Nrtk;

public sealed record Entry(long TimeUs, int Order, string Kind, string Source,
    string Detail, long? CommandId, string? Audience, ActorView? Input = null, Command? Request = null);

public sealed partial class Journal : IDisposable
{
    // Each full page is immutable. Only the tail, the last visited page and
    // small indexes by recipient stay in memory during a long episode.
    internal const int Capacity = 1024;
    private sealed record Page(long Offset, int Bytes, byte[] Digest, Dictionary<string, int> Audience);
    private sealed class Batch
    {
        public readonly List<Entry> All = [];
        public readonly Dictionary<string, List<Entry>> Visible = [];

        public void Add(Entry e)
        {
            All.Add(e);
            if (e.Audience is not { } actor) return;
            if (!Visible.TryGetValue(actor, out var list)) Visible.Add(actor, list = []);
            list.Add(e);
        }
    }

    private readonly List<Page> pages = [];
    private readonly Dictionary<string, Timeline> recipients = [];
    private readonly Dictionary<string, ImmutableList<InboxItem>> mail = [];
    private readonly Dictionary<string, ImmutableList<InboxItem>> prefixes = [];
    private Batch tail = new();
    private int cachedIndex = -1;
    private Batch? cached;
    private FileStream? storage;

    public IReadOnlyList<Entry> Entries { get; }
    public Journal() => Entries = new Timeline(this, null);
    public IReadOnlyList<Entry> For(string actor) => recipients.TryGetValue(actor, out var line) ? line : [];
    public void Dispose() => storage?.Dispose();

    private sealed class Timeline(Journal log, string? actor) : IReadOnlyList<Entry>
    {
        private readonly List<int> ends = [];
        private readonly List<int> pageNumbers = [];
        private int Archived => ends.Count == 0 ? 0 : ends[^1];
        public int Count => actor == null ? log.pages.Count * Capacity + log.tail.All.Count :
            Archived + (log.tail.Visible.GetValueOrDefault(actor)?.Count ?? 0);

        public void Index(int page, int count)
        {
            ends.Add(Archived + count);
            pageNumbers.Add(page);
        }

        public Entry this[int i]
        {
            get
            {
                if ((uint)i >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(i));
                if (actor == null) return log.Read(i / Capacity).All[i % Capacity];

                int page = ends.BinarySearch(i + 1);
                if (page < 0) page = ~page;
                var batch = page == ends.Count ? log.tail : log.Read(pageNumbers[page]);
                var entry = batch.Visible[actor][page == 0 ? i : i - ends[page - 1]];
                // Hidden events must not leave gaps in the participant's timeline.
                return entry with
                {
                    Order = i + 1,
                    CommandId = entry.CommandId is long id ? Message.Number(id) : null,
                    Request = entry.Request is { } c ? c with { Id = Message.Number(c.Id) } : null
                };
            }
        }

        public IEnumerator<Entry> GetEnumerator()
        {
            for (int i = 0; i < Count; i++) yield return this[i];
        }
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public void Add(long timeUs, string kind, string source, string detail,
        long? commandId = null, string? audience = null, ActorView? input = null, Command? request = null)
    {
        if (timeUs < 0 || tail.All.Count > 0 && tail.All[^1].TimeUs > timeUs)
            throw new ArgumentOutOfRangeException(nameof(timeUs));
        Append(new Entry(timeUs, Entries.Count + 1, kind, source, detail, commandId, audience, input, request));
    }

    private void Append(Entry entry)
    {
        if (tail.All.Count == Capacity)
        {
            var bytes = Pack(tail);
            Store(bytes, tail.Visible.ToDictionary(p => p.Key, p => p.Value.Count));
            tail = new();
        }
        if (entry.Audience is { } actor) Recipient(actor);
        if (entry.Input is { } view) mail[view.Actor] = view.Inbox;
        tail.Add(entry);
    }

    private Timeline Recipient(string actor)
    {
        if (!recipients.TryGetValue(actor, out var line)) recipients[actor] = line = new(this, actor);
        return line;
    }

    private static FileStream ScratchFile()
    {
        string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096,
            OperatingSystem.IsWindows() ? FileOptions.DeleteOnClose : FileOptions.None);
        // Unix keeps the open inode alive without a directory entry. Process exit
        // then releases it even if the managed Dispose path never ran.
        if (!OperatingSystem.IsWindows())
        {
            try { File.Delete(path); }
            catch { file.Dispose(); throw; }
        }
        return file;
    }

    private void Store(byte[] bytes, Dictionary<string, int> counts)
    {
        storage ??= ScratchFile();
        long offset = storage.Seek(0, SeekOrigin.End);
        storage.Write(bytes);
        foreach (var (actor, count) in counts) Recipient(actor).Index(pages.Count, count);
        pages.Add(new(offset, bytes.Length, SHA256.HashData(bytes), counts));
    }

    private byte[] Bytes(Page page)
    {
        storage!.Position = page.Offset;
        var bytes = new byte[page.Bytes];
        storage.ReadExactly(bytes);
        if (!SHA256.HashData(bytes).AsSpan().SequenceEqual(page.Digest))
            throw new InvalidDataException("Повреждён блок журнала.");
        return bytes;
    }

    private Batch Read(int index)
    {
        if (index == pages.Count) return tail;
        if (index != cachedIndex)
        {
            cached = Unpack(Bytes(pages[index]));
            cachedIndex = index;
        }
        return cached!;
    }

    // All references to an earlier view are local to this page. The append-only
    // inbox is shared across pages: time and a prefix length pin exactly what
    // the program knew, even when more mail arrived in that same model instant.
    private sealed record Row(Entry Event, string? Actor = null, long At = 0, int Inbox = 0,
        Measurements? Reading = null);

    // A fresh sample must not also write the actor's whole profile, tasks and grants.
    private sealed record Measurements(Telemetry? Self, long? SelfReceivedUs, Contact? Contact,
        long? ContactReceivedUs, ImmutableList<Observation> Observations, ImmutableArray<PeerTelemetry> Peers,
        ImmutableArray<ReceivedSlice> Streams)
    {
        public ActorView Apply(ActorView view) => view with
        {
            Self = Self, SelfReceivedUs = SelfReceivedUs, Contact = Contact, ContactReceivedUs = ContactReceivedUs,
            Observations = Observations, Peers = Peers, Streams = Streams
        };
    }

    private static byte[] Pack(Batch batch)
    {
        var previous = new Dictionary<string, ActorView>();
        Row Freeze(Entry entry)
        {
            if (entry.Input is not { } view) return new(entry);
            var stripped = view with { Inbox = [], NowUs = 0 };
            var prior = previous.GetValueOrDefault(view.Actor);
            previous[view.Actor] = stripped;
            Measurements? reading = null;
            if (prior != null && prior != stripped)
                reading = new(view.Self, view.SelfReceivedUs, view.Contact, view.ContactReceivedUs,
                    view.Observations, view.Peers, view.Streams);
            if (prior == null || reading != null && reading.Apply(prior) != stripped)
                return new(entry with { Input = stripped }, view.Actor, view.NowUs, view.Inbox.Count);
            return new(entry with { Input = null }, view.Actor, view.NowUs, view.Inbox.Count, reading);
        }
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
            JsonSerializer.Serialize(gzip, batch.All.Select(Freeze));
        return buffer.ToArray();
    }

    private Batch Unpack(byte[] bytes)
    {
        using var gzip = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
        var previous = new Dictionary<string, ActorView>();
        var batch = new Batch();
        foreach (var row in JsonSerializer.Deserialize<Row[]>(gzip)!)
        {
            var e = row.Event;
            if (row.Actor is { } actor)
            {
                var view = e.Input ?? previous[actor];
                if (row.Reading != null) view = row.Reading.Apply(view);
                previous[actor] = view;
                var prefix = prefixes.GetValueOrDefault(actor, ImmutableList<InboxItem>.Empty);
                if (prefix.Count > row.Inbox || row.Inbox - prefix.Count > Capacity)
                    prefix = mail[actor].GetRange(0, row.Inbox);
                while (prefix.Count < row.Inbox) prefix = prefix.Add(mail[actor][prefix.Count]);
                prefixes[actor] = prefix;
                e = e with { Input = view with { Inbox = prefix, NowUs = row.At } };
            }
            batch.Add(e);
        }
        return batch;
    }

    internal void Restore(Entry[] history, long nowUs)
    {
        long previous = 0;
        foreach (var entry in history)
        {
            if (entry.Order != Entries.Count + 1 || entry.TimeUs < previous || entry.TimeUs > nowUs)
                throw new InvalidDataException("Нарушен порядок сохранённой истории.");
            previous = entry.TimeUs;
            Append(entry);
        }
    }
}
