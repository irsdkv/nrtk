using System.Text.Json;

namespace Nrtk;

// Bound the exact JSON tool-result text, while preserving full journal data.
internal static class TerraIntelOutput
{
    internal const int MaxBytes = 8 * 1024;
    sealed record Excerpt(string Text, int Length, bool Complete);
    internal sealed record SummaryPage(IReadOnlyList<object> Items, int After, int Through, int? Next,
        bool Complete, string View = "summary", string DetailTool = "event", int MaxBytes = TerraIntelOutput.MaxBytes);
    sealed record Refresh(string Kind, Excerpt Source, Excerpt Detail, int FirstPosition, int Position,
        long FirstTimeUs, long TimeUs, int Count, bool Coalesced, object Details);
    sealed record TransitionPage(IReadOnlyList<object> Items, int After, int Through, int? Next, bool Complete,
        int OtherRecords, string View = "transitions", bool AcknowledgesChanges = false,
        string DetailTool = "event", int MaxBytes = TerraIntelOutput.MaxBytes);

    static Excerpt Text(string value, int limit) => new(Prefix(value, limit), value.Length, value.Length <= limit);
    static Excerpt? OptionalText(string? value, int limit) => value == null ? null : Text(value, limit);
    static string Prefix(string value, int count)
    {
        count = Math.Min(count, value.Length);
        if (count > 0 && count < value.Length && char.IsHighSurrogate(value[count - 1]) && char.IsLowSurrogate(value[count])) count--;
        return value[..count];
    }

    static object Payload(Entry entry) => new
    {
        entry.Request, entry.Live, entry.Task, entry.Change, entry.Report, entry.Notifications
    };

    static object? Preview(JsonElement value, int depth, ref bool reduced)
    {
        if (value.ValueKind == JsonValueKind.String)
        {
            string text = value.GetString()!;
            if (text.Length <= 96) return text;
            reduced = true;
            return Text(text, 96);
        }
        if (value.ValueKind == JsonValueKind.Array)
        {
            int count = value.GetArrayLength();
            var preview = new List<object?>();
            foreach (var item in value.EnumerateArray().Take(3)) preview.Add(Preview(item, depth + 1, ref reduced));
            if (count <= 3) return preview;
            reduced = true;
            return new { preview, count, complete = false };
        }
        if (value.ValueKind == JsonValueKind.Object)
        {
            if (depth >= 8)
            {
                reduced = true;
                return new { fields = value.EnumerateObject().Count(), complete = false };
            }
            var fields = new Dictionary<string, object?>();
            foreach (var field in value.EnumerateObject()) fields[field.Name] = Preview(field.Value, depth + 1, ref reduced);
            return fields;
        }
        return value.Clone();
    }

    static object Summary(Entry entry, bool minimal = false)
    {
        var detail = Text(entry.Detail, minimal ? 48 : 160);
        var source = Text(entry.Source, minimal ? 48 : 96);
        var summary = new
        {
            position = entry.Order, entry.TimeUs, entry.Kind, source, entry.CommandId, detail,
            sampleUs = entry.Report?.SampleUs ?? entry.Live?.SampleUs,
            sequence = entry.Report?.Sequence ?? entry.Live?.Sequence,
            firstReceivedUs = entry.Report?.Receipts.FirstOrDefault()?.ReceivedUs,
            receivedUs = entry.Report?.Receipts.LastOrDefault()?.ReceivedUs,
            receiptCount = entry.Report?.Receipts.Length,
            carryingFlag = entry.Report?.CarryingFlag,
            orderStage = entry.Report?.Fact?.OperatorOrder?.Stage ?? entry.Report?.Fact?.OperatorStatus?.Stage,
            orderId = OptionalText(entry.Report?.Fact?.OperatorOrder?.Order.Id ?? entry.Report?.Fact?.OperatorStatus?.Id, 64),
            recipient = OptionalText(entry.Task?.Recipient ?? entry.Report?.Fact?.OperatorOrder?.Order.Recipient ?? entry.Report?.Fact?.OperatorStatus?.Recipient, 64),
            taskId = OptionalText(entry.Task?.Id, 64), vehicle = OptionalText(entry.Request?.Vehicle ?? entry.Report?.Telemetry?.Vehicle, 64),
            slot = OptionalText(entry.Request?.Function.ToString() ?? entry.Report?.Kind, 64),
            decision = entry.Decision == null ? null : new
            {
                entry.Decision.Cycle, entry.Decision.Attempt,
                reason = entry.Decision.Reply?.Reason is { } reason ? Text(reason, 96) : null,
                actions = entry.Decision.Reply?.Actions.Length,
                memoryLength = entry.Decision.Memory?.Length
            },
            unreadDetails = minimal || !detail.Complete || !source.Complete || entry.Input != null || entry.Decision != null ||
                entry.Request != null || entry.Live != null || entry.Task != null || entry.Change != null || entry.Report != null || entry.Notifications != null,
            details = new { position = entry.Order, part = "record" }
        };
        return JsonSerializer.SerializeToElement(summary, TerraToolJson.Options).EnumerateObject()
            .Where(field => field.Value.ValueKind != JsonValueKind.Null)
            .ToDictionary(field => field.Name, field => field.Value.Clone());
    }

