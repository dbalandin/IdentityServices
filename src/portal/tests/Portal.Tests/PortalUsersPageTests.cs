using Microsoft.Extensions.DependencyInjection;
using System.Net;
using Xunit;
using Portal.Models;
using Portal.Services;

namespace Portal.Tests;

/// <summary>
/// Форма «Создать пользователя» на /Users: POST как из браузера (antiforgery, cookie-сессия настоящего OIDC-входа),
/// затем redirect → GET с TempData-баннером. Успех — только зелёная плашка с тем, что назначено (дефект 29.11:
/// Keycloak отвечает 201 Created на добавление в организацию, а клиент ждал 204 — пользователь создавался,
/// но портал показывал красную «не удалось создать … Keycloak ответил Created»); ошибка — только красная.
/// Каждый новый пользователь получает личную группу <c>&lt;org&gt;-&lt;username&gt;_&lt;domain&gt;</c> и включается в неё.
/// Фейк общий на класс: тесты удаляют созданных пользователей с личними группами.
/// </summary>
public sealed class PortalUsersPageTests : IClassFixture<PortalFactory>
{
    private const string Alice = "alice@orga.example.com"; // админ организации orga

    private readonly PortalFactory _factory;

    public PortalUsersPageTests(PortalFactory factory) => _factory = factory;

    private Task<FormSession> SignInOrgAdminAsync()
        // sub = id пользователя Keycloak (фейк): сессия проверяется по Keycloak на каждом запросе (аудит 01.12.2026 M4)
        => FormSession.SignInAsync(_factory, Alice, "orga", ["user", "admin"], ["orga-managers"], sub: _factory.FakeAdmin.User(Alice).Id);

    /// <summary>Имена групп пользователя в фейке.</summary>
    private List<string> GroupNames(FakeKeycloakAdmin.FakeUser user)
        => user.GroupIds.Select(id => _factory.FakeAdmin.Groups[id].Name).OrderBy(n => n, StringComparer.Ordinal).ToList();

