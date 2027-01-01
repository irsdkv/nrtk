using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Nrtk;

internal sealed class PlanIdentity(HttpClient http, TimeProvider clock)
{
    readonly SemaphoreSlim gate = new(1);
    JsonWebKeySet? keys;
    DateTimeOffset loaded;

    internal async Task<JsonWebToken> Validate(string token, string clientId, string? nonce, CancellationToken cancel)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            await gate.WaitAsync(cancel).ConfigureAwait(false);
            try
            {
                if (keys is null || attempt > 0 || clock.GetUtcNow() - loaded > TimeSpan.FromHours(1))
                {
                    keys = new JsonWebKeySet(await http.GetStringAsync(PlanOAuth.Jwks, cancel).ConfigureAwait(false));
                    loaded = clock.GetUtcNow();
                }
            }
            finally { gate.Release(); }
            var validation = await new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
            {
                ValidateIssuer = true, ValidIssuer = PlanOAuth.Issuer,
                ValidateAudience = true, ValidAudience = clientId, RequireAudience = true,
                RequireSignedTokens = true, ValidateIssuerSigningKey = true, IssuerSigningKeys = keys.GetSigningKeys(),
                ValidAlgorithms = [SecurityAlgorithms.RsaSha256], RequireExpirationTime = true, ValidateLifetime = true,
                ClockSkew = TimeSpan.FromSeconds(30),
                LifetimeValidator = (notBefore, expires, _, _) => expires.HasValue &&
                    expires.Value > clock.GetUtcNow().UtcDateTime - TimeSpan.FromSeconds(30) &&
                    (!notBefore.HasValue || notBefore.Value <= clock.GetUtcNow().UtcDateTime + TimeSpan.FromSeconds(30))
            }).ConfigureAwait(false);
            if (!validation.IsValid)
            {
                if (validation.Exception is SecurityTokenSignatureKeyNotFoundException && attempt == 0) continue;
                // IdentityModel diagnostics may contain token content. Do not expose them.
                throw new InvalidOperationException("Не удалось подтвердить подлинность ответа ChatGPT. Повторите вход.");
            }
            var identity = (JsonWebToken)validation.SecurityToken;
            bool hasAuthorizedParty = identity.TryGetPayloadValue<string>("azp", out var authorized);
            if (string.IsNullOrEmpty(identity.Subject) ||
                nonce is not null && (!identity.TryGetPayloadValue<string>("nonce", out var received) || received != nonce) ||
                hasAuthorizedParty && authorized != clientId || identity.Audiences.Skip(1).Any() && !hasAuthorizedParty)
                throw new InvalidOperationException("Ответ ChatGPT не соответствует этому входу. Повторите вход.");
            return identity;
        }
        throw new InvalidOperationException("Не удалось подтвердить подпись ChatGPT.");
    }
}