    internal static int Bytes(object result) => JsonSerializer.SerializeToUtf8Bytes(TerraToolJson.Success(result), TerraToolJson.Options).Length;

    internal static SummaryPage Page(CommandHistoryPage raw, out int exposedThrough)
    {
        var items = new List<object>();
        int? next = raw.Next;
        bool complete = raw.Complete;
        foreach (var entry in raw.Items)
        {
            items.Add(Summary(entry));
            // Reserve a ten-digit continuation even when the final value is
            // null, so choosing the final page header cannot enlarge the result.
            if (Bytes(new SummaryPage(items, raw.After, raw.Through, int.MaxValue, false)) <= MaxBytes) continue;
            items.RemoveAt(items.Count - 1);
            if (items.Count == 0)
            {
                items.Add(Summary(entry, minimal: true));
                if (Bytes(new SummaryPage(items, raw.After, raw.Through, int.MaxValue, false)) > MaxBytes)
                    throw new InvalidOperationException("Сводка события превышает размер ответа.");
                next = entry.Order < raw.Through ? entry.Order : null;
                complete = next == null;
            }
            else
            {
                next = entry.Order - 1;
                complete = false;
            }
            break;
        }
        exposedThrough = next ?? raw.Through;
        return new(items, raw.After, raw.Through, next, complete);
    }

    internal static object Transitions(CommandHistoryPage first, Func<int, CommandHistoryPage> more, int limit,
        string? kind, string? source)
    {
        var items = new List<object>();
        var refreshes = new Dictionary<(string Kind, string Source), int>();
        int after = first.After, through = first.Through, other = 0;
        var page = first;
        while (true)
        {
            foreach (var entry in page.Items)
            {
                if (!entry.Kind.StartsWith("event:", StringComparison.Ordinal) ||
                    kind != null && kind != entry.Kind && "event:" + kind != entry.Kind || source != null && source != entry.Source)
                {
                    other++;
                    continue;
                }
                bool refresh = entry.Kind == "event:periodic-review";
                var key = (entry.Kind, entry.Source);
                int replace = refresh && refreshes.TryGetValue(key, out int index) ? index : -1;
                object? previous = replace >= 0 ? items[replace] : null;
                object item = refresh ? previous is Refresh old
                    ? old with { Position = entry.Order, TimeUs = entry.TimeUs, Count = old.Count + 1,
                        Details = new { position = entry.Order, part = "detail" } }
                    : new Refresh(entry.Kind, Text(entry.Source, 64), Text(entry.Detail, 96), entry.Order, entry.Order,
                        entry.TimeUs, entry.TimeUs, 1, true, new { position = entry.Order, part = "detail" })
                    : Summary(entry);
                if (replace >= 0) items[replace] = item;
                else items.Add(item);
                if (items.Count > limit || Bytes(new TransitionPage(items, after, through, int.MaxValue, false, int.MaxValue)) > MaxBytes)
                {
                    if (replace >= 0) items[replace] = previous!;
                    else items.RemoveAt(items.Count - 1);
                    int next = entry.Order - 1;
                    if (items.Count == 0)
                    {
                        items.Add(Summary(entry, minimal: true));
                        next = entry.Order;
                    }
                    return new TransitionPage(items, after, through, next < through ? next : null, next == through, other);
                }
                if (refresh && replace < 0) refreshes[key] = items.Count - 1;
            }
            if (page.Next is not int nextPage) return new TransitionPage(items, after, through, null, true, other);
            page = more(nextPage);
        }
    }

