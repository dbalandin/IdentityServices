using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Text.RegularExpressions;
using Xunit;
using Portal.Services;

namespace Portal.Tests;

/// <summary>
/// Страница пользователя <c>/Users/{id}</c> (кнопка «редактировать» в списке /Users): cookie-сессия через
/// настоящий OIDC-вход (<see cref="FormSession"/>), GET с данными пользователя, POST «Сохранить» — профиль,
/// роль, группы и сервисы одним запросом (тот же PortalAdminService, что и <c>PUT /api/users/{id}</c>),
/// «Установить пароль», org-изоляция (пользователь другой организации → 403).
/// Формы отправляются как из браузера: antiforgery-cookie и поле <c>__RequestVerificationToken</c>,
/// выданные при GET; TempData-баннеры идут через cookie, поэтому цепочка redirect → GET тоже проверяется.
/// Фейк общий на класс: каждый тест работает со «своим» пользователем (bob — чтение, carol — сохранение,
/// alice — ошибка валидации, dave — чужая организация), порядок тестов не важен.
/// </summary>
public sealed class PortalUserEditPageTests : IClassFixture<PortalFactory>
{
    private const string Alice = "alice@orga.example.com"; // админ организации orga

    private static readonly Regex EditLinks = new(@"href=""(/Users/[^""]+)""", RegexOptions.Compiled);
    private static readonly Regex InputTag = new(@"<input\b[^>]*>", RegexOptions.Compiled);

    private readonly PortalFactory _factory;

    public PortalUserEditPageTests(PortalFactory factory) => _factory = factory;

    private FakeKeycloakAdmin.FakeUser Bob => _factory.FakeAdmin.User("bob@orga.example.com");
    private FakeKeycloakAdmin.FakeUser Carol => _factory.FakeAdmin.User("carol@orga.example.com");
    private FakeKeycloakAdmin.FakeUser Dave => _factory.FakeAdmin.User("dave@orgb.example.com");

    private Task<FormSession> SignInOrgAdminAsync()
        // sub в токенах = id пользователя Keycloak: совпадает с alice в фейке — страница видит IsSelf
        => FormSession.SignInAsync(_factory, Alice, "orga", ["user", "admin"], ["orga-managers"],
            sub: _factory.FakeAdmin.User(Alice).Id, path: "/Users");

    /// <summary>Ссылка на страницу пользователя из HTML списка (id в href может быть закодирован — сверяем после декодирования).</summary>
    private static string EditHref(string usersPageHtml, string userId)
        => EditLinks.Matches(usersPageHtml)
            .Select(m => m.Groups[1].Value)
            .Single(h => Uri.UnescapeDataString(h) == $"/Users/{userId}");

    /// <summary>Чекбокс name/value отмечен (tag-helper выводит атрибуты по алфавиту — порядок не важен; скрытый value="false" у asp-for не совпадает).</summary>
    private static bool IsChecked(string html, string field, string value)
        => InputTag.Matches(html).Any(m =>
            m.Value.Contains($@"name=""{field}""") && m.Value.Contains($@"value=""{value}""") &&
            m.Value.Contains("checked=\"checked\""));

    private static bool IsSelected(string html, string option)
        => Regex.IsMatch(html,
            $@"<option[^>]*value=""{option}""[^>]*selected=""selected""|<option[^>]*selected=""selected""[^>]*value=""{option}""");

    // ── список /Users: кнопка «редактировать» → /Users/{id} ────────────────────

    [Fact]
    public async Task Users_List_Has_Edit_Button_For_Every_User_Of_Own_Org()
    {
        var browser = await SignInOrgAdminAsync();
        var html = await browser.GetAsync("/Users");

        Assert.Equal(HttpStatusCode.OK, browser.Status);
        Assert.Equal($"/Users/{Bob.Id}", Uri.UnescapeDataString(EditHref(html, Bob.Id)));
        Assert.Equal($"/Users/{Carol.Id}", Uri.UnescapeDataString(EditHref(html, Carol.Id)));
        Assert.DoesNotContain(EditLinks.Matches(html), m => m.Groups[1].Value.Contains("dave")); // чужая организация — не в списке
        Assert.Contains(">редактировать</a>", html);
    }

    // ── страница /Users/{id}: данные пользователя ──────────────────────────────

