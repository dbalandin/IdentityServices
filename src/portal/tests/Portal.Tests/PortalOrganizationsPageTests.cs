using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Portal.Models;
using Portal.Services;

namespace Portal.Tests;

/// <summary>
/// Страница <c>/Organizations</c> (суперадмин; cookie-сессия через настоящий OIDC-вход — <see cref="FormSession"/>):
/// организации и их availableServices из Keycloak, форма создания с чекбоксами реестра известных Keycloak имён
/// и полем «Новые сервисы», изменение набора организации в два шага (выбор организации → форма с отмеченным текущим набором).
/// Локального каталога сервисов в портале нет: всё, что предлагает страница, прочитано из Keycloak.
/// Фейк общий на класс — тесты, меняющие организации, восстанавливают их.
/// </summary>
public sealed class PortalOrganizationsPageTests : IClassFixture<PortalFactory>
{
    private const string Root = "root@rulink.example"; // суперадмин: пользователь вне организаций
    private const string Alice = "alice@orga.example.com";

    private readonly PortalFactory _factory;

    public PortalOrganizationsPageTests(PortalFactory factory) => _factory = factory;

    private Task<FormSession> SignInSuperAdminAsync()
        // суперадмин — роль superadmin (аудит 01.12.2026 H2); sub = id root в фейке: сессия сверяется с Keycloak (M4)
        => FormSession.SignInAsync(_factory, Root, null, ["user", "superadmin"], [], sub: FakeKeycloakAdmin.RootId);

    private ServiceDirectory Directory => _factory.Services.GetRequiredService<ServiceDirectory>();

    [Fact]
    public async Task Page_Shows_Orgs_And_Service_Checkboxes_From_Keycloak()
    {
        // реестр имён — объединение availableServices организаций в Keycloak: новое имя у orgb появляется
        // чекбоксом в форме создания, ничего «от себя» портал не добавляет
        var orgb = _factory.FakeAdmin.Orgs["org-orgb-id"];
        _factory.FakeAdmin.Orgs["org-orgb-id"] = orgb with { Services = [.. orgb.Services, "partnerservice"] };
        try
        {
            var browser = await SignInSuperAdminAsync();
            var html = await browser.GetAsync("/Organizations");

            Assert.Equal(HttpStatusCode.OK, browser.Status);
            // таблица: availableServices организаций — атрибут Keycloak, построчно, с названиями из Data/services.yml
            var cadastralTitle = Directory.DisplayNameOf("cadastralservice");
            Assert.NotEqual("cadastralservice", cadastralTitle);                             // предусловие: запись есть в yaml
            Assert.Contains("<td>orga</td>", html);
            Assert.Contains("<td>orgb</td>", html);
            Assert.Contains($"<div>{cadastralTitle} <span class=\"muted\">(cadastralservice)</span></div>", html);

            // форма создания: чекбоксы — реестр известных Keycloak имён (отмечены по умолчанию), поле новых имён, подсказка формата
            foreach (var s in new[] { "cryptoservice", "cadastralservice", "cadastralanalyticservice", "partnerservice" })
                Assert.Contains("checked", FormSession.Input(html, "CreateServices", s) ?? "");
            Assert.Null(FormSession.Input(html, "CreateServices", "not-a-service"));
            Assert.Contains("name=\"CreateNewServices\"", html);
            Assert.Contains(ServiceName.Rule, html);
            // организация не выбрана — формы изменения (чекбоксов UpdateServices) нет
            Assert.Null(FormSession.Input(html, "UpdateServices", "cryptoservice"));
        }
        finally
        {
            _factory.FakeAdmin.Orgs["org-orgb-id"] = orgb;
        }
    }

    [Fact]
    public async Task Create_Org_With_Known_And_New_Services()
    {
        var browser = await SignInSuperAdminAsync();
        await browser.GetAsync("/Organizations");

        await browser.PostAsync("/Organizations", "Create",
        [
            ("Alias", "orgc"), ("Name", "Org C"),
            ("CreateServices", "cryptoservice"),
            ("CreateNewServices", "newservice, extra.serv_1"),
        ]);

        Assert.Equal("/Organizations", browser.Location);                        // PRG: назад на страницу
        var orgc = _factory.FakeAdmin.Orgs.Values.Single(o => o.Alias == "orgc");
        Assert.Equal("Org C", orgc.Name);
        Assert.Equal(["cryptoservice", "extra.serv_1", "newservice"], orgc.Services.OrderBy(s => s).ToList());
        try
        {
            var html = await browser.GetAsync("/Organizations");
            Assert.Contains("class=\"ok\"", html);
            Assert.DoesNotContain("class=\"err\"", html);
            Assert.Contains("Организация orgc создана (availableServices: cryptoservice, newservice, extra.serv_1).", html);
            Assert.Contains("<td>orgc</td>", html);
            // новое имя теперь знает Keycloak — предлагается чекбоксом и в таблице с названием из yaml (нет записи — имя)
            Assert.NotNull(FormSession.Input(html, "CreateServices", "newservice"));
            Assert.Contains("<div>newservice</div>", html);
        }
        finally
        {
            _factory.FakeAdmin.Orgs.TryRemove(orgc.Id, out _);
        }
    }

