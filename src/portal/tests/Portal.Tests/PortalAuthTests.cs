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
    private const string Root = "root@rulink.example";     // суперадмин — вне организаций, роль superadmin (аудит 01.12.2026 H2)
    private const string SessionCookieName = "rulink_idp"; // CookieName библиотеки (appsettings его не переопределяет)

    private readonly PortalFactory _factory;

    public PortalAuthTests(PortalFactory factory) => _factory = factory;

    /// <summary>
    /// Пара токенов ответа token endpoint для пользователя: ID-токен — как у Keycloak без id.token.claim
    /// у мапперов realm (профиль + groups), access-токен — весь контракт (roles, organization, services).
    /// <paramref name="sub"/> — id пользователя в фейке Admin REST: сессия проверяется по Keycloak на каждом запросе.
    /// </summary>
    private (string IdToken, string AccessToken) Tokens(string nonce, string email, string? organization,
        string[] roles, string[] groups, string? sub = null)
    {
        sub ??= _factory.FakeAdmin.Users.Values.FirstOrDefault(u => u.Username == email)?.Id ?? Guid.NewGuid().ToString();
        return (_factory.Authority.IssueToken(MockOidcAuthority.IdTokenClaims(email, nonce, sub, groups),
                    audience: MockOidcAuthority.PortalClientId),
                _factory.Authority.IssueToken(TestTokens.Build(email, organization, roles, groups, sub: sub),
                    audience: MockOidcAuthority.PortalClientId));
    }

    private async Task<string> SignInOrgAdminAsync()
        => await _factory.SignInWithAuthorizationCodeAsync(
            nonce => Tokens(nonce, Alice, "orga", ["user", "admin"], ["orga-managers"]), path: "/Users");

    private async Task<string> SignInSuperAdminAsync(string path = "/Organizations")
        => await _factory.SignInWithAuthorizationCodeAsync(
            nonce => Tokens(nonce, Root, null, ["user", "superadmin"], []), path: path);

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
        // суперадмин — ЯВНАЯ роль superadmin (аудит 01.12.2026 H2, fail-closed), а не «пользователь вне организаций»
        var cookie = await SignInSuperAdminAsync();

        using var client = _factory.CreateClientNoRedirect();
        using var users = await client.SendAsync(
            PortalFactory.WithCookie(new HttpRequestMessage(HttpMethod.Get, "/Users"), cookie));
        using var orgs = await client.SendAsync(
            PortalFactory.WithCookie(new HttpRequestMessage(HttpMethod.Get, "/Organizations"), cookie));

        // аутентифицирован cookie-сессией, но без роли admin и клейма organization → OrgAdmin не пройдена:
        // Forbid диспетчера для UI — 403 без редиректа
        Assert.Equal(HttpStatusCode.Forbidden, users.StatusCode);
        // SuperAdmin — роль superadmin
        Assert.Equal(HttpStatusCode.OK, orgs.StatusCode);
    }

    [Fact]
    public async Task User_Without_Organization_Is_Not_SuperAdmin_Unless_Has_The_Role()
    {
        // прежнее правило «аутентифицирован вне организаций» пропускало любого пользователя без клейма organization
        // (созданного в Keycloak мимо портала, исключённого из организации, токен client_credentials) — теперь 403
        const string orphan = "orphan@rulink.example";
        var orphanId = $"user-{Guid.NewGuid():N}";
        _factory.FakeAdmin.Users[orphanId] = new(orphanId, orphan, "Orphan", "User", OrgId: "",
            Roles: ["user"], GroupIds: [], ServicesAttr: ""); // есть в Keycloak (сессия сверяется с ним), но вне организаций
        try
        {
            var cookie = await _factory.SignInWithAuthorizationCodeAsync(
                nonce => Tokens(nonce, orphan, null, ["user"], [], sub: orphanId), path: "/Organizations");

            using var client = _factory.CreateClientNoRedirect();
            using var orgs = await client.SendAsync(
                PortalFactory.WithCookie(new HttpRequestMessage(HttpMethod.Get, "/Organizations"), cookie));
            using var me = await client.SendAsync(
                PortalFactory.WithCookie(new HttpRequestMessage(HttpMethod.Get, "/Index"), cookie));

            Assert.Equal(HttpStatusCode.Forbidden, orgs.StatusCode);
            Assert.Equal(HttpStatusCode.OK, me.StatusCode); // обычный пользователь — обзорная страница доступна
            Assert.DoesNotContain("href=\"/Organizations\"", await me.Content.ReadAsStringAsync()); // и ссылки на организации нет
        }
        finally
        {
            _factory.FakeAdmin.Users.TryRemove(orphanId, out _);
        }
    }

    [Fact]
    public async Task Forged_Oidc_Callback_Is_400_Not_500()
    {
        // аудит 01.12.2026 L8: /signin-oidc с мусорными code/state — 400 с пояснением, а не 500 + ERROR в логе
        using var client = _factory.CreateClientNoRedirect();
        using var resp = await client.GetAsync("/signin-oidc?code=forged&state=forged");

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        var html = await resp.Content.ReadAsStringAsync();
        Assert.Contains("Вход не завершён", html);
        Assert.DoesNotContain("Exception", html);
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
        // выход — только POST с antiforgery-токеном формы из _Layout (аудит 01.12.2026 L2)
        var browser = await FormSession.SignInAsync(_factory, Alice, "orga", ["user", "admin"], ["orga-managers"],
            sub: _factory.FakeAdmin.User(Alice).Id, path: "/Users");
        await browser.GetAsync("/Users"); // форма выхода в шапке → токен

        await browser.PostLogoutAsync();
        var location = browser.Location;

        Assert.Equal(HttpStatusCode.Redirect, browser.Status);
        // сессия завершается на стороне Keycloak: редирект на end_session_endpoint сохраняется
        // (прежняя страница /Logout перезаписывала его локальным Redirect("/"))
        Assert.StartsWith(PortalFactory.IdpLogoutEndpoint, location);
        // SaveTokens=false → id_token_hint в сессии нет; клиент для post-logout редиректа передаётся явно
        Assert.DoesNotContain("id_token_hint=", location);
        Assert.Contains("client_id=portal", location);
        Assert.Contains("post_logout_redirect_uri=http%3A%2F%2Flocalhost%2Fsignout-callback-oidc", location); // колбэк обработчика → возврат на «/»

        Assert.StartsWith(SessionCookieName + "=", browser.DeletedSessionCookie); // cookie сессии удаляется
        Assert.Contains("expires=", browser.DeletedSessionCookie);
    }

    [Fact]
    public async Task Logout_Is_Post_Only_And_Requires_Antiforgery_Token()
    {
        // аудит 01.12.2026 L2: GET-выход позволял завершить чужую сессию картинкой/ссылкой с любого сайта
        using var client = _factory.CreateClientNoRedirect();

        using var get = await client.GetAsync("/Account/Logout");
        Assert.Equal(HttpStatusCode.MethodNotAllowed, get.StatusCode);

        var browser = await FormSession.SignInAsync(_factory, Alice, "orga", ["user", "admin"], ["orga-managers"],
            sub: _factory.FakeAdmin.User(Alice).Id, path: "/Users");
        await browser.GetAsync("/Users");
        await browser.PostLogoutAsync(withToken: false);
        Assert.Equal(HttpStatusCode.BadRequest, browser.Status);

        // сессия при этом жива
        var html = await browser.GetAsync("/Users");
        Assert.Equal(HttpStatusCode.OK, browser.Status);
        Assert.Contains(Alice, html);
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

    [Fact]
    public async Task Layout_Has_No_Inline_Scripts_And_Styles_And_Links_Static_Assets()
    {
        // аудит 01.12.2026 M7: стили и скрипты — статические файлы (CSP default-src 'self' в nginx)
        var browser = await FormSession.SignInAsync(_factory, Alice, "orga", ["user", "admin"], ["orga-managers"],
            sub: _factory.FakeAdmin.User(Alice).Id, path: "/Users");
        var html = await browser.GetAsync("/Users");

        Assert.Equal(HttpStatusCode.OK, browser.Status);
        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("<style>", html);
        Assert.DoesNotContain("style=\"", html);
        Assert.DoesNotContain(" onsubmit=\"", html);
        Assert.Contains("href=\"/css/portal.css?v=", html);
        Assert.Contains("src=\"/js/portal.js?v=", html);

        using var css = await _factory.CreateClient().GetAsync("/css/portal.css");
        using var js = await _factory.CreateClient().GetAsync("/js/portal.js");
        Assert.Equal(HttpStatusCode.OK, css.StatusCode);
        Assert.Equal(HttpStatusCode.OK, js.StatusCode);
        Assert.Contains("form[data-confirm]", await js.Content.ReadAsStringAsync());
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
