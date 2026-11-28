using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Portal.Tests;

/// <summary>
/// Мок OIDC-authority realm `rulink` (Keycloak) без docker: discovery (включая end_session_endpoint),
/// JWKS и token endpoint (обмен кода в code flow — пара токенов по рецепту теста); выпускает RS256-токены
/// с клеймами по контракту docs/contracts/jwt-claims.md (тот же паттерн, что Demopage.Tests).
/// Схемы портала зарегистрированы библиотекой IdentityService: JwtBearer и OIDC-обработчик ходят
/// за метаданными и токенами по backchannel через подменённый обработчик (см. <see cref="PortalFactory"/>).
/// </summary>
public sealed class MockOidcAuthority : IDisposable
{
    public const string AuthorityUrl = "http://mock-idp/realms/rulink";
    public const string AuthorizationEndpoint = AuthorityUrl + "/protocol/openid-connect/auth";
    public const string EndSessionEndpoint = AuthorityUrl + "/protocol/openid-connect/logout";

    /// <summary>Клиент портала (appsettings.json: Identity:ClientId) — confidential, поэтому токены по коду
    /// выдаются только вместе с его секретом (<see cref="PortalClientSecret"/>), как в Keycloak.</summary>
    public const string PortalClientId = "portal";
    public const string PortalClientSecret = "test-secret";

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private readonly RSA _rsa = RSA.Create(2048);
    private readonly RsaSecurityKey _key;

    /// <summary>Трассировка запросов к моку (для отладки тестов).</summary>
    public ConcurrentQueue<string> Requests { get; } = new();

    /// <summary>
    /// Ответ token endpoint на <c>grant_type=authorization_code</c>: по форме запроса
    /// (client_id, code, redirect_uri, code_verifier…) возвращает пару (id_token, access_token) —
    /// их выпускает <see cref="IssueToken"/>. Тест задаёт до вызова колбэка.
    /// </summary>
    public Func<IReadOnlyDictionary<string, string>, (string IdToken, string AccessToken)>? CodeGrant { get; set; }

    /// <summary>Последний запрос к token endpoint (параметры code flow — для проверок).</summary>
    public IReadOnlyDictionary<string, string>? LastTokenRequest { get; private set; }

    public MockOidcAuthority() => _key = new RsaSecurityKey(_rsa) { KeyId = "mock-kid-1" };

    public HttpMessageHandler CreateHttpHandler() => new OidcHttpHandler(this);

    /// <summary>Токен realm (RS256, как Keycloak) с заданными клеймами; aud по умолчанию — demo-api (эмиттер).</summary>
    public string IssueToken(IDictionary<string, object> claims, string? audience = "demo-api",
        string issuer = AuthorityUrl, TimeSpan? lifetime = null)
    {
        var now = DateTimeOffset.UtcNow;
        lifetime ??= TimeSpan.FromMinutes(5);
        var payload = new Dictionary<string, object>(claims)
        {
            ["iss"] = issuer,
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = now.Add(lifetime.Value).ToUnixTimeSeconds(),
            ["jti"] = Guid.NewGuid().ToString(),
            ["typ"] = "Bearer",
            ["aud"] = (object?)(audience?.Contains(',') == true ? audience.Split(',') : audience) ?? "account",
        };
        var handler = new JsonWebTokenHandler();
        return handler.CreateToken(
            JsonSerializer.Serialize(payload, JsonOpts),
            new SigningCredentials(_key, SecurityAlgorithms.RsaSha256));
    }

    /// <summary>
    /// Клеймы ID-токена Keycloak, когда у мапперов realm выключен id.token.claim (дефолт Keycloak,
    /// realm до контракта v1.2): стандартные поля OIDC + профиль + groups; без organization/services/realm_access.
    /// </summary>
    public static Dictionary<string, object> IdTokenClaims(string email, string nonce, string sub, string[] groups) => new()
    {
        ["sub"] = sub,
        ["aud"] = PortalClientId, // aud ID-токена Keycloak = client_id — его проверяет библиотека
        ["azp"] = PortalClientId,
        ["nonce"] = nonce,
        ["session_state"] = Guid.NewGuid().ToString(),
        ["acr"] = "1",
        ["email"] = email,
        ["email_verified"] = true,
        ["name"] = email,
        ["preferred_username"] = email,
        ["groups"] = groups,
    };

    public void Dispose() => _rsa.Dispose();