    [Fact]
    public async Task Edit_Page_Shows_User_Data()
    {
        var browser = await SignInOrgAdminAsync();
        var html = await browser.GetAsync($"/Users/{Bob.Id}");

        Assert.Equal(HttpStatusCode.OK, browser.Status);
        Assert.Contains("Пользователь — bob@orga.example.com", html);
        Assert.Contains($@"<input type=""text"" value=""bob@orga.example.com"" readonly", html); // username = email, не меняется
        Assert.Contains($@"name=""FirstName"" value=""Bob""", html);
        Assert.Contains($@"name=""LastName"" value=""Backoff""", html);
        Assert.True(IsChecked(html, "Enabled", "true"));                          // bob активен (чекбокс asp-for)
        Assert.True(IsSelected(html, "user"));                                  // bob — только роль user
        Assert.Contains("<code>user</code>", html);                             // текущие realm-роли
        Assert.True(IsChecked(html, "SelectedGroups", "orga-team-a"));
        Assert.False(IsChecked(html, "SelectedGroups", "orga-managers"));
        Assert.True(IsChecked(html, "SelectedServices", "cryptoservice"));      // bob: cryptoservice cadastralservice
        Assert.True(IsChecked(html, "SelectedServices", "cadastralservice"));
        Assert.False(IsChecked(html, "SelectedServices", "cadastralanalyticservice"));
        Assert.DoesNotContain("disabled=\"disabled\"", html);                   // все сервисы каталога входят в availableServices orga
        Assert.DoesNotContain("class=\"err\"", html);                           // пустой validation summary не рендерится
        Assert.Contains("?handler=Save\"", html);                               // две формы: сохранить и пароль
        Assert.Contains("?handler=Password\"", html);
        Assert.Contains("href=\"/Users\"", html);                                // возврат к списку
    }

    // ── «Сохранить»: профиль, роль, группы, сервисы ────────────────────────────

    [Fact]
    public async Task Edit_Page_Save_Applies_Profile_Role_Groups_And_Services()
    {
        var browser = await SignInOrgAdminAsync();
        await browser.GetAsync($"/Users/{Carol.Id}");
        Assert.Equal(HttpStatusCode.OK, browser.Status);

        await browser.PostAsync($"/Users/{Carol.Id}", "Save",
        [
            ("FirstName", " Caroline "), ("LastName", "Carlson-2"),
            ("Enabled", "false"),                 // чекбокс не отмечен → в форме только скрытый Enabled=false
            ("Role", "admin"),
            ("SelectedGroups", "orga-managers"),  // carol была в orga-team-a — группы заменяются целиком
            ("SelectedServices", "cryptoservice"), ("SelectedServices", "cadastralservice"),
        ]);

        Assert.Equal($"/Users/{Carol.Id}", Uri.UnescapeDataString(browser.Location)); // PRG: назад на страницу пользователя
        Assert.Equal("Caroline", Carol.FirstName);                                // trim — как у API
        Assert.Equal("Carlson-2", Carol.LastName);
        Assert.False(Carol.Enabled);
        Assert.Equal(["admin", "user"], Carol.Roles.OrderBy(r => r).ToList());     // прикладные роли заменены: user + выбранная
        Assert.Equal(["group-orga-managers-id"], Carol.GroupIds.ToList());
        Assert.Equal("cryptoservice cadastralservice", Carol.ServicesAttr);

        // зелёная плашка и новые значения — после redirect
        var html = await browser.GetAsync(browser.Location);
        Assert.Equal(HttpStatusCode.OK, browser.Status);
        Assert.Contains("class=\"ok\"", html);
        Assert.DoesNotContain("class=\"err\"", html);
        Assert.Contains("Изменения пользователя сохранены", html);
        Assert.Contains($@"name=""FirstName"" value=""Caroline""", html);
        Assert.Contains($@"name=""LastName"" value=""Carlson-2""", html);
        Assert.False(IsChecked(html, "Enabled", "true"));
        Assert.True(IsSelected(html, "admin"));
        Assert.True(IsChecked(html, "SelectedGroups", "orga-managers"));
        Assert.False(IsChecked(html, "SelectedGroups", "orga-team-a"));
        Assert.True(IsChecked(html, "SelectedServices", "cryptoservice"));
        Assert.False(IsChecked(html, "SelectedServices", "cadastralanalyticservice"));
    }

