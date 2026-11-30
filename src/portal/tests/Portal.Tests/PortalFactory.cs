using System.Net;
using System.Web;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Xunit;

namespace Portal.Tests;

/// <summary>
/// Портал в TestServer'e с аутентификацией библиотеки IdentityService, подключённой в Program.cs
/// как в настоящем приложении (режим Hybrid, appsettings.json). Вместо Keycloak — моки:
///   • JwtBearer («Bearer») получает discovery/JWKS от <see cref="MockOidcAuthority"/> (подпись RS256 честная);
///   • OIDC-обработчик — discovery и token endpoint того же мока (настоящий code flow,
///     см. <see cref="SignInWithAuthorizationCodeAsync"/>);
///   • HttpClient("keycloak-admin") ходит в <see cref="FakeKeycloakAdmin"/> (in-memory Admin REST);
///   • клиент portal — confidential: секрет <see cref="MockOidcAuthority.PortalClientSecret"/> проверяют и фейк, и мок.
/// </summary>
public sealed class PortalFactory : WebApplicationFactory<Program>
{
    public const string IdpAuthEndpoint = MockOidcAuthority.AuthorizationEndpoint;
    public const string IdpLogoutEndpoint = MockOidcAuthority.EndSessionEndpoint;

    public MockOidcAuthority Authority { get; } = new();
    public FakeKeycloakAdmin FakeAdmin { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Identity:Authority", MockOidcAuthority.AuthorityUrl);
        builder.UseSetting("Portal:KeycloakBaseUrl", "http://kc");
        builder.UseSetting("Identity:ClientSecret", MockOidcAuthority.PortalClientSecret);
        // аудит 01.12.2026 M4: сессия проверяется по Keycloak (enabled, членство, роли) — в тестах на каждом запросе
        builder.UseSetting("Portal:SessionCheckInterval", "00:00:00");
        builder.ConfigureServices(services =>
        {
            // HttpDocumentRetriever с RequireHttps=false — адрес мока http
            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o =>
            {
                o.ConfigurationManager = Discovery();
            });
            // OIDC-логин: метаданные (включая end_session_endpoint) — от мока
            services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, o =>
            {
                o.ConfigurationManager = Discovery();
                // code flow: обмен кода на токены идёт через backchannel — ведём его в token endpoint мока
                o.Backchannel = new HttpClient(Authority.CreateHttpHandler());
            });
            // все HttpClient'ы IHttpClientFactory (в т.ч. "keycloak-admin") → фейк Admin REST
            services.ConfigureAll<HttpClientFactoryOptions>(o =>
                o.HttpMessageHandlerBuilderActions.Add(b =>
                    b.PrimaryHandler = FakeAdmin.CreateHandler()));
        });
    }

    private ConfigurationManager<OpenIdConnectConfiguration> Discovery()
        => new(MockOidcAuthority.AuthorityUrl + "/.well-known/openid-configuration",
            new OpenIdConnectConfigurationRetriever(),
            new HttpDocumentRetriever(new HttpClient(Authority.CreateHttpHandler()))
            {
                RequireHttps = false,
            });

    public HttpClient CreateClientWithToken(string accessToken)
    {
        var client = CreateClientNoRedirect();
        client.DefaultRequestHeaders.Authorization = new("Bearer", accessToken);
        return client;
    }

    /// <summary>
    /// Клиент без следования редиректам и без cookie-хранилища. Базовый <c>CreateClient()</c> WebApplicationFactory
    /// по умолчанию следует 302 — и шлёт Location (URL логина Keycloak) обратно в TestServer, где такого маршрута
    /// нет (404); для проверок «302 на IdP» это мешает. Cookie передаются явно (<see cref="WithCookie"/>).
    /// </summary>
    public HttpClient CreateClientNoRedirect()
        => CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

    /// <summary>Сырые Set-Cookie ответа колбэка последнего OIDC-входа (атрибуты cookie сессии: Secure/HttpOnly/SameSite/Expires).</summary>
    public IReadOnlyList<string> LastCallbackSetCookies { get; private set; } = [];

    /// <summary>
    /// Настоящий OIDC-логин (authorization code + PKCE) через мок-Keycloak — без браузера:
    /// GET <paramref name="path"/> без сессии → 302 на авторизацию (state, nonce, correlation- и nonce-cookie)
    /// → колбэк <c>/signin-oidc?code&amp;state</c> с этими cookie → token endpoint мока (пара токенов —
    /// <paramref name="tokens"/>, nonce из запроса авторизации) → cookie-сессия.
    /// Колбэк и обмен кода обрабатывает OIDC-обработчик библиотеки — как с реальным Keycloak.
    /// </summary>
    /// <returns>Заголовок Cookie сессии, как его прислал бы браузер.</returns>
    public async Task<string> SignInWithAuthorizationCodeAsync(
        Func<string, (string IdToken, string AccessToken)> tokens, string path = "/Index")
    {
        using var client = CreateClientNoRedirect();
        using var challenge = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.Redirect, challenge.StatusCode);
        var location = challenge.Headers.Location!;
        Assert.StartsWith(MockOidcAuthority.AuthorizationEndpoint, location.ToString());
        var query = HttpUtility.ParseQueryString(location.Query);
        var challengeCookies = CookieHeader(challenge);

        Authority.CodeGrant = _ => tokens(query["nonce"]!);

        using var callback = await client.SendAsync(WithCookie(
            new HttpRequestMessage(HttpMethod.Get,
                $"/signin-oidc?code=test-auth-code&state={Uri.EscapeDataString(query["state"]!)}"),
            challengeCookies));
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode); // сессия создана, возврат на исходную страницу
        Assert.Equal(path, callback.Headers.Location!.ToString());
        LastCallbackSetCookies = callback.Headers.GetValues("Set-Cookie").ToList();

        return CookieHeader(callback);
    }

    /// <summary>Cookie ответа одним заголовком (только непустые значения — cookie сессии, не удалённые служебные); без Set-Cookie — пусто.</summary>
    public static string CookieHeader(HttpResponseMessage response)
        => response.Headers.TryGetValues("Set-Cookie", out var values)
            ? string.Join("; ", values
                .Select(c => c.Split(';')[0])
                .Where(c => !c.EndsWith("=", StringComparison.Ordinal)))
            : "";

    public static HttpRequestMessage WithCookie(HttpRequestMessage request, string cookie)
    {
        request.Headers.Add("Cookie", cookie);
        return request;
    }

    /// <summary>Токен пользователя realm (контракт §4): organization/roles/groups; aud = portal (аудит 01.12.2026 M1 —
    /// портал принимает только токены своего клиента, Identity:Audience=portal в appsettings.json).</summary>
    public string TokenFor(string email, string? organization, string[] roles, string[] groups,
        string services = "")
        => TokenForAudience(MockOidcAuthority.PortalClientId, email, organization, roles, groups, services);

    /// <summary>Токен для другой аудитории (например demo-api) — портал должен его отклонить.</summary>
    public string TokenForAudience(string audience, string email, string? organization, string[] roles, string[] groups,
        string services = "")
        => Authority.IssueToken(TestTokens.Build(email, organization, roles, groups, services), audience: audience);
}
