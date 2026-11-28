using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace Portal.Tests;

/// <summary>
/// Аутентификация портала через библиотеку IdentityService (Program.cs: AddRulinkIdentityService, режим Hybrid;
/// выход — MapRulinkAccount). Внешние сервисы заменены моками (см. <see cref="PortalFactory"/>).
/// Проверяют то, что отличает библиотеку от прежних собственных схем портала: настоящий OIDC-вход
/// (колбэк и обмен кода — OIDC-обработчик библиотеки, клеймы контракта довносятся из access-токена),
/// выход на стороне IdP, выбор схемы по заголовку Bearer и обязательность секрета confidential-клиента.
/// </summary>
public sealed class PortalAuthTests : IClassFixture<PortalFactory>
{
    private const string Alice = "alice@orga.example.com"; // админ организации orga
    private const string Root = "root@rulink.example";     // суперадмин — вне организаций
    private const string SessionCookieName = "rulink_idp"; // CookieName библиотеки (appsettings его не переопределяет)

    private readonly PortalFactory _factory;

    public PortalAuthTests(PortalFactory factory) => _factory = factory;

    /// <summary>
    /// Пара токенов ответа token endpoint для пользователя: ID-токен — как у Keycloak без id.token.claim
    /// у мапперов realm (профиль + groups), access-токен — весь контракт (roles, organization, services).
    /// </summary>
    private (string IdToken, string AccessToken) Tokens(string nonce, string email, string? organization,
        string[] roles, string[] groups)
    {
        var sub = Guid.NewGuid().ToString();
        return (_factory.Authority.IssueToken(MockOidcAuthority.IdTokenClaims(email, nonce, sub, groups),
                    audience: MockOidcAuthority.PortalClientId),
                _factory.Authority.IssueToken(TestTokens.Build(email, organization, roles, groups, sub: sub)));
    }

    private async Task<string> SignInOrgAdminAsync()
        => await _factory.SignInWithAuthorizationCodeAsync(
            nonce => Tokens(nonce, Alice, "orga", ["user", "admin"], ["orga-managers"]), path: "/Users");

    private static async Task<string> HtmlAsync(HttpResponseMessage resp)
        => WebUtility.HtmlDecode(await resp.Content.ReadAsStringAsync());

    // ── UI-вход: настоящий code flow через OIDC-обработчик библиотеки ──────────

    [Fact]
    public async Task Org_Admin_Logging_In_Via_Oidc_Gets_Users_Page()
    {
        // В ID-токене нет ни роли admin, ни клейма organization — они довносятся в сессию из access-токена
        // (OidcAccessTokenClaims библиотеки), поэтому политика OrgAdmin проходит и на realm до контракта v1.2.
        var cookie = await SignInOrgAdminAsync();

        using var resp = await _factory.CreateClientNoRedirect().SendAsync(
            PortalFactory.WithCookie(new HttpRequestMessage(HttpMethod.Get, "/Users"), cookie));
        var html = await HtmlAsync(resp);

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Contains(Alice, html);                            // имя в шапке — preferred_username из ID-токена
        Assert.Contains("Пользователи — orga", html);            // клейм organization — из access-токена
        Assert.Contains("bob@orga.example.com", html);          // список своей организации (Admin REST → фейк)
        Assert.DoesNotContain("class=\"err\"", html);
        Assert.Contains("action=\"/Account/Logout\"", html);    // выход — POST-формой на эндпоинт библиотеки
    }

    [Fact]
    public async Task Super_Admin_Session_Is_Forbidden_On_Users_Page_And_Allowed_On_Organizations()
    {
        var cookie = await _factory.SignInWithAuthorizationCodeAsync(nonce => Tokens(nonce, Root, null, ["user"], []));

        using var client = _factory.CreateClientNoRedirect();
        using var users = await client.SendAsync(
            PortalFactory.WithCookie(new HttpRequestMessage(HttpMethod.Get, "/Users"), cookie));
        using var orgs = await client.SendAsync(
            PortalFactory.WithCookie(new HttpRequestMessage(HttpMethod.Get, "/Organizations"), cookie));

        // аутентифицирован cookie-сессией, но без роли admin и клейма organization → OrgAdmin не пройдена:
        // Forbid диспетчера для UI — 403 без редиректа
        Assert.Equal(HttpStatusCode.Forbidden, users.StatusCode);
        // SuperAdmin — пользователь вне организаций
        Assert.Equal(HttpStatusCode.OK, orgs.StatusCode);
    }

    [Fact]
    public async Task Code_Flow_Redeems_Code_For_Confidential_Client_With_Secret_And_Pkce()
    {
        await SignInOrgAdminAsync();

        var request = _factory.Authority.LastTokenRequest!;
        Assert.Equal("authorization_code", request["grant_type"]);
        Assert.Equal("portal", request["client_id"]);
        Assert.Equal(MockOidcAuthority.PortalClientSecret, request["client_secret"]); // секрет — из Identity:ClientSecret
        Assert.Equal("http://localhost/signin-oidc", request["redirect_uri"]);
        Assert.InRange(request["code_verifier"].Length, 43, 128);                      // PKCE
    }

    // ── выход: эндпоинт библиотеки MapRulinkAccount (/Account/Logout) ───────────