    [Fact]
    public async Task Edit_Page_Service_Checkboxes_Come_From_Keycloak_With_Titles_And_Check_User_Services()
    {
        // список — атрибут организации availableServices в Keycloak (task-12): someservice (имя, которое знает только
        // Keycloak) выбирается, cadastralanalyticservice (убран из orga) отсутствует; надпись — title из Data/services.yml
        // (cadastralservice есть в файле; someservice — нет → показывается значение атрибута; файл ведёт владелец);
        // bob: cryptoservice cadastralservice — отмечены оба, но cadastralservice вне набора организации → disabled
        // bob: cryptoservice (в наборе) + cadastralservice (назначен раньше, теперь вне набора → disabled, при сохранении снимется)
        var orga = _factory.FakeAdmin.Orgs["org-orga-id"];
        _factory.FakeAdmin.Orgs["org-orga-id"] = orga with { Services = ["cryptoservice", "someservice"] };
        try
        {
            var browser = await SignInOrgAdminAsync();
            var html = await browser.GetAsync($"/Users/{Bob.Id}");

            Assert.Equal(HttpStatusCode.OK, browser.Status);
            // название берётся из Data/services.yml (файл ведёт владелец — ожидание из того же справочника через DI)
            var directory = _factory.Services.GetRequiredService<ServiceDirectory>();
            var cadastralTitle = directory.DisplayNameOf("cadastralservice");
            Assert.NotEqual("cadastralservice", cadastralTitle);                                 // предусловие: запись есть в yaml
            Assert.Contains($"availableServices организации из Keycloak: {directory.DisplayNameOf("cryptoservice")}, someservice", html);
            Assert.Contains("class=\"checks column\"", html);                                 // список — в столбик
            Assert.Contains($"/> {cadastralTitle} <span class=\"muted\">(cadastralservice)</span>", html); // title + имя
            Assert.Contains("value=\"someservice\" /> someservice</label>", html);            // нет записи в yaml — значение атрибута
            Assert.NotNull(FormSession.Input(html, "SelectedServices", "someservice"));         // из Keycloak, вне каталога
            Assert.Null(FormSession.Input(html, "SelectedServices", "cadastralanalyticservice")); // не в availableServices и не назначен
            Assert.True(IsChecked(html, "SelectedServices", "cryptoservice"));                  // назначенные пользователю — отмечены
            Assert.True(IsChecked(html, "SelectedServices", "cadastralservice"));                // назначен, но вне набора: отмечен и disabled
            Assert.Contains("disabled=\"disabled\"", FormSession.Input(html, "SelectedServices", "cadastralservice"));
            Assert.Contains("не входит в availableServices организации", html);
            Assert.False(IsChecked(html, "SelectedServices", "someservice"));

            // сохранение: someservice + cryptoservice; отключенный cadastralservice в форму не попадает и снимается
            await browser.PostAsync($"/Users/{Bob.Id}", "Save",
            [
                ("FirstName", "Bob"), ("LastName", "Backoff"), ("Enabled", "true"), ("Role", "user"),
                ("SelectedGroups", "orga-team-a"),
                ("SelectedServices", "someservice"), ("SelectedServices", "cryptoservice"),
            ]);
            Assert.Equal($"/Users/{Bob.Id}", Uri.UnescapeDataString(browser.Location));
            Assert.Equal("someservice cryptoservice", Bob.ServicesAttr);
        }
        finally
        {
            _factory.FakeAdmin.Orgs["org-orga-id"] = orga;
            _factory.FakeAdmin.Users[Bob.Id] = Bob with { ServicesAttr = "cryptoservice cadastralservice" };
        }
    }

    [Fact]
    public async Task Edit_Page_Save_Without_Antiforgery_Token_Is_Rejected()
    {
        // формы портала защищены antiforgery (Razor Pages): POST без токена/cookie формы не доходит до хендлера
        var browser = await SignInOrgAdminAsync();
        await browser.PostWithoutTokenAsync($"/Users/{Bob.Id}", "Save",
        [
            ("FirstName", "Hacked"), ("Role", "admin"),
        ]);

        Assert.Equal(HttpStatusCode.BadRequest, browser.Status);
        Assert.Equal("Bob", Bob.FirstName);
        Assert.DoesNotContain("admin", Bob.Roles);
    }

    [Fact]
    public async Task Edit_Page_Save_With_Unknown_Service_Shows_Error_And_Changes_Nothing()
    {
        var browser = await SignInOrgAdminAsync();
        var page = await browser.GetAsync($"/Users/{_factory.FakeAdmin.User(Alice).Id}");
        Assert.Contains("Это ваша учётная запись", page);                       // админ правит себя — предупреждение

        // сервис вне availableServices организации — PortalAdminService отклоняет весь запрос, валидация идёт до первой записи
        var html = await browser.PostAsync($"/Users/{_factory.FakeAdmin.User(Alice).Id}", "Save",
        [
            ("FirstName", "Alicia"), ("LastName", "Admin"), ("Enabled", "false"), ("Role", "auditor"),
            ("SelectedGroups", "orga-managers"),
            ("SelectedServices", "notaservice"),
        ]);

        Assert.Equal(HttpStatusCode.OK, browser.Status);                      // не redirect, а форма с ошибкой
        Assert.Contains("вне availableServices организации orga: notaservice", html); // набор сервисов — из Keycloak, не из каталога
        Assert.Contains($@"name=""FirstName"" value=""Alicia""", html);        // введённое сохранено
        var alice = _factory.FakeAdmin.User(Alice);
        Assert.Equal("Alice", alice.FirstName);                                // ничего не применено
        Assert.True(alice.Enabled);
        Assert.Contains("admin", alice.Roles);
        Assert.Equal("cryptoservice cadastralservice cadastralanalyticservice", alice.ServicesAttr);
    }

