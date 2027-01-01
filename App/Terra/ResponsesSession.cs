using System.Text;
using System.Text.Json;

namespace Nrtk;

internal sealed class ResponsesSession(TerraSessionConfiguration configuration, ResponsesClient client, string model) : ITerraSession
{
    internal const string DefaultModel = "gpt-6.1-terra";
    internal const string ContractVersion = "1";
    internal const string ToolNamespace = "nrtk";
    readonly CancellationTokenSource lifetime = new();
    int disposed;

    public static Task<IReadOnlyList<ResponsesModel>> Models(PlanSession account, CancellationToken token) =>
        new ResponsesClient(account).Models(token);

    public Task Start(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (configuration.Effort is not ("high" or "medium") || string.IsNullOrWhiteSpace(model))
            throw new InvalidOperationException("Проверьте модель и уровень рассуждения high или medium.");
        return Task.CompletedTask;
    }

    public async Task<string> Decide(TerraSessionTurn turn, CancellationToken cancel)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token, cancel);
        var token = stop.Token;
        // Game history is authoritative and retrievable via tools. Transport history
        // is local to this decision, so repeated telemetry cannot accumulate for hours.
        var history = new List<JsonElement> { JsonSerializer.SerializeToElement(new { role = "user", content = turn.Text }) };
        while (true)
        {
            var output = await client.Complete(new
            {
                model, store = false, stream = true,
                instructions = configuration.Instructions + "\nКаждое решение начинает новый контекст. Во вводных есть действующие задачи, указания игрока и поручения. " +
                    "Для восстановления своего плана и прошлых решений используй events(kind=\"decision\") и event(part=\"decision\"), " +
                    "для подготовки — prepared_requests. Не рассчитывай на память предыдущего сеанса. Инструменты доступны только в пространстве nrtk.",
                reasoning = new { effort = configuration.Effort },
                include = new[] { "reasoning.encrypted_content" },
                input = history,
                tools = new[] { new { type = "namespace", name = ToolNamespace, description = "Разрешённые инструменты личного штаба НРТК.",
                    tools = configuration.Tools.Select(t => new { type = "function", name = t.Name, description = t.Description,
                        parameters = t.Parameters, strict = false }).ToArray() } },
                text = new { format = new { type = "json_schema", name = "decision", strict = true, schema = turn.Schema } }
            }, token);
            token.ThrowIfCancellationRequested();
            var calls = output.Where(o => o.GetProperty("type").GetString() == "function_call").ToArray();
            // Validate the complete batch before any game operation is enqueued.
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var call in calls)
            {
                if (!call.TryGetProperty("namespace", out var space) || space.GetString() != ToolNamespace ||
                    !call.TryGetProperty("name", out var name) || !configuration.Tools.Any(t => t.Name == name.GetString()) ||
                    !call.TryGetProperty("call_id", out var id) || string.IsNullOrWhiteSpace(id.GetString()) || !ids.Add(id.GetString()!))
                    throw new ResponsesFailure(null, "invalid_tool");
            }
            // Replay every model item, including namespace and encrypted reasoning,
            // followed by all corresponding function outputs. No partial/delta item runs.
            history.AddRange(output);
            foreach (var call in calls)
            {
                object result;
                try
                {
                    using var args = JsonDocument.Parse(call.GetProperty("arguments").GetString()!);
                    result = await turn.Tool(call.GetProperty("name").GetString()!, args.RootElement.Clone()).WaitAsync(token);
                }
                catch (JsonException)
                { result = TerraToolJson.Error("invalid_arguments", "arguments", "Ожидается корректный JSON параметров.", "Исправьте параметры по help.", "help"); }
                history.Add(JsonSerializer.SerializeToElement(new { type = "function_call_output", call_id = call.GetProperty("call_id").GetString(),
                    output = JsonSerializer.Serialize(result, TerraToolJson.Options) }));
            }
            if (calls.Length > 0) continue;
            var answer = new StringBuilder();
            foreach (var message in output.Where(o => o.GetProperty("type").GetString() == "message"))
                foreach (var content in message.GetProperty("content").EnumerateArray())
                    if (content.GetProperty("type").GetString() == "output_text") answer.Append(content.GetProperty("text").GetString());
            if (answer.Length == 0) throw new ResponsesFailure(null, "empty_response");
            try
            {
                using var final = JsonDocument.Parse(answer.ToString());
                if (final.RootElement.ValueKind != JsonValueKind.Object || final.RootElement.EnumerateObject().Count() != 1 ||
                    !final.RootElement.TryGetProperty("reason", out var reason) || reason.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(reason.GetString())) throw new ResponsesFailure(null, "invalid_decision");
                return final.RootElement.GetRawText();
            }
            catch (JsonException) { throw new ResponsesFailure(null, "invalid_decision"); }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        lifetime.Cancel(); lifetime.Dispose();
    }
}
