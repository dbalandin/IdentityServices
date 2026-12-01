using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Portal.Services;

namespace Portal.Tests;

/// <summary>
/// Cookie-сессия портала (аудит безопасности 01.12.2026, M4): в тестах <c>Portal:SessionCheckInterval = 0</c> — сессия
/// сверяется с Keycloak на каждом запросе (<see cref="SessionValidator"/>: пользователь существует и включён, состоит
/// в организации из клейма, прикладные роли не менялись). Иначе сессия завершается, как при истечении cookie.
/// Атрибуты cookie: Secure (всегда, не только за HTTPS-прокси), HttpOnly, SameSite=Lax, срок — Identity:CookieLifetime.
/// </summary>
public sealed class PortalSessionTests : IClassFixture<PortalFactory>
{
    private const string Alice = "alice@orga.example.com";
    private const string SessionCookieName = "rulink_idp";

    private readonly PortalFactory _factory;

    public PortalSessionTests(PortalFactory factory) => _factory = factory;

    private FakeKeycloakAdmin.FakeUser AliceUser => _factory.FakeAdmin.User(Alice);

    private async Task<FormSession> SignInAsync()
        => await FormSession.SignInAsync(_factory, Alice, "orga", ["user", "admin"], ["orga-managers"], sub: AliceUser.Id, path: "/Users");

    [Fact]
    public async Task Session_Is_Terminated_When_User_Is_Disabled_In_Keycloak()
    {
        var browser = await SignInAsync();
        await browser.GetAsync("/Users");
        Assert.Equal(HttpStatusCode.OK, browser.Status);

        AliceUser.Enabled = false; // блокировка в Keycloak (консоль / другой админ)
        try
        {
            await browser.GetAsync("/Users");
            Assert.Equal(HttpStatusCode.Redirect, browser.Status);         // anonymous → логин
            Assert.StartsWith(MockOidcAuthority.AuthorizationEndpoint, browser.Location);
            Assert.StartsWith(SessionCookieName + "=", browser.DeletedSessionCookie ?? ""); // cookie удалена
        }
        finally
        {
            AliceUser.Enabled = true;
        }
    }

    [Fact]
    public async Task Session_Is_Terminated_When_User_Is_Removed_From_Organization()
    {
        var browser = await SignInAsync();
        await browser.GetAsync("/Users");
        Assert.Equal(HttpStatusCode.OK, browser.Status);

        var id = AliceUser.Id;
        var original = _factory.FakeAdmin.Users[id];
        _factory.FakeAdmin.Users[id] = original with { OrgId = "org-orgb-id" }; // исключили из orga
        try
        {
            await browser.GetAsync("/Users");
            Assert.Equal(HttpStatusCode.Redirect, browser.Status);
        }
        finally
        {
            _factory.FakeAdmin.Users[id] = original;
        }
    }

    [Fact]
    public async Task Session_Is_Terminated_When_Admin_Role_Is_Revoked()
    {
        // сняли роль admin в Keycloak — клеймы в cookie устарели; сессия завершается, при новом входе /Users уже 403
        var browser = await SignInAsync();
        await browser.GetAsync("/Users");
        Assert.Equal(HttpStatusCode.OK, browser.Status);

        AliceUser.Roles.Remove("admin");
        try
        {
            await browser.GetAsync("/Users");
            Assert.Equal(HttpStatusCode.Redirect, browser.Status);

            // новый вход — уже без admin: политика OrgAdmin не проходит
            var again = await FormSession.SignInAsync(_factory, Alice, "orga", ["user"], ["orga-managers"], sub: AliceUser.Id, path: "/Users");
            await again.GetAsync("/Users");
            Assert.Equal(HttpStatusCode.Forbidden, again.Status);
        }
        finally
        {
            AliceUser.Roles.Add("admin");
        }
    }

    [Fact]
    public async Task Session_Survives_When_Keycloak_Admin_Rest_Is_Unavailable()
    {
        // недоступность Admin REST — не причина рвать сессию (доступность): предупреждение в лог, проверка позже
        var browser = await SignInAsync();
        await browser.GetAsync("/Users");
        Assert.Equal(HttpStatusCode.OK, browser.Status);

        _factory.FakeAdmin.FailOn = r => r.Method == HttpMethod.Get && r.RequestUri!.AbsolutePath.EndsWith("/users/" + AliceUser.Id, StringComparison.Ordinal);
        try
        {
            await browser.GetAsync("/Index"); // обзорная страница не зависит от Admin REST для своих сервисов? — зависит; всё равно сессия жива
            Assert.NotEqual(HttpStatusCode.Redirect, browser.Status);
            var cookies = browser.CookieHeader;
            Assert.Contains(SessionCookieName + "=", cookies);
        }
        finally
        {
            _factory.FakeAdmin.FailOn = null;
        }
    }

