using System.Net;
using System.Web;
using Xunit;

namespace Demopage.Tests;

/// <summary>
/// Стенд (deploy/idp-test-appweb) запускает demopage с ASPNETCORE_ENVIRONMENT=Production — там
/// включён app.UseExceptionHandler("/Error"), а appsettings.Development.json не читается.
/// Проверяем, что и в Production аутентификация из библиотеки работает (исключение ушло бы
/// в страницу ошибки: для POST это пустой 400).
/// </summary>
public sealed class ProductionEnvironmentTests
{
    [Fact]
    public async Task Logout_In_Production_Is_Post_Only_With_Antiforgery_Token()
    {
        // форма «Выйти» в _Layout делает POST с antiforgery-токеном (аудит 01.12.2026, L2); GET больше не выходит —
        // и это 405, а не 500 через UseExceptionHandler
        using var factory = DemopageFactory.CreateProduction();
        using var client = factory.CreateClientNoRedirect();

        using var get = await client.GetAsync("/Account/Logout");
        Assert.Equal(HttpStatusCode.MethodNotAllowed, get.StatusCode);

        var cookie = await factory.SignInCookieAsync("alice");
        using var noToken = await client.SendAsync(DemopageFactory.LogoutPost(cookie));
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);

        var antiforgery = await factory.GetAntiforgeryFromPageAsync(cookie);
        using var resp = await client.SendAsync(DemopageFactory.LogoutPost(cookie, antiforgery));

        Assert.Equal(HttpStatusCode.Redirect, resp.StatusCode);
        Assert.StartsWith(MockOidcAuthority.EndSessionEndpoint, resp.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Private_Without_Session_In_Production_Redirects_To_Idp()
    {
        using var factory = DemopageFactory.CreateProduction();

        using var resp = await factory.CreateClientNoRedirect().GetAsync("/Private");

        Assert.Equal(HttpStatusCode.Redirect, resp.StatusCode);
        var query = HttpUtility.ParseQueryString(resp.Headers.Location!.Query);
        Assert.Equal("demo-api", query["client_id"]);
        Assert.Equal("http://localhost/signin-oidc", query["redirect_uri"]);
    }
}