    [Fact]
    public async Task Logout_After_Login_Ends_Idp_Session_And_Clears_Cookie()
    {
        var cookie = await SignInOrgAdminAsync();

        using var client = _factory.CreateClientNoRedirect();
        using var resp = await client.SendAsync(
            PortalFactory.WithCookie(new HttpRequestMessage(HttpMethod.Post, "/Account/Logout"), cookie));
        var location = resp.Headers.Location?.ToString() ?? string.Empty;

        Assert.Equal(HttpStatusCode.Redirect, resp.StatusCode);
        // сессия завершается на стороне Keycloak: редирект на end_session_endpoint сохраняется
        // (прежняя страница /Logout перезаписывала его локальным Redirect("/"))
        Assert.StartsWith(PortalFactory.IdpLogoutEndpoint, location);
        // SaveTokens=false → id_token_hint в сессии нет; клиент для post-logout редиректа передаётся явно
        Assert.DoesNotContain("id_token_hint=", location);
        Assert.Contains("client_id=portal", location);
        Assert.Contains("post_logout_redirect_uri=http%3A%2F%2Flocalhost%2Fsignout-callback-oidc", location); // колбэк обработчика → возврат на «/»

        var setCookie = Assert.Single(resp.Headers.GetValues("Set-Cookie"));
        Assert.StartsWith(SessionCookieName + "=", setCookie); // cookie сессии удаляется
        Assert.Contains("expires=", setCookie);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("POST")]
    public async Task Logout_Without_Session_Also_Redirects_To_Idp(string method)
    {
        using var resp = await _factory.CreateClientNoRedirect()
            .SendAsync(new HttpRequestMessage(new HttpMethod(method), "/Account/Logout"));

        Assert.Equal(HttpStatusCode.Redirect, resp.StatusCode);
        Assert.StartsWith(PortalFactory.IdpLogoutEndpoint, resp.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Old_Logout_Page_Is_Gone()
    {
        // страница /Logout с собственной реализацией выхода удалена: SignOutAsync cookie + OIDC и затем
        // Redirect("/") затирал редирект на end_session_endpoint — сессия Keycloak оставалась живой
        using var resp = await _factory.CreateClientNoRedirect().GetAsync("/Logout");

        Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
    }

    // ── выбор схемы в режиме Hybrid: заголовок Bearer вне /api ─────────────────

    [Fact]
    public async Task Bearer_Header_On_Ui_Route_Is_Handled_By_Jwt_Not_By_Login_Redirect()
    {
        using (var anonymous = _factory.CreateClientNoRedirect())
        using (var redirect = await anonymous.GetAsync("/"))
        {
            Assert.Equal(HttpStatusCode.Found, redirect.StatusCode); // без учётных данных — логин через IdP
        }

        // Запрос с Authorization: Bearer считается API-запросом на любом маршруте (прежний диспетчер
        // портала смотрел только на путь /api): невалидный токен → 401 вместо редиректа на логин
        using var invalid = _factory.CreateClientNoRedirect();
        invalid.DefaultRequestHeaders.Authorization = new("Bearer", "not-a-jwt");
        using (var unauthorized = await invalid.GetAsync("/"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        }

        // с валидным токеном realm страница открывается — те же политики, что и у cookie-сессии
        using var alice = _factory.CreateClientWithToken(_factory.TokenFor(Alice, "orga", ["user", "admin"], ["orga-managers"]));
        using var page = await alice.GetAsync("/");
        var html = await HtmlAsync(page);

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains(Alice, html);
    }

    // ── конфигурация ────────────────────────────────────────────────────────────

    [Fact]
    public void Startup_Without_Client_Secret_Fails_With_Clear_Message()
    {
        // Клиент portal — confidential: секрет обязателен и для OIDC-логина, и для client_credentials
        // (Admin REST). Библиотека секрет не требует (допускает public-клиент) — проверка осталась
        // за порталом и падает при старте. PORTAL_CLIENT_SECRET временно убирается: в окружении
        // разработчика он может быть экспортирован из .env (фолбэк Program.cs).
        var saved = Environment.GetEnvironmentVariable("PORTAL_CLIENT_SECRET");
        try
        {
            Environment.SetEnvironmentVariable("PORTAL_CLIENT_SECRET", null);
            using var factory = new PortalFactoryWithoutSecret();

            var ex = Record.Exception(() => factory.CreateClient());

            Assert.NotNull(ex);
            Assert.Contains("Identity:ClientSecret не задан", AllMessages(ex));
        }
        finally
        {
            Environment.SetEnvironmentVariable("PORTAL_CLIENT_SECRET", saved);
        }
    }

    private static string AllMessages(Exception ex)
    {
        var inner = ex.InnerException is null ? string.Empty : "\n" + AllMessages(ex.InnerException);
        return ex.Message + inner;
    }

    /// <summary>Портал без секрета клиента: Authority валиден — запуск падает именно на секрете.</summary>
    private sealed class PortalFactoryWithoutSecret : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Identity:Authority", MockOidcAuthority.AuthorityUrl);
            builder.UseSetting("Portal:KeycloakBaseUrl", "http://kc");
        }
    }
}