    // ── «Установить пароль» ────────────────────────────────────────────────────

    [Fact]
    public async Task Edit_Page_Password_Reset_Sets_Temporary_Password()
    {
        var browser = await SignInOrgAdminAsync();
        await browser.GetAsync($"/Users/{Carol.Id}");

        await browser.PostAsync($"/Users/{Carol.Id}", "Password",
        [
            ("NewPassword", "temporary-Passw0rd"), ("TemporaryPassword", "true"),
        ]);
        Assert.Equal($"/Users/{Carol.Id}", Uri.UnescapeDataString(browser.Location));
        Assert.True(Carol.PasswordTemporary);                                  // temporary + UPDATE_PASSWORD

        var html = await browser.GetAsync(browser.Location);
        Assert.Contains("class=\"ok\"", html);
        Assert.DoesNotContain("class=\"err\"", html);
        Assert.Contains("Временный пароль установлен — при первом входе", html);
    }

    [Fact]
    public async Task Edit_Page_Password_Reset_With_Short_Password_Shows_Error()
    {
        var browser = await SignInOrgAdminAsync();
        await browser.GetAsync($"/Users/{Carol.Id}");

        await browser.PostAsync($"/Users/{Carol.Id}", "Password",
        [
            ("NewPassword", "short"), ("TemporaryPassword", "true"),
        ]);
        var html = await browser.GetAsync(browser.Location);

        Assert.Contains("class=\"err\"", html);
        Assert.DoesNotContain("class=\"ok\"", html);
        Assert.Contains("короче 8", html);
        Assert.DoesNotContain("value=\"short\"", html);                       // пароль не возвращается в форму
    }

    // ── org-изоляция (план §5.7): пользователь другой организации → 403 ─────────

    [Fact]
    public async Task Edit_Page_Of_User_From_Another_Org_Is_Forbidden_And_Unchanged()
    {
        var browser = await SignInOrgAdminAsync();
        var html = await browser.GetAsync($"/Users/{Dave.Id}");

        Assert.Equal(HttpStatusCode.Forbidden, browser.Status);
        Assert.Contains("вне вашей организации", html);
        Assert.DoesNotContain("handler=Save", html);                          // формы нет
        Assert.Contains("← Пользователи", html);                              // только возврат к списку

        // POST напрямую (токен формы — от страницы /Users своей организации): тоже 403 и без изменений
        await browser.GetAsync("/Users");
        var body = await browser.PostAsync($"/Users/{Dave.Id}", "Save",
        [
            ("FirstName", "Hacked"), ("LastName", "Davidson"), ("Enabled", "false"), ("Role", "user"),
        ]);
        Assert.Equal(HttpStatusCode.Forbidden, browser.Status);
        Assert.Contains("вне вашей организации", body);
        Assert.Equal("Dave", Dave.FirstName);
        Assert.True(Dave.Enabled);
        Assert.Contains("admin", Dave.Roles);

        // несуществующий id — тоже 403 (существование не раскрывается: «пользователь вне вашей организации»)
        await browser.GetAsync("/Users/no-such-user-id");
        Assert.Equal(HttpStatusCode.Forbidden, browser.Status);
    }

    [Fact]
    public async Task Super_Admin_Session_Is_Forbidden_On_Edit_Page()
    {
        // суперадмин — роль superadmin (аудит 01.12.2026 H2); sub = id root в фейке (сессия сверяется с Keycloak)
        var browser = await FormSession.SignInAsync(_factory, "root@rulink.example", null, ["user", "superadmin"], [], sub: FakeKeycloakAdmin.RootId);

        var html = await browser.GetAsync($"/Users/{Bob.Id}");

        Assert.Equal(HttpStatusCode.Forbidden, browser.Status);
        Assert.DoesNotContain("Пользователь", html);                            // Forbid политики: страница вообще не рендерится
    }
}
