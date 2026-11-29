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
