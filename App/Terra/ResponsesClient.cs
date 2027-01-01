using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Nrtk;

internal sealed record ResponsesModel(string Slug, string Name);

// Shared by this game's independent headquarters. Credentials stay in PlanSession;
// an admission/usage failure stops new inference until explicit reconnection.
internal sealed class ResponsesClient
{
    static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = Timeout.InfiniteTimeSpan };
    readonly Func<CancellationToken, Task<string>> access;
    readonly HttpClient http;
    ResponsesFailure? stopped;
    public string? Registration { get; }

    public ResponsesClient(PlanSession account) : this(async token => (await account.Access(token)).Token, Http,
        account.Registration) { }

    internal ResponsesClient(Func<CancellationToken, Task<string>> access, HttpClient http, string? registration = null)
    { this.access = access; this.http = http; Registration = registration; }

    public void Resume() => Volatile.Write(ref stopped, null);

    public async Task<IReadOnlyList<ResponsesModel>> Models(CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.openai.com/v1/models");
        using var response = await Send(request, token);
        string? requestId = response.Headers.TryGetValues("x-request-id", out var ids) ? ids.FirstOrDefault() : null;
        try
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            return json.RootElement.GetProperty("models").EnumerateArray()
                .Where(m => m.TryGetProperty("visibility", out var visible) && visible.GetString() == "list")
                .Select(m => new ResponsesModel(m.GetProperty("slug").GetString()!, m.GetProperty("display_name").GetString()!))
                .Where(m => !string.IsNullOrWhiteSpace(m.Slug) && !string.IsNullOrWhiteSpace(m.Name)).ToArray();
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException)
        { throw new ResponsesFailure(response.StatusCode, "invalid_catalog", requestId: requestId); }
    }

    public async Task<JsonElement[]> Complete(object body, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/responses")
        { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
        request.Headers.Accept.Add(new("text/event-stream"));
        using var response = await Send(request, token);
        string? requestId = response.Headers.TryGetValues("x-request-id", out var ids) ? ids.FirstOrDefault() : null;
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var data = new StringBuilder();
            while (true)
            {
                string? line = await reader.ReadLineAsync(token);
                if (line == null)
                {
                    if (data.Length > 0 && Event(data.ToString(), response.StatusCode, requestId) is { } last) return last;
                    throw new ResponsesFailure(response.StatusCode, "interrupted_stream", requestId: requestId);
                }
                if (line.Length == 0)
                {
                    if (data.Length == 0) continue;
                    string payload = data.ToString(); data.Clear();
                    if (Event(payload, response.StatusCode, requestId) is { } output) return output;
                }
                else if (line.StartsWith("data:", StringComparison.Ordinal))
                {
                    if (data.Length > 0) data.Append('\n');
                    data.Append(line.AsSpan(5).TrimStart());
                }
            }
        }
        catch (ResponsesFailure error)
        { StopIfAdmission(error); throw; }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException)
        { throw new ResponsesFailure(response.StatusCode, "invalid_stream", requestId: requestId); }
        catch (Exception error) when (error is IOException or HttpRequestException)
        { throw new ResponsesFailure(response.StatusCode, "interrupted_stream", requestId: requestId); }
    }

    static JsonElement[]? Event(string payload, HttpStatusCode status, string? requestId)
    {
        if (payload == "[DONE]") throw new ResponsesFailure(status, "interrupted_stream", requestId: requestId);
        using var json = JsonDocument.Parse(payload);
        var e = json.RootElement;
        string? kind = e.TryGetProperty("type", out var type) ? type.GetString() : null;
        if (kind == "response.completed")
        {
            var response = e.GetProperty("response");
            if (response.GetProperty("status").GetString() != "completed")
                throw new ResponsesFailure(status, "incomplete_response", requestId: requestId);
            return response.GetProperty("output").EnumerateArray().Select(o => o.Clone()).ToArray();
        }
        if (kind is "response.failed" or "response.incomplete" or "error")
        {
            var envelope = e.TryGetProperty("response", out var response) ? response : e;
            throw ResponsesFailure.From(status, envelope, requestId);
        }
        return null;
    }

    async Task<HttpResponseMessage> Send(HttpRequestMessage request, CancellationToken token)
    {
        if (Volatile.Read(ref stopped) is { } blocked) throw blocked;
        string credential;
        try { credential = await access(token); }
        catch (OperationCanceledException) { throw; }
        catch
        {
            var failure = new ResponsesFailure(null, "authentication");
            Volatile.Write(ref stopped, failure); throw failure;
        }
        if (Volatile.Read(ref stopped) is { } afterRefresh) throw afterRefresh;
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
        HttpResponseMessage response;
        try { response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token); }
        catch (HttpRequestException) { throw new ResponsesFailure(null, "connection"); }
        if (response.IsSuccessStatusCode) return response;
        ResponsesFailure error;
        string? requestId = response.Headers.TryGetValues("x-request-id", out var ids) ? ids.FirstOrDefault() : null;
        try
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            error = ResponsesFailure.From(response.StatusCode, json.RootElement, requestId);
        }
        catch (JsonException) { error = new(response.StatusCode, null, requestId: requestId); }
        catch (Exception failure) when (failure is IOException or HttpRequestException)
        { error = new(response.StatusCode, "unreadable_error", requestId: requestId); }
        finally { response.Dispose(); }
        StopIfAdmission(error); throw error;
    }

    void StopIfAdmission(ResponsesFailure error)
    {
        if (error.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests ||
            error.Code?.StartsWith("subscription_sharing_", StringComparison.Ordinal) == true ||
            error.Code?.StartsWith("chatpass_", StringComparison.Ordinal) == true)
            Volatile.Write(ref stopped, error);
    }
}

