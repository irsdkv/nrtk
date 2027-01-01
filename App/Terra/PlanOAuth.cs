using System.Net;
using System.Text.Json;

namespace Nrtk;

internal sealed class PlanOAuth(HttpClient http)
{
    internal const string Issuer = "https://auth.openai.com";
    internal const string Jwks = Issuer + "/.well-known/jwks.json";
    internal const string Authorize = Issuer + "/api/accounts/authorize";
    internal const string Token = Issuer + "/api/accounts/oauth/token";
    internal const string Resource = "https://api.openai.com/v1";
    internal const string Scopes = "openid profile email offline_access resource.invoke chatgpt.tokens.use.direct";

    internal async Task<JsonElement> Exchange(Dictionary<string, string> form, CancellationToken token)
    {
        using var response = await http.PostAsync(Token, new FormUrlEncodedContent(form), token).ConfigureAwait(false);
        string text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        JsonElement result;
        try { result = JsonSerializer.Deserialize<JsonElement>(text); }
        catch (JsonException) { throw new PlanAuthException("ChatGPT вернул неполный ответ. Повторите попытку позже.", temporary: true); }
        if (!response.IsSuccessStatusCode)
        {
            string? code = result.ValueKind == JsonValueKind.Object && result.TryGetProperty("error", out var error) &&
                error.ValueKind == JsonValueKind.String ? error.GetString() : null;
            // Only protocol codes are retained. Response text can contain personal data.
            if (code is not ("invalid_grant" or "invalid_refresh_token" or "token_expired" or "refresh_token_expired" or
                "refresh_token_invalidated" or "refresh_token_reused" or "refresh_token_invalid" or "invalid_client")) code = null;
            throw new PlanAuthException(code == "invalid_client" ? "ChatGPT отклонил регистрацию НРТК. Повторите вход." :
                "Не удалось обновить доступ ChatGPT. Проверьте подключение или повторите вход.", code,
                response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500);
        }
        if (result.ValueKind != JsonValueKind.Object) throw new PlanAuthException("Неполный ответ ChatGPT.");
        return result;
    }

    internal async Task<bool> Revoke(string client, string refresh, CancellationToken token)
    {
        try
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    var metadata = JsonSerializer.Deserialize<JsonElement>(await http.GetStringAsync(
                        Issuer + "/.well-known/openid-configuration", token).ConfigureAwait(false));
                    if (metadata.ValueKind != JsonValueKind.Object || !metadata.TryGetProperty("revocation_endpoint", out var endpoint) ||
                        endpoint.ValueKind != JsonValueKind.String ||
                        endpoint.GetString() != Issuer + "/api/accounts/oauth/revoke") return false;
                    using var response = await http.PostAsync(endpoint.GetString(), new FormUrlEncodedContent(new Dictionary<string, string>
                    { ["token"] = refresh, ["token_type_hint"] = "refresh_token", ["client_id"] = client }), token).ConfigureAwait(false);
                    if (response.StatusCode == HttpStatusCode.OK) return true;
                    if ((int)response.StatusCode < 500) return false;
                }
                catch (HttpRequestException) when (attempt == 0) { }
                catch (OperationCanceledException) when (attempt == 0 && !token.IsCancellationRequested) { }
                if (attempt == 0) await Task.Delay(200, token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException) { }
        return false;
    }
}

internal sealed class PlanAuthException(string message, string? code = null, bool temporary = false) : Exception(message)
{
    internal string? Code { get; } = code;
    internal bool Temporary { get; } = temporary;
    internal bool UnusableRefresh => Code is "invalid_grant" or "invalid_refresh_token" or "token_expired" or
        "refresh_token_expired" or "refresh_token_invalidated" or "refresh_token_reused" or "refresh_token_invalid";
}
