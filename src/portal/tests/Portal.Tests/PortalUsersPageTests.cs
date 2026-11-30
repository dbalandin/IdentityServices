using Microsoft.Extensions.DependencyInjection;
using System.Net;
using Xunit;

namespace Portal.Tests;

/// <summary>
/// Форма «Создать пользователя» на /Users: POST как из браузера (antiforgery, cookie-сессия настоящего OIDC-входа),
/// затем redirect → GET с TempData-баннером. Успех — только зелёная плашка с тем, что назначено (дефект 29.11:
/// Keycloak отвечает 201 Created на добавление в организацию, а клиент ждал 204 — пользователь создавался,
/// но портал показывал красную «не удалось создать … Keycloak ответил Created»); ошибка — только красная.
/// </summary>
public sealed class PortalUsersPageTests : IClassFixture<PortalFactory>
{
    private const string Alice = "alice@orga.example.com"; // админ организации orga

    private readonly PortalFactory _factory;

    public PortalUsersPageTests(PortalFactory factory) => _factory = factory;

    private Task<FormSession> SignInOrgAdminAsync()
        => FormSession.SignInAsync(_factory, Alice, "orga", ["user", "admin"], ["orga-managers"], sub: "sub-alice-users");

    [Fact]
    public async Task Create_User_Form_Shows_Green_Banner_And_Creates_User()
    {
        var browser = await SignInOrgAdminAsync();
        await browser.GetAsync("/Users");

        await browser.PostAsync("/Users", "Create",
        [
            ("Email", "New.User@orga.example.com"),   // нормализуется в нижний регистр
            ("FirstName", "New"), ("LastName", "User"),
            ("Role", "auditor"),
            ("SelectedGroups", "orga-team-a"),
            ("SelectedServices", "cryptoservice"), ("SelectedServices", "cadastralservice"),
            ("Password", "temporary-Passw0rd"),
        ]);

        Assert.Equal("/Users", browser.Location);                                // PRG: назад на список
        var html = await browser.GetAsync("/Users");
        Assert.Equal(HttpStatusCode.OK, browser.Status);
        Assert.Contains("class=\"ok\"", html);                                  // зелёная плашка
        Assert.DoesNotContain("class=\"err\"", html);                           // и никакой красной
        Assert.Contains("Пользователь new.user@orga.example.com создан", html);
        Assert.Contains("Роль: auditor; группы: orga-team-a; сервисы: cryptoservice, cadastralservice.", html);
        Assert.Contains("Установлен временный пароль", html);

        var created = _factory.FakeAdmin.User("new.user@orga.example.com");
        Assert.Equal("org-orga-id", created.OrgId);                              // член orga — тот самый шаг с 201 Created
        Assert.Equal(["auditor", "user"], created.Roles.OrderBy(r => r).ToList());
        Assert.Equal(["group-orga-team-a-id"], created.GroupIds.ToList());
        Assert.Equal("cryptoservice cadastralservice", created.ServicesAttr);
        Assert.True(created.PasswordTemporary);
    }

    [Fact]
    public async Task Create_User_Without_Password_And_Assignments_Hints_Next_Step()
    {
        var browser = await SignInOrgAdminAsync();
        await browser.GetAsync("/Users");

        await browser.PostAsync("/Users", "Create",
        [
            ("Email", "nopwd@orga.example.com"), ("Role", "user"),
        ]);
        var html = await browser.GetAsync("/Users");

        Assert.Contains("class=\"ok\"", html);
        Assert.DoesNotContain("class=\"err\"", html);
        Assert.Contains("Роль: user; группы: —; сервисы: —.", html);
        Assert.Contains("Пароль не задан — задайте его на странице пользователя", html);

        var created = _factory.FakeAdmin.User("nopwd@orga.example.com");
        Assert.Equal("org-orga-id", created.OrgId);
        Assert.False(created.PasswordSet);
        Assert.False(created.PasswordTemporary);
    }