    [Fact]
    public async Task Update_Form_Prechecks_Org_Services_And_Replaces_Them()
    {
        var orga = _factory.FakeAdmin.Orgs["org-orga-id"];
        var browser = await SignInSuperAdminAsync();
        var html = await browser.GetAsync("/Organizations");
        Assert.Null(FormSession.Input(html, "UpdateServices", "cryptoservice")); // без выбранной организации формы нет
        try
        {
            // шаг 1: выбор организации (GET ?alias=) — форма с ОТМЕЧЕННЫМ текущим набором (набор заменяется целиком)
            html = await browser.GetAsync("/Organizations?alias=orga");
            Assert.Equal(HttpStatusCode.OK, browser.Status);
            Assert.NotNull(FormSession.Input(html, "UpdateAlias", "orga"));
            Assert.Contains("checked", FormSession.Input(html, "UpdateServices", "cryptoservice") ?? "");
            Assert.Contains("checked", FormSession.Input(html, "UpdateServices", "cadastralanalyticservice") ?? "");
            Assert.Null(FormSession.Input(html, "UpdateServices", "not-a-service"));

            // шаг 2: сохранение — только отмеченное + новые имена
            await browser.PostAsync("/Organizations", "Update",
            [
                ("UpdateAlias", "orga"),
                ("UpdateServices", "cadastralservice"),
                ("UpdateNewServices", "brandnew"),
            ]);
            Assert.Equal("/Organizations?alias=orga", Uri.UnescapeDataString(browser.Location));
            Assert.Equal(["brandnew", "cadastralservice"],
                _factory.FakeAdmin.Orgs["org-orga-id"].Services.OrderBy(s => s).ToList());

            html = await browser.GetAsync(browser.Location);
            Assert.Contains("class=\"ok\"", html);
            Assert.DoesNotContain("class=\"err\"", html);
            Assert.Contains("Организация orga: availableServices обновлены — cadastralservice, brandnew.", html);
            Assert.Contains("checked", FormSession.Input(html, "UpdateServices", "brandnew") ?? "");
            Assert.DoesNotContain("checked", FormSession.Input(html, "UpdateServices", "cryptoservice") ?? "");
        }
        finally
        {
            _factory.FakeAdmin.Orgs["org-orga-id"] = orga;
        }
    }

    [Fact]
    public async Task Create_Org_With_Tampered_Invalid_Service_Name_Shows_Red_Banner_And_Creates_Nothing()
    {
        // поле «Новые сервисы» делит по пробелам, поэтому недопустимое имя в POST может попасть только подделанным
        // значением чекбокса (такого чекбокса страница не рендерит) — сервер такое отклоняет, организация не создаётся
        var browser = await SignInSuperAdminAsync();
        await browser.GetAsync("/Organizations");

        try
        {
            await browser.PostAsync("/Organizations", "Create",
            [
                ("Alias", "orgbad"), ("Name", "Bad"), ("CreateServices", "cryptoservice"),
                ("CreateServices", "bad name"),
            ]);

            Assert.Equal("/Organizations", browser.Location);
            var html = await browser.GetAsync("/Organizations");
            Assert.Contains("class=\"err\"", html);
            Assert.DoesNotContain("class=\"ok\"", html);
            Assert.Contains("организация не прошла валидацию", html);
            Assert.Contains("недопустимое имя сервиса 'bad name'", html);
            Assert.Contains(ServiceName.Rule, html);
            Assert.DoesNotContain(_factory.FakeAdmin.Orgs.Values, o => o.Alias == "orgbad");
        }
        finally
        {
            foreach (var o in _factory.FakeAdmin.Orgs.Values.Where(o => o.Alias == "orgbad").ToList())
                _factory.FakeAdmin.Orgs.TryRemove(o.Id, out _);
        }
    }

    [Fact]
    public async Task Org_Admin_Is_Forbidden_On_Organizations_Page()
    {
        // организации — только суперадмин (роль superadmin; админ организации без неё — 403)
        var browser = await FormSession.SignInAsync(_factory, Alice, "orga", ["user", "admin"], ["orga-managers"],
            sub: _factory.FakeAdmin.User(Alice).Id);
        await browser.GetAsync("/Organizations");
        Assert.Equal(HttpStatusCode.Forbidden, browser.Status);
    }
}