    [Fact]
    public async Task Session_Cookie_Is_Secure_HttpOnly_Lax_And_Lives_Two_Hours()
    {
        // аудит 01.12.2026 M4: SecurePolicy.Always (в тесте запрос http://localhost — атрибут secure всё равно ставится),
        // HttpOnly, SameSite=Lax; срок — Identity:CookieLifetime = 02:00:00 (appsettings.json), sliding
        var cookie = await _factory.SignInWithAuthorizationCodeAsync(nonce =>
        {
            var sub = AliceUser.Id;
            return (_factory.Authority.IssueToken(MockOidcAuthority.IdTokenClaims(Alice, nonce, sub, ["orga-managers"]),
                        audience: MockOidcAuthority.PortalClientId),
                    _factory.Authority.IssueToken(TestTokens.Build(Alice, "orga", ["user", "admin"], ["orga-managers"], sub: sub),
                        audience: MockOidcAuthority.PortalClientId));
        }, path: "/Index");

        Assert.NotEmpty(_factory.LastCallbackSetCookies);
        var session = Assert.Single(_factory.LastCallbackSetCookies, c => c.StartsWith("rulink_idp", StringComparison.Ordinal)); // сессия может быть чанками (rulink_idpC1…)
        Assert.Contains(";", session); // есть атрибуты
        var attributes = session.Split(';').Skip(1).Select(a => a.Trim().ToLowerInvariant()).ToList();
        Assert.Contains("secure", attributes);
        Assert.Contains("httponly", attributes);
        Assert.Contains("samesite=lax", attributes);

        // cookie сессии непостоянная (без expires — закрывается с браузером), срок жизни tickets — в зашифрованном тикете:
        // Identity:CookieLifetime = 02:00:00 из appsettings.json (было 8 ч по умолчанию библиотеки), sliding
        Assert.DoesNotContain(attributes, a => a.StartsWith("expires="));
        Assert.Equal(TimeSpan.FromHours(2), _factory.Services.GetRequiredService<IdentityService.IdentityConfiguration>().CookieLifetime);

        // cookie работает и на http-запросе TestServer (браузер с secure отправит её только по HTTPS — на стенде за nginx)
        using var resp = await _factory.CreateClientNoRedirect().SendAsync(
            PortalFactory.WithCookie(new HttpRequestMessage(HttpMethod.Get, "/Index"), cookie));
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    [Fact]
    public async Task Within_The_Check_Interval_The_Session_Is_Not_Revalidated()
    {
        // интервал по умолчанию (10 минут): блокировка в Keycloak действует не мгновенно, а при следующей проверке —
        // компромисс «нагрузка на Admin REST ↔ скорость отзыва»; срок cookie при этом ограничивает окно сверху
        using var factory = _factory.WithWebHostBuilder(b => b.UseSetting("Portal:SessionCheckInterval", "00:10:00"));
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });

        (string IdToken, string AccessToken) Tokens(string nonce)
        {
            var sub = AliceUser.Id;
            return (_factory.Authority.IssueToken(MockOidcAuthority.IdTokenClaims(Alice, nonce, sub, ["orga-managers"]),
                        audience: MockOidcAuthority.PortalClientId),
                    _factory.Authority.IssueToken(TestTokens.Build(Alice, "orga", ["user", "admin"], ["orga-managers"], sub: sub),
                        audience: MockOidcAuthority.PortalClientId));
        }

        using var challenge = await client.GetAsync("/Index");
        var query = System.Web.HttpUtility.ParseQueryString(challenge.Headers.Location!.Query);
        var challengeCookies = PortalFactory.CookieHeader(challenge);
        _factory.Authority.CodeGrant = _ => Tokens(query["nonce"]!); // nonce — из запроса авторизации, как PortalFactory
        using var callback = await client.SendAsync(PortalFactory.WithCookie(
            new HttpRequestMessage(HttpMethod.Get, $"/signin-oidc?code=test-auth-code&state={Uri.EscapeDataString(query["state"]!)}"),
            challengeCookies));
        var cookie = PortalFactory.CookieHeader(callback);

        // первый запрос после входа проверяет сессию (метка времени ещё не стоит) — пользователь ещё включён
        using (var first = await client.SendAsync(PortalFactory.WithCookie(new HttpRequestMessage(HttpMethod.Get, "/Index"), cookie)))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            cookie = PortalFactory.CookieHeader(first) is { Length: > 0 } renewed ? renewed : cookie; // ShouldRenew → новая cookie с меткой
        }

        AliceUser.Enabled = false;
        try
        {
            using var resp = await client.SendAsync(PortalFactory.WithCookie(new HttpRequestMessage(HttpMethod.Get, "/Index"), cookie));
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode); // в пределах интервала — без проверки, сессия жива
        }
        finally
        {
            AliceUser.Enabled = true;
        }
    }
}
