using System.Net;
using System.Text.RegularExpressions;
using Xunit;

namespace Portal.Tests;

/// <summary>
/// Страница пользователя <c>/Users/{id}</c> (кнопка «редактировать» в списке /Users): cookie-сессия через
/// настоящий OIDC-вход (<see cref="PortalFactory.SignInWithAuthorizationCodeAsync"/>), GET с данными
/// пользователя, POST «Сохранить» — профиль, роль, группы и сервисы одним запросом (тот же PortalAdminService,
/// что и <c>PUT /api/users/{id}</c>), «Установить пароль», org-изоляция (пользователь другой организации → 403).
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
    private static readonly Regex CsrfToken =
        new(@"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""", RegexOptions.Compiled);

    private readonly PortalFactory _factory;

    public PortalUserEditPageTests(PortalFactory factory) => _factory = factory;

    private FakeKeycloakAdmin.FakeUser Bob => _factory.FakeAdmin.User("bob@orga.example.com");
    private FakeKeycloakAdmin.FakeUser Carol => _factory.FakeAdmin.User("carol@orga.example.com");
    private FakeKeycloakAdmin.FakeUser Dave => _factory.FakeAdmin.User("dave@orgb.example.com");

    private async Task<Browser> SignInOrgAdminAsync()
    {
        // sub в токенах = id пользователя Keycloak: совпадает с alice в фейке — страница видит IsSelf
        var sub = _factory.FakeAdmin.User(Alice).Id;
        var cookie = await _factory.SignInWithAuthorizationCodeAsync(
            nonce => (_factory.Authority.IssueToken(MockOidcAuthority.IdTokenClaims(Alice, nonce, sub, ["orga-managers"]),
                        audience: MockOidcAuthority.PortalClientId),
                      _factory.Authority.IssueToken(TestTokens.Build(Alice, "orga", ["user", "admin"], ["orga-managers"], sub: sub))),
            path: "/Users");
        return new Browser(cookie, _factory.CreateClientNoRedirect());
    }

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

        // баннер TempData («изменения сохранены») и новые значения — после redirect
        var html = await browser.GetAsync(browser.Location);
        Assert.Equal(HttpStatusCode.OK, browser.Status);
        Assert.Contains("class=\"ok\"", html);
        Assert.Contains("изменения сохранены", html);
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

        // сервис вне каталога — PortalAdminService отклоняет весь запрос, валидация идёт до первой записи
        var html = await browser.PostAsync($"/Users/{_factory.FakeAdmin.User(Alice).Id}", "Save",
        [
            ("FirstName", "Alicia"), ("LastName", "Admin"), ("Enabled", "false"), ("Role", "auditor"),
            ("SelectedGroups", "orga-managers"),
            ("SelectedServices", "notaservice"),
        ]);

        Assert.Equal(HttpStatusCode.OK, browser.Status);                      // не redirect, а форма с ошибкой
        Assert.Contains("вне фиксированного каталога", html);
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
        Assert.Contains("временный пароль установлен", html);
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
        // суперадмин (пользователь вне организаций) пользователями не управляет — та же политика OrgAdmin, что у /Users
        const string root = "root@rulink.example";
        var cookie = await _factory.SignInWithAuthorizationCodeAsync(nonce => (
            _factory.Authority.IssueToken(MockOidcAuthority.IdTokenClaims(root, nonce, "sub-root", []),
                audience: MockOidcAuthority.PortalClientId),
            _factory.Authority.IssueToken(TestTokens.Build(root, null, ["user"], [], sub: "sub-root"))));
        var browser = new Browser(cookie, _factory.CreateClientNoRedirect());

        var html = await browser.GetAsync($"/Users/{Bob.Id}");

        Assert.Equal(HttpStatusCode.Forbidden, browser.Status);
        Assert.DoesNotContain("Пользователь", html);                            // Forbid политики: страница вообще не рендерится
    }

    // ── «сквозной браузер»: cookie-сессия + antiforgery-cookie/токен + TempData-cookie ──

    /// <summary>
    /// Cookie передаются явно (<see cref="PortalFactory"/> их не хранит): Set-Cookie ответов подмешиваются
    /// к заголовку по имени (сессия, antiforgery, TempData), удалённые игнорируются. Токен формы — от
    /// последней GET-страницы, как их отправил бы браузер.
    /// </summary>
    private sealed class Browser(string cookie, HttpClient client)
    {
        private readonly Dictionary<string, string> _cookies = Parse(cookie);

        public HttpStatusCode Status { get; private set; }
        public string Location { get; private set; } = "";
        public string? Csrf { get; private set; }

        private string Cookie => string.Join("; ", _cookies.Values);

        public async Task<string> GetAsync(string path)
        {
            using var resp = await client.SendAsync(
                PortalFactory.WithCookie(new HttpRequestMessage(HttpMethod.Get, path), Cookie));
            return await ReadAsync(resp);
        }

        /// <summary>POST формы с antiforgery-токеном от последнего GET (несколько значений одного поля — как у чекбоксов).</summary>
        public Task<string> PostAsync(string path, string handler, params (string Name, string Value)[] fields)
        {
            var form = fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value)).ToList();
            form.Add(new("__RequestVerificationToken", Csrf ?? ""));
            return PostAsync(path, handler, form);
        }

        public Task<string> PostWithoutTokenAsync(string path, string handler, params (string Name, string Value)[] fields)
            => PostAsync(path, handler, fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value)).ToList());

        private async Task<string> PostAsync(string path, string handler, List<KeyValuePair<string, string>> form)
        {
            using var req = PortalFactory.WithCookie(
                new HttpRequestMessage(HttpMethod.Post, $"{path}?handler={handler}")
                {
                    Content = new FormUrlEncodedContent(form),
                }, Cookie);
            using var resp = await client.SendAsync(req);
            return await ReadAsync(resp);
        }

        private async Task<string> ReadAsync(HttpResponseMessage resp)
        {
            Status = resp.StatusCode;
            Location = resp.Headers.Location?.ToString() ?? "";
            foreach (var c in PortalFactory.CookieHeader(resp).Split("; ", StringSplitOptions.RemoveEmptyEntries))
            {
                var i = c.IndexOf('=');
                _cookies[c[..i]] = c;
            }
            var html = WebUtility.HtmlDecode(await resp.Content.ReadAsStringAsync());
            var m = CsrfToken.Match(html);
            if (m.Success) Csrf = m.Groups[1].Value;
            return html;
        }

        private static Dictionary<string, string> Parse(string cookieHeader)
            => cookieHeader.Split("; ", StringSplitOptions.RemoveEmptyEntries)
                .ToDictionary(c => c[..c.IndexOf('=')], c => c);
    }
}