    [Fact]
    public async Task Create_User_Form_Service_Checkboxes_Come_From_Keycloak_With_Titles()
    {
        // чекбоксы «Сервисы» — атрибут организации availableServices в Keycloak (task-12), списком в столбик;
        // надпись — title из Data/services.yml (нет записи — значение атрибута); список не ограничен ServiceCatalog:
        // someservice (вне каталога) выбирается, cadastralanalyticservice (убран из orga) отсутствует
        var orga = _factory.FakeAdmin.Orgs["org-orga-id"];
        _factory.FakeAdmin.Orgs["org-orga-id"] = orga with { Services = ["cryptoservice", "cadastralservice", "someservice"] };
        try
        {
            var browser = await SignInOrgAdminAsync();
            var html = await browser.GetAsync("/Users");

            Assert.Equal(HttpStatusCode.OK, browser.Status);
            Assert.Contains("availableServices организации из Keycloak:", html);
            Assert.Contains("class=\"checks column\"", html);                                  // список — в столбик
            // название берётся из Data/services.yml (файл ведёт владелец — ожидание из того же справочника через DI)
            var directory = _factory.Services.GetRequiredService<ServiceDirectory>();
            var cadastralTitle = directory.DisplayNameOf("cadastralservice");
            Assert.NotEqual("cadastralservice", cadastralTitle);                                 // предусловие: запись есть в yaml
            Assert.Contains($"/> {cadastralTitle} <span class=\"muted\">(cadastralservice)</span></label>", html); // title + имя
            Assert.Contains("value=\"someservice\" /> someservice</label>", html);            // нет записи в yaml — значение атрибута
            Assert.NotNull(FormSession.Input(html, "SelectedServices", "cryptoservice"));
            Assert.Null(FormSession.Input(html, "SelectedServices", "cadastralanalyticservice")); // не входит в availableServices
            Assert.Contains($"<div>{cadastralTitle} <span class=\"muted\">(cadastralservice)</span></div>", html); // таблица: сервисы bob с названиями, построчно

            // подделанный чекбокс (сервис вне набора организации) — красная плашка, ничего не создано
            await browser.PostAsync("/Users", "Create",
            [
                ("Email", "svc@orga.example.com"), ("Role", "user"),
                ("SelectedServices", "cadastralanalyticservice"), ("Password", "temporary-Passw0rd"),
            ]);
            Assert.Equal("/Users", browser.Location);
            html = await browser.GetAsync("/Users");
            Assert.Contains("class=\"err\"", html);
            Assert.Contains("вне availableServices организации orga: cadastralanalyticservice", html);
            Assert.DoesNotContain(_factory.FakeAdmin.Users.Values, u => u.Username == "svc@orga.example.com");

            // сервис из Keycloak вне каталога ServiceCatalog — назначается. Новая сессия: FormSession не переносит
            // удаление TempData-cookie, поэтому красная плашка первого POST иначе «доживёт» до следующего GET
            browser = await SignInOrgAdminAsync();
            await browser.GetAsync("/Users");
            await browser.PostAsync("/Users", "Create",
            [
                ("Email", "svc@orga.example.com"), ("Role", "user"),
                ("SelectedServices", "someservice"), ("SelectedServices", "cadastralservice"),
                ("Password", "temporary-Passw0rd"),
            ]);
            Assert.Equal("/Users", browser.Location);
            html = await browser.GetAsync("/Users");
            Assert.Contains("class=\"ok\"", html);
            Assert.DoesNotContain("class=\"err\"", html);
            Assert.Contains("сервисы: someservice, cadastralservice.", html);                // плашка — значения атрибута
            var created = _factory.FakeAdmin.User("svc@orga.example.com");
            Assert.Equal("someservice cadastralservice", created.ServicesAttr);
            Assert.Equal("org-orga-id", created.OrgId);
        }
        finally
        {
            _factory.FakeAdmin.Orgs["org-orga-id"] = orga;
            var created = _factory.FakeAdmin.Users.Values.FirstOrDefault(u => u.Username == "svc@orga.example.com");
            if (created is not null) _factory.FakeAdmin.Users.TryRemove(created.Id, out _);
        }
    }

    [Fact]
    public async Task Create_User_With_Existing_Email_Shows_Red_Banner_Only()
    {
        var browser = await SignInOrgAdminAsync();
        await browser.GetAsync("/Users");
        var before = _factory.FakeAdmin.Users.Count;

        await browser.PostAsync("/Users", "Create",
        [
            ("Email", "bob@orga.example.com"), ("Role", "user"), ("Password", "temporary-Passw0rd"),
        ]);
        Assert.Equal("/Users", browser.Location);
        var html = await browser.GetAsync("/Users");

        Assert.Contains("class=\"err\"", html);
        Assert.DoesNotContain("class=\"ok\"", html);
        Assert.Contains("уже существует", html);
        Assert.Equal(before, _factory.FakeAdmin.Users.Count);                    // ничего не создано
    }
}