    private HttpResponseMessage TokenResponse(IReadOnlyDictionary<string, string> form)
    {
        LastTokenRequest = form;
        if (form.GetValueOrDefault("grant_type") != "authorization_code")
            return Json(new { error = "unsupported_grant_type" }, HttpStatusCode.BadRequest);

        // confidential-клиент: без верного client_id/client_secret Keycloak ответил бы invalid_client
        if (form.GetValueOrDefault("client_id") != PortalClientId
            || form.GetValueOrDefault("client_secret") != PortalClientSecret)
            return Json(new { error = "invalid_client" }, HttpStatusCode.Unauthorized);

        if (CodeGrant is null)
            return Json(new { error = "invalid_grant", error_description = "тест не задал ответ token endpoint" },
                HttpStatusCode.BadRequest);

        try
        {
            var (idToken, accessToken) = CodeGrant(form);
            return Json(new { access_token = accessToken, token_type = "Bearer", expires_in = 300, id_token = idToken },
                HttpStatusCode.OK);
        }
        catch (Exception ex) // assert в рецепте теста → ошибка token endpoint, её увидит OIDC-обработчик
        {
            return Json(new { error = "invalid_grant", error_description = ex.Message }, HttpStatusCode.BadRequest);
        }
    }

    private static HttpResponseMessage Json(object body, HttpStatusCode status)
        => new(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(body, JsonOpts), Encoding.UTF8, "application/json"),
        };

    private static IReadOnlyDictionary<string, string> ReadForm(HttpRequestMessage request)
        => (request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? string.Empty)
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('=', 2))
            .ToDictionary(
                p => Uri.UnescapeDataString(p[0].Replace('+', ' ')),
                p => p.Length > 1 ? Uri.UnescapeDataString(p[1].Replace('+', ' ')) : string.Empty);

    private static string DiscoveryJson() => JsonSerializer.Serialize(new Dictionary<string, object>
    {
        ["issuer"] = AuthorityUrl,
        ["authorization_endpoint"] = AuthorizationEndpoint,
        ["token_endpoint"] = AuthorityUrl + "/protocol/openid-connect/token",
        ["jwks_uri"] = AuthorityUrl + "/protocol/openid-connect/certs",
        ["end_session_endpoint"] = EndSessionEndpoint,
    }, JsonOpts);

    private string JwksJson()
        => JsonSerializer.Serialize(
            new { keys = new object[] { JsonWebKeyConverter.ConvertFromRSASecurityKey(_key) } }, JsonOpts);

    private sealed class OidcHttpHandler(MockOidcAuthority owner) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            owner.Requests.Enqueue($"{request.Method} {request.RequestUri}");
            var path = request.RequestUri!.AbsolutePath;
            HttpResponseMessage resp;
            if (request.Method == HttpMethod.Post && path == "/realms/rulink/protocol/openid-connect/token")
            {
                resp = owner.TokenResponse(ReadForm(request));
            }
            else
            {
                // discovery и JWKS уже собраны в JSON-строку — отдать как есть (не сериализовать повторно)
                var body = path switch
                {
                    "/realms/rulink/.well-known/openid-configuration" => DiscoveryJson(),
                    "/realms/rulink/protocol/openid-connect/certs" => owner.JwksJson(),
                    _ => null,
                };
                resp = body is null
                    ? new HttpResponseMessage(HttpStatusCode.NotFound)
                    : new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(body, Encoding.UTF8, "application/json"),
                    };
            }

            return Task.FromResult(resp);
        }
    }
}

/// <summary>Служебные клеймы для тестового токена администратора/пользователя.</summary>
public static class TestTokens
{
    private static readonly string[] TechnicalRoles = ["default-roles-rulink", "offline_access", "uma_authorization"];

    /// <summary>Токен пользователя realm: organization, groups, realm_access.roles (+технические), services (v1.1).
    /// organization=null → клейм отсутствует (суперадмин, вне организаций). sub можно задать — чтобы совпал
    /// с ID-токеном той же пары токенов (библиотека сверяет sub при переносе клеймов).</summary>
    public static IDictionary<string, object> Build(string email, string? organization,
        string[] roles, string[] groups, string services = "", string? sub = null)
    {
        var claims = new Dictionary<string, object>
        {
            ["sub"] = sub ?? Guid.NewGuid().ToString(),
            ["azp"] = "demo-api",
            ["email"] = email,
            ["email_verified"] = true,
            ["preferred_username"] = email,
            ["groups"] = groups,
            ["realm_access"] = new { roles = roles.Concat(TechnicalRoles).ToArray() },
            ["scope"] = "openid email profile",
            ["services"] = services,
        };
        if (organization is not null)
            claims["organization"] = organization;
        return claims;
    }
}
