using System.Text.Json;

namespace Nrtk;

// Read-only complete intentions. Oversized requests have explicit text pages;
// these reads never acknowledge a decision or shorten the original request.
internal static class TerraPreparedRequests
{
    sealed record Query(int After = 0, int Limit = 32, int? Index = null, int Offset = 0);
    public static object Read(TerraToolContext context, JsonElement args)
    {
        var query = TerraToolJson.Get<Query>(args);
        var requests = context.PreparedRequests.Concat(context.StagedRequests).ToArray();
        if (query.After < 0 || query.After > requests.Length || query.Limit is < 1 or > 128 || query.Offset < 0)
            throw new ArgumentException("Проверьте позицию, размер страницы и смещение.");
        if (query.Index is { } requestedIndex)
        {
            if (args.TryGetProperty("after", out _) || args.TryGetProperty("limit", out _) || requestedIndex < 0 || requestedIndex >= requests.Length)
                throw new ArgumentException("Для детали задайте index и offset, без after/limit.");
            return Text(requests[requestedIndex], requestedIndex, query.Offset);
        }
        if (query.Offset != 0) throw new ArgumentException("offset используется только вместе с index.");
        List<object> items = [];
        int next = query.After;
        object Page() => TerraToolJson.Success(new { count = requests.Length, after = query.After,
            next = next < requests.Length ? (int?)next : null, complete = next == requests.Length, items });
        while (next < requests.Length && items.Count < query.Limit)
        {
            int index = next;
            var action = requests[index];
            items.Add(new { index, currentDecision = index >= context.PreparedRequests.Count,
                request = (object?)action, detail = (object?)null });
            next++;
            if (Fits(Page())) continue;
            items.RemoveAt(items.Count - 1);
            next--;
            if (items.Count > 0) break;
            items.Add(new { index, currentDecision = index >= context.PreparedRequests.Count,
                request = (object?)null, detail = new { tool = "prepared_requests", index, offset = 0,
                    characters = JsonSerializer.Serialize(action, TerraToolJson.Options).Length } });
            next++;
            break;
        }
        return Page();
    }

    static bool Fits(object value) => JsonSerializer.SerializeToUtf8Bytes(value, TerraToolJson.Options).Length <= TerraToolJson.ResponseBytes;

    static object Text(ActorAction request, int index, int offset)
    {
        string json = JsonSerializer.Serialize(request, TerraToolJson.Options);
        if (offset > json.Length || offset > 0 && offset < json.Length && char.IsLowSurrogate(json[offset]))
            throw new ArgumentException("Смещение вне текста или внутри символа. Используйте выданный nextOffset.");
        int take = Math.Min(1024, json.Length - offset);
        while (true)
        {
            if (take > 0 && char.IsHighSurrogate(json[offset + take - 1])) take--;
            int end = offset + take;
            var page = TerraToolJson.Success(new { index, format = "json-text", offset, characters = json.Length,
                nextOffset = end < json.Length ? (int?)end : null, complete = end == json.Length,
                text = json.Substring(offset, take) });
            if (Fits(page)) return page;
            if (take <= 1) throw new InvalidOperationException("Не удалось выдать часть детали.");
            take /= 2;
        }
    }
}