    /// <summary>Удалить созданного тестом пользователя вместе с его личной группой (фейк общий на класс).</summary>
    private void Cleanup(params string[] emails)
    {
        foreach (var email in emails)
        {
            var user = _factory.FakeAdmin.Users.Values.FirstOrDefault(u => u.Username == email);
            if (user is not null) _factory.FakeAdmin.Users.TryRemove(user.Id, out _);
            var personal = Portal.Services.PortalAdminService.PersonalGroupName("orga", email);
            foreach (var g in _factory.FakeAdmin.Groups.Values.Where(g => g.Name == personal).ToList())
                _factory.FakeAdmin.Groups.TryRemove(g.Id, out _);
        }
    }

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
        try
        {
            Assert.Equal("/Users", browser.Location);                                // PRG: назад на список
            var html = await browser.GetAsync("/Users");
            Assert.Equal(HttpStatusCode.OK, browser.Status);
            Assert.Contains("class=\"ok\"", html);                                  // зелёная плашка
            Assert.DoesNotContain("class=\"err\"", html);                           // и никакой красной
            Assert.Contains("Пользователь new.user@orga.example.com создан", html);
            // в плашке — и выбранная группа, и личная (имя из email: <org>-<username>_<domain>)
            Assert.Contains("Роль: auditor; группы: orga-new.user_orga.example.com (личная), orga-team-a; " +
                            "сервисы: cryptoservice, cadastralservice.", html);
            Assert.Contains("Установлен временный пароль", html);

            var created = _factory.FakeAdmin.User("new.user@orga.example.com");
            Assert.Equal("org-orga-id", created.OrgId);                              // член orga — тот самый шаг с 201 Created
            Assert.Equal(["auditor", "user"], created.Roles.OrderBy(r => r).ToList());
            Assert.Equal(["orga-new.user_orga.example.com", "orga-team-a"], GroupNames(created));
            Assert.Equal("cryptoservice cadastralservice", created.ServicesAttr);
            Assert.True(created.PasswordTemporary);                                 // «Изменить при входе» — по умолчанию
        }
        finally
        {
            Cleanup("new.user@orga.example.com");
        }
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
        try
        {
            var html = await browser.GetAsync("/Users");

            Assert.Contains("class=\"ok\"", html);
            Assert.DoesNotContain("class=\"err\"", html);
            Assert.Contains("Роль: user; группы: orga-nopwd_orga.example.com (личная); сервисы: —.", html); // личная группа — всегда
            Assert.Contains("Пароль не задан — задайте его на странице пользователя", html);

            var created = _factory.FakeAdmin.User("nopwd@orga.example.com");
            Assert.Equal("org-orga-id", created.OrgId);
            Assert.Equal(["orga-nopwd_orga.example.com"], GroupNames(created));
            Assert.False(created.PasswordSet);
            Assert.False(created.PasswordTemporary);
        }
        finally
        {
            Cleanup("nopwd@orga.example.com");
        }
    }

    [Fact]
    public async Task Create_User_Form_Has_Service_And_Password_Sections()
    {
        // разделы формы: «Доступные сервисы» (чекбоксы — availableServices организации из Keycloak) и «Пароль»;
        // в разделе пароля два взаимоисключающих флага: «Изменить при входе» (отмечен) и «Запретить смену пароля» (нет)
        var browser = await SignInOrgAdminAsync();
        var html = await browser.GetAsync("/Users");

        Assert.Equal(HttpStatusCode.OK, browser.Status);
        Assert.Contains("<legend>Доступные сервисы</legend>", html);
        Assert.DoesNotContain("Сервисы (availableServices", html);
        Assert.Contains("<legend>Пароль</legend>", html);
        Assert.Contains("<label for=\"Password\">Пароль</label>", html);
        Assert.DoesNotContain("Временный пароль", html);

        Assert.Contains("checked=\"checked\"", FormSession.Input(html, "ChangeAtNextLogin", "true")!);
        Assert.DoesNotContain("checked=\"checked\"", FormSession.Input(html, "PasswordChangeDisabled", "true")!);
        // рядом с каждым чекбоксом — скрытый input «false»: заблокированный чекбокс в форму не попадает, значение всё равно придёт
        Assert.NotNull(FormSession.Input(html, "ChangeAtNextLogin", "false"));
        Assert.NotNull(FormSession.Input(html, "PasswordChangeDisabled", "false"));
        // отмеченный флаг блокирует второй (заблокированный чекбокс в форму не отправляется) — внешний скрипт
        // wwwroot/js/portal.js (аудит 01.12.2026 M7: без инлайн-<script>, чтобы работала CSP); сервер проверяет то же самое
        Assert.Contains("src=\"/js/portal.js?v=", html);
        Assert.Contains("id=\"ChangeAtNextLogin\"", html);
        Assert.Contains("id=\"PasswordChangeDisabled\"", html);
        Assert.DoesNotContain("<script>", html);
    }

    [Fact]
    public async Task Create_User_With_PasswordChangeDisabled_Saves_Flag_And_Permanent_Password()
    {
        // «Запретить смену пароля»: чекбокс «Изменить при входе» при этом заблокирован и в форму не идёт;
        // признак — атрибут пользователя passwordChangeDisabled, пароль постоянный (без UPDATE_PASSWORD)
        var browser = await SignInOrgAdminAsync();
        await browser.GetAsync("/Users");

        await browser.PostAsync("/Users", "Create",
        [
            ("Email", "locked@orga.example.com"), ("Role", "user"),
            ("Password", "temporary-Passw0rd"),
            ("ChangeAtNextLogin", "false"),      // скрытый input чекбокса: сам заблокированный чекбокс браузер не отправляет
            ("PasswordChangeDisabled", "true"),
        ]);
        try
        {
            Assert.Equal("/Users", browser.Location);
            var html = await browser.GetAsync("/Users");
            Assert.Contains("class=\"ok\"", html);
            Assert.DoesNotContain("class=\"err\"", html);
            Assert.Contains("Пароль установлен. Признак «запретить смену пароля» сохранён", html);

            var created = _factory.FakeAdmin.User("locked@orga.example.com");
            Assert.True(created.PasswordChangeDisabled);
            Assert.True(created.PasswordSet);
            Assert.False(created.PasswordTemporary);
        }
        finally
        {
            Cleanup("locked@orga.example.com");
        }
    }

    [Fact]
    public async Task Create_User_With_Both_Password_Flags_Shows_Red_Banner_And_Creates_Nothing()
    {
        // подделанный запрос с обоими флагами (в UI так нельзя): сервер отклоняет до первой записи —
        // ни пользователя, ни личной группы
        var browser = await SignInOrgAdminAsync();
        await browser.GetAsync("/Users");

        await browser.PostAsync("/Users", "Create",
        [
            ("Email", "both@orga.example.com"), ("Role", "user"),
            ("Password", "temporary-Passw0rd"),
            ("ChangeAtNextLogin", "true"), ("PasswordChangeDisabled", "true"),
        ]);
        Assert.Equal("/Users", browser.Location);
        var html = await browser.GetAsync("/Users");

        Assert.Contains("class=\"err\"", html);
        Assert.Contains("вместе не выбираются", html);
        Assert.DoesNotContain("class=\"ok\"", html);
        Assert.DoesNotContain(_factory.FakeAdmin.Users.Values, u => u.Username == "both@orga.example.com");
        Assert.DoesNotContain(_factory.FakeAdmin.Groups.Values, g => g.Name == "orga-both_orga.example.com");
    }

    [Fact]
    public async Task Create_User_Form_Service_Checkboxes_Come_From_Keycloak_With_Titles()
    {
        // чекбоксы «Доступные сервисы» — атрибут организации availableServices в Keycloak (task-12), списком в столбик;
        // надпись — title из Data/services.yml (нет записи — значение атрибута): someservice (имя, которое знает только
        // Keycloak) выбирается, cadastralanalyticservice (убран из orga) отсутствует
        var orga = _factory.FakeAdmin.Orgs["org-orga-id"];
        _factory.FakeAdmin.Orgs["org-orga-id"] = orga with { Services = ["cryptoservice", "cadastralservice", "someservice"] };
        try
        {
            var browser = await SignInOrgAdminAsync();
            var html = await browser.GetAsync("/Users");

            Assert.Equal(HttpStatusCode.OK, browser.Status);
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

            // сервис, известный только Keycloak, — назначается. Новая сессия: FormSession не переносит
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
            Cleanup("svc@orga.example.com");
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
        Assert.DoesNotContain(_factory.FakeAdmin.Groups.Values, g => g.Name == "orga-bob_orga.example.com"); // и личная группа тоже
    }
}