    internal static object Event(Entry entry, string part, int offset, int limit)
    {
        object? value = part switch
        {
            "record" => entry,
            "payload" => Payload(entry),
            "detail" => entry.Detail,
            "input" => entry.Input,
            "decision" => entry.Decision,
            _ => throw new ArgumentException("Часть события: record, payload, detail, input или decision.")
        };
        string text = part == "detail" ? entry.Detail : JsonSerializer.Serialize(value, TerraToolJson.Options);
        return TextPart(text, offset, limit, (fragment, end) =>
            new { position = entry.Order, part, format = part == "detail" ? "text" : "json",
                offset, totalLength = text.Length, text = fragment, nextOffset = end < text.Length ? (int?)end : null,
                complete = end == text.Length, acknowledgesChanges = false });
    }

    internal static object Situation(CommandSituation snapshot, int? offset, int limit)
    {
        if (offset is int start)
        {
            string json = JsonSerializer.Serialize(snapshot, TerraToolJson.Options);
            return TextPart(json, start, limit, (fragment, end) => new { snapshot.Actor, snapshot.AtUs, snapshot.Through,
                offset = start, totalLength = json.Length, text = fragment, nextOffset = end < json.Length ? (int?)end : null,
                complete = end == json.Length, format = "json", acknowledgesChanges = false });
        }
        bool reduced = false;
        var view = snapshot.Current is { } current ? current with { CommandReports = [] } : null;
        var vehicles = TerraBriefing.Vehicles(snapshot, view).ToArray();
        object? preview = Preview(JsonSerializer.SerializeToElement(new
        {
            vehicles = vehicles.Select(v => v.Card()),
            reports = snapshot.Reports.Where(r => r.Report.Fact != null), current = view
        }, TerraToolJson.Options), 0, ref reduced);
        object Result(object? data) => new { snapshot.Actor, snapshot.AtUs, snapshot.Through,
            view = "summary", reportCount = snapshot.Reports.Length, currentAvailable = snapshot.Current != null,
            preview = data, unreadDetails = true,
            details = new { tool = "situation", snapshot.AtUs, snapshot.Through, offset = 0 } };
        var result = Result(preview);
        if (Bytes(result) <= MaxBytes) return result;
        // Large rosters still get a useful, bounded freshness overview.
        result = Result(new { vehicles = vehicles.Select(v => new
            { v.Source, v.Status, ageUs = v.State?.AgeUs, observationAgeUs = v.Observation?.AgeUs }) });
        return Bytes(result) <= MaxBytes ? result : Result(new
        {
            vehicleCount = vehicles.Length, stale = vehicles.Count(v => v.State?.Stale == true),
            unknown = vehicles.Count(v => v.State == null)
        });
    }

    internal static object TextPart(string text, int offset, int limit, Func<string, int, object> describe)
    {
        if (offset < 0 || offset > text.Length || limit is < 1 or > 4096 ||
            offset > 0 && offset < text.Length && char.IsLowSurrogate(text[offset]) && char.IsHighSurrogate(text[offset - 1]))
            throw new ArgumentException("Проверьте offset из предыдущего ответа и limit от 1 до 4096 символов.");
        int length = Math.Min(limit, text.Length - offset);
        object Part(int count)
        {
            string fragment = Prefix(text[offset..], count);
            return describe(fragment, offset + fragment.Length);
        }
        while (Bytes(Part(length)) > MaxBytes) length /= 2;
        if (offset < text.Length && Prefix(text[offset..], length).Length == 0)
            throw new ArgumentException("Увеличьте limit как минимум до двух символов для пары UTF-16.");
        return Part(length);
    }
}