// Only structured diagnostics are retained. Never include the remote body, detail,
// message, model arguments, bearer credential or request content in an exception.
internal sealed class ResponsesFailure : IOException
{
    public HttpStatusCode? Status { get; }
    public string? Code { get; }
    public string? Parameter { get; }
    public string? RequestId { get; }
    public string Shape { get; }

    public ResponsesFailure(HttpStatusCode? status, string? code, string? parameter = null,
        string? requestId = null, string shape = "other") : base(Describe(status, code) + Diagnostic(status, code, parameter, requestId, shape))
    { Status = status; Code = Safe(code); Parameter = Safe(parameter); RequestId = Safe(requestId); Shape = shape; }

    static string? Safe(string? text) => text is { Length: > 0 and <= 160 } &&
        text.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or '/' or '[' or ']') ? text : null;

    static string Diagnostic(HttpStatusCode? status, string? code, string? parameter, string? requestId, string shape)
    {
        var fields = new List<string>();
        if (status is { } http) fields.Add("HTTP " + (int)http);
        if (Safe(code) is { } c) fields.Add("code=" + c);
        if (Safe(parameter) is { } p) fields.Add("param=" + p);
        if (Safe(requestId) is { } id) fields.Add("request=" + id);
        fields.Add("shape=" + (shape is "error" or "detail" ? shape : "other"));
        return " Диагностика: " + string.Join(" · ", fields) + ".";
    }

    internal static ResponsesFailure From(HttpStatusCode? status, JsonElement body, string? requestId = null)
    {
        bool structured = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("error", out var error) &&
            error.ValueKind == JsonValueKind.Object;
        var source = structured ? body.GetProperty("error") : body;
        string? Text(string name) => source.ValueKind == JsonValueKind.Object && source.TryGetProperty(name, out var value) &&
            value.ValueKind == JsonValueKind.String ? Safe(value.GetString()) : null;
        return new(status, Text("code"), Text("param"), requestId,
            structured ? "error" : body.ValueKind == JsonValueKind.Object && body.TryGetProperty("detail", out _) ? "detail" : "other");
    }

    static string Describe(HttpStatusCode? status, string? code) => code switch
    {
        "subscription_sharing_usage_limit_exceeded" => "Достигнут лимит использования плана ChatGPT для приложения. Проверьте ChatGPT → Настройки → Использование. Новые запросы остановлены; повторите подключение явно после восстановления доступа.",
        "subscription_sharing_user_not_eligible" => "Использование плана ChatGPT недоступно для выбранного аккаунта или его политики. Выберите подходящий аккаунт; повторный вход сам по себе не снимает ограничение.",
        "subscription_sharing_usage_unavailable" or "subscription_sharing_user_unavailable" => "Сервис временно не может проверить доступность плана ChatGPT. Учётные данные сохранены; повторите подключение позже.",
        "authentication" => "Не удалось получить доступ к выбранному плану ChatGPT. Проверьте подключение аккаунта и разрешение использования плана, затем повторите подключение явно.",
        "interrupted_stream" => "Поток ответа ChatGPT прерван до подтверждения завершения. Частичный ответ не принят. Повторите подключение явно.",
        "connection" => "Не удалось связаться с Responses API. Повторите подключение позже; автоматического повтора нет.",
        _ => status switch
        {
            HttpStatusCode.Unauthorized => "Responses API не подтвердил выбранный аккаунт или разрешение использования плана. Проверьте вход и разрешение, затем повторите подключение явно.",
            HttpStatusCode.Forbidden => "Responses API отклонил доступ по правилам аккаунта или интеграции. Проверьте выбранный аккаунт и разрешение использования плана.",
            HttpStatusCode.TooManyRequests => "Responses API ограничил использование. Новые запросы остановлены; повторите подключение позже.",
            HttpStatusCode.ServiceUnavailable => "Responses API временно недоступен. Учётные данные сохранены; повторите подключение позже.",
            _ => "Ответ Responses API не принят. Проверьте доступ к выбранной модели и подключение; повторите явно."
        }
    };
}
