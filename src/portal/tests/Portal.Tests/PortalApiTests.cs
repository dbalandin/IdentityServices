using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Portal.Models;
using Portal.Services;

namespace Portal.Tests;

/// <summary>
/// Интеграционные тесты портала (task-07, DoD из плана §7 P4) на фейке Admin REST:
/// org-изоляция (admin A ↔ org B), валидации (services ⊆ availableServices,
/// фиксированные роли, имена сервисов, префикс групп), суперадмин-функции. Сервисы — только из Keycloak
/// (атрибут availableServices организаций; локального каталога в портале нет).
/// Живой прогон против Keycloak — task-08 (tests/Identity.IntegrationTests).
/// </summary>
public sealed class PortalApiTests : IClassFixture<PortalFactory>
{
    private readonly PortalFactory _factory;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // сервисы seeded-организаций фейка (jwt-claims.md §4) — по алфавиту, как их отдаёт реестр
    private static readonly string[] SeedServices = ["cadastralanalyticservice", "cadastralservice", "cryptoservice"];

    public PortalApiTests(PortalFactory factory) => _factory = factory;

    private HttpClient Alice() => _factory.CreateClientWithToken(_factory.TokenFor(
        "alice@orga.example.com", "orga", ["user", "admin"], ["orga-managers"]));
    private HttpClient Dave() => _factory.CreateClientWithToken(_factory.TokenFor(
        "dave@orgb.example.com", "orgb", ["user", "admin"], ["orgb-managers"]));
    private HttpClient Bob() => _factory.CreateClientWithToken(_factory.TokenFor(
        "bob@orga.example.com", "orga", ["user"], ["orga-team-a"]));
    private HttpClient Root() => _factory.CreateClientWithToken(_factory.TokenFor(
        "root@rulink.example", null, ["user", "superadmin"], [])); // суперадмин — роль superadmin (аудит 01.12.2026 H2)

    private static async Task<JsonElement> GetJsonAsync(HttpClient client, string url)
    {
        using var resp = await client.GetAsync(url);
        resp.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await resp.Content.ReadAsStringAsync()).RootElement;
    }

    private static async Task<HttpResponseMessage> PostJsonAsync(HttpClient client, string url, object body)
        => await client.PostAsJsonAsync(url, body, Json);

    private static async Task<HttpResponseMessage> PutJsonAsync(HttpClient client, string url, object body)
        => await client.PutAsJsonAsync(url, body, Json);

    private static async Task<JsonElement> FindByNameAsync(HttpClient client, string url, string name)
        => (await GetJsonAsync(client, url)).EnumerateArray().Single(s => s.GetProperty("name").GetString() == name);

    private static List<string> Strings(JsonElement array)
        => array.EnumerateArray().Select(e => e.GetString()!).ToList();

    /// <summary>Поле <c>name</c> у каждого элемента массива <c>[{name, title}]</c> (выдача /api/services).</summary>
    private static List<string> Names(JsonElement array)
        => array.EnumerateArray().Select(e => e.GetProperty("name").GetString()!).ToList();

    // ── /api/me, каталог ────────────────────────────────────────────────────────

    [Fact]
    public async Task Me_Returns_Org_Roles_And_Catalog()
    {
        using var alice = Alice();
        var me = await GetJsonAsync(alice, "/api/me");
        Assert.Equal("alice@orga.example.com", me.GetProperty("name").GetString());
        Assert.Equal("orga", me.GetProperty("organization").GetString());
        Assert.False(me.GetProperty("isSuperAdmin").GetBoolean());
        var roles = me.GetProperty("roles").EnumerateArray().Select(r => r.GetString()).ToList();
        Assert.Contains("admin", roles);
        //catalog: роли — константы портала; сервисы — что админ видит в UI (/Users): availableServices своей организации
        // в порядке атрибута Keycloak (аудит 01.12.2026 L10; реестр всех имён — суперадмину)
        var catalog = me.GetProperty("catalog");
        Assert.Equal(["user", "admin", "auditor"], Strings(catalog.GetProperty("roles")));
        Assert.Equal(SeedServices, Strings(catalog.GetProperty("services")).OrderBy(s => s, StringComparer.Ordinal).ToList());
    }

    [Fact]
    public async Task Catalog_Returns_Fixed_Roles_And_Services_Registered_In_Keycloak()
    {
        // локального каталога сервисов нет: /api/catalog отдаёт имена, которые Keycloak уже знает
        // (объединение availableServices всех организаций) — новое имя у одной организации попадает в каталог
        var orgb = _factory.FakeAdmin.Orgs["org-orgb-id"];
        _factory.FakeAdmin.Orgs["org-orgb-id"] = orgb with { Services = [.. orgb.Services, "partnerservice"] };
        try
        {
            using var dave = Dave(); // админ организации (аудит 01.12.2026 L10: реестр — только админам и суперадмину)
            var catalog = await GetJsonAsync(dave, "/api/catalog");
            Assert.Equal(["user", "admin", "auditor"], Strings(catalog.GetProperty("roles")));
            Assert.Equal(["cadastralanalyticservice", "cadastralservice", "cryptoservice", "partnerservice"],
                Strings(catalog.GetProperty("services")));

            using var bob = Bob(); // обычный пользователь — 403: весь реестр имён ему не нужен
            Assert.Equal(HttpStatusCode.Forbidden, (await bob.GetAsync("/api/catalog")).StatusCode);
        }
        finally
        {
            _factory.FakeAdmin.Orgs["org-orgb-id"] = orgb;
        }
    }

    [Fact]
    public async Task Me_Catalog_Services_Are_Limited_To_What_The_User_Sees_In_Ui()
    {
        // аудит 01.12.2026 L10: /api/me отдаёт реестр только суперадмину, своей организации (в порядке атрибута) — админу,
        // пусто — остальным; /api/catalog — всегда реестр известных имён (админам и суперадмину)
        using var alice = Alice();
        Assert.Equal(SeedServices, Strings((await GetJsonAsync(alice, "/api/me")).GetProperty("catalog").GetProperty("services"))
            .OrderBy(s => s, StringComparer.Ordinal).ToList());
        Assert.Equal(SeedServices, Strings((await GetJsonAsync(alice, "/api/catalog")).GetProperty("services")));
        using var root = Root();
        Assert.Equal(SeedServices, Strings((await GetJsonAsync(root, "/api/me")).GetProperty("catalog").GetProperty("services")));
        using var bob = Bob();
        var me = await GetJsonAsync(bob, "/api/me");
        Assert.Empty(me.GetProperty("catalog").GetProperty("services").EnumerateArray());
        Assert.False(me.GetProperty("isSuperAdmin").GetBoolean());
    }

    // ── аутентификация API (аудит безопасности 01.12.2026) ──────────────────────

    [Fact]
    public async Task Token_For_Another_Client_Audience_Is_Rejected()
    {
        // M1: Identity:Audience=portal — токен, выпущенный для demo-api (любой другой клиент realm), порталом не принимается
        using var demo = _factory.CreateClientWithToken(_factory.TokenForAudience("demo-api",
            "alice@orga.example.com", "orga", ["user", "admin"], ["orga-managers"]));
        using var resp = await demo.GetAsync("/api/me");
        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        Assert.Contains("invalid_token", resp.Headers.WwwAuthenticate.ToString());
    }

    [Fact]
    public async Task Missing_Organization_Claim_Does_Not_Grant_SuperAdmin()
    {
        // H2: суперадмин — только роль superadmin. Прежнее правило «нет клейма organization = суперадмин»
        // пропускало любого пользователя вне организаций и токены client_credentials (service-account-*)
        using var orphan = _factory.CreateClientWithToken(_factory.TokenFor(
            "orphan@rulink.example", null, ["user"], []));
        Assert.Equal(HttpStatusCode.Forbidden, (await orphan.GetAsync("/api/organizations")).StatusCode);
        Assert.False((await GetJsonAsync(orphan, "/api/me")).GetProperty("isSuperAdmin").GetBoolean());

        // токен сервис-аккаунта: даже с ролью superadmin в realm_access (не бывает, но проверяем отсечение)
        var claims = TestTokens.Build("service-account-portal", null, ["user", "superadmin"], []);
        claims["preferred_username"] = "service-account-portal";
        using var svc = _factory.CreateClientWithToken(_factory.Authority.IssueToken(claims, audience: "portal"));
        Assert.Equal(HttpStatusCode.Forbidden, (await svc.GetAsync("/api/organizations")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await svc.GetAsync("/api/catalog")).StatusCode);
    }

    [Fact]
    public async Task SuperAdmin_Role_Is_Not_Assignable_Through_Portal()
    {
        // роль superadmin создаёт только realm-bootstrap/консоль Keycloak: в фиксированном наборе портала её нет
        using var alice = Alice();
        using var resp = await PostJsonAsync(alice, "/api/users", new
        {
            email = "no-super@orga.example.com", role = "superadmin",
            groups = Array.Empty<string>(), services = Array.Empty<string>(),
        });
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        Assert.DoesNotContain(_factory.FakeAdmin.Users.Values, u => u.Username == "no-super@orga.example.com");
    }

    [Fact]
    public async Task Admin_Rest_Uses_Separate_Service_Client_When_Configured()
    {
        // M5: Portal:AdminClientId/AdminClientSecret — свой клиент для client_credentials (права только users/groups/orgs),
        // секрет OIDC-логина в Admin REST не используется. Каждая производная фабрика — своё приложение и свой
        // кэш сервис-токена (singleton), поэтому первый запрос к Admin REST идёт на token endpoint с его клиентом
        static HttpClient Client(WebApplicationFactory<Program> factory, string token)
        {
            var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
            client.DefaultRequestHeaders.Authorization = new("Bearer", token);
            return client;
        }

        using (var factory = _factory.WithWebHostBuilder(b =>
               {
                   b.UseSetting("Portal:AdminClientId", FakeKeycloakAdmin.AdminClientId);
                   b.UseSetting("Portal:AdminClientSecret", FakeKeycloakAdmin.AdminClientSecret);
               }))
        {
            using var alice = Client(factory, _factory.TokenFor("alice@orga.example.com", "orga", ["user", "admin"], ["orga-managers"]));
            _factory.FakeAdmin.LastTokenForm = null;
            using var resp = await alice.GetAsync("/api/users");
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            Assert.NotNull(_factory.FakeAdmin.LastTokenForm);
            Assert.Contains($"client_id={FakeKeycloakAdmin.AdminClientId}&", _factory.FakeAdmin.LastTokenForm);
            Assert.Contains($"client_secret={FakeKeycloakAdmin.AdminClientSecret}", _factory.FakeAdmin.LastTokenForm);
            Assert.DoesNotContain("client_secret=" + MockOidcAuthority.PortalClientSecret, _factory.FakeAdmin.LastTokenForm);
        }

        using (var factory = _factory.WithWebHostBuilder(_ => { })) // по умолчанию — клиент OIDC-логина portal, как раньше
        {
            using var dave = Client(factory, _factory.TokenFor("dave@orgb.example.com", "orgb", ["user", "admin"], ["orgb-managers"]));
            _factory.FakeAdmin.LastTokenForm = null;
            using var resp = await dave.GetAsync("/api/users");
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            Assert.Contains("client_id=portal&", _factory.FakeAdmin.LastTokenForm);
        }
    }

    [Fact]
    public async Task Known_Services_Skip_Attribute_Values_That_Are_Not_Service_Names()
    {
        // Keycloak не ограничивает значения атрибута: «мусор» (например JSON «первой редакции» task-12) остаётся
        // в наборе своей организации (читается как есть), но в реестр известных имён не попадает
        var orgb = _factory.FakeAdmin.Orgs["org-orgb-id"];
        const string json = "{\"name\":\"cadastraldms\",\"title\":\"Мониторинг\"}";
        _factory.FakeAdmin.Orgs["org-orgb-id"] = orgb with { Services = [.. orgb.Services, json] };
        try
        {
            using var root = Root();
            var services = Strings((await GetJsonAsync(root, "/api/catalog")).GetProperty("services"));
            Assert.Equal(SeedServices, services);

            using var dave = Dave();
            var own = Names(await GetJsonAsync(dave, "/api/services"));
            Assert.Equal(4, own.Count);
            Assert.Contains(json, own);
        }
        finally
        {
            _factory.FakeAdmin.Orgs["org-orgb-id"] = orgb;
        }
    }

    [Fact]
    public async Task Org_Admin_Gets_Own_AvailableServices_From_Keycloak()
    {
        // GET /api/services — availableServices СВОЕЙ организации (тот же источник, что чекбоксы /Users), с надписями;
        // надпись — title из Data/services.yml (файл ведёт владелец — ожидание из того же справочника через DI)
        var directory = _factory.Services.GetRequiredService<ServiceDirectory>();
        Assert.NotEqual("cadastralservice", directory.DisplayNameOf("cadastralservice")); // предусловие: запись есть в yaml

        var orga = _factory.FakeAdmin.Orgs["org-orga-id"];
        _factory.FakeAdmin.Orgs["org-orga-id"] = orga with { Services = ["cryptoservice", "someservice"] };
        try
        {
            using var alice = Alice();
            var services = await GetJsonAsync(alice, "/api/services");
            Assert.Equal(["cryptoservice", "someservice"], Names(services));
            Assert.Equal(directory.DisplayNameOf("cryptoservice"),
                (await FindByNameAsync(alice, "/api/services", "cryptoservice")).GetProperty("title").GetString());
            Assert.Equal("someservice",
                (await FindByNameAsync(alice, "/api/services", "someservice")).GetProperty("title").GetString()); // нет записи в yaml — имя

            using var dave = Dave(); // другая организация — её собственный набор
            Assert.Equal(SeedServices, Names(await GetJsonAsync(dave, "/api/services")).OrderBy(s => s).ToList());
        }
        finally
        {
            _factory.FakeAdmin.Orgs["org-orga-id"] = orga;
        }

        using var root = Root(); // у суперадмина нет организации — только реестр (/api/catalog)
        Assert.Equal(HttpStatusCode.Forbidden, (await root.GetAsync("/api/services")).StatusCode);
        using var anonymous = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/services")).StatusCode);
    }

    [Fact]
    public async Task Anonymous_Api_Calls_Are_401_Not_Redirect()
    {
        using var client = _factory.CreateClient();
        using var resp = await client.GetAsync("/api/users");
        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode); // не 302 на OIDC-логин
    }

    // ── org-изоляция (план §7 P4: admin org A получает 403 на org B) ────────────

    [Fact]
    public async Task Users_List_Contains_Only_Own_Org_Members()
    {
        using var alice = Alice();
        var users = await GetJsonAsync(alice, "/api/users");
        var usernames = users.EnumerateArray().Select(u => u.GetProperty("username").GetString()).ToList();
        Assert.Contains("alice@orga.example.com", usernames);
        Assert.Contains("bob@orga.example.com", usernames);
        Assert.Contains("carol@orga.example.com", usernames);
        Assert.DoesNotContain("dave@orgb.example.com", usernames);
        Assert.DoesNotContain("erin@orgb.example.com", usernames);
    }

    [Fact]
    public async Task Cross_Org_User_Access_Is_Forbidden()
    {
        var daveId = _factory.FakeAdmin.User("dave@orgb.example.com").Id;
        using var alice = Alice();

        Assert.Equal(HttpStatusCode.Forbidden, (await alice.GetAsync($"/api/users/{daveId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await PutJsonAsync(alice, $"/api/users/{daveId}", new
            {
                firstName = "Hacked", role = "user", groups = Array.Empty<string>(), services = Array.Empty<string>(),
            })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.DeleteAsync($"/api/users/{daveId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await PostJsonAsync(alice, $"/api/users/{daveId}/password", new { password = "new-password-123", temporary = true })).StatusCode);
    }

    [Fact]
    public async Task Own_Org_User_Management_Succeeds()
    {
        var bobId = _factory.FakeAdmin.User("bob@orga.example.com").Id;
        using var alice = Alice();

        var bob = await GetJsonAsync(alice, $"/api/users/{bobId}");
        Assert.Equal("bob@orga.example.com", bob.GetProperty("username").GetString());
        Assert.Equal(HttpStatusCode.NoContent,
            (await PutJsonAsync(alice, $"/api/users/{bobId}", new { lastName = "Backoff-2" })).StatusCode);
        Assert.Equal("Backoff-2", _factory.FakeAdmin.User("bob@orga.example.com").LastName);
    }

    [Fact]
    public async Task Non_Admin_User_Cannot_Manage()
    {
        using var bob = Bob();
        Assert.Equal(HttpStatusCode.Forbidden, (await bob.GetAsync("/api/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await bob.GetAsync("/api/groups")).StatusCode);
    }

    [Fact]
    public async Task SuperAdmin_Cannot_Manage_Users_And_OrgAdmin_Cannot_Manage_Orgs()
    {
        using var root = Root();
        using var alice = Alice();
        // суперадмин не управляет пользователями (нет организации)
        Assert.Equal(HttpStatusCode.Forbidden, (await root.GetAsync("/api/users")).StatusCode);
        // админ организации не управляет организациями
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.GetAsync("/api/organizations")).StatusCode);
    }

    // ── создание пользователя (план §7 P4: создан пользователь в org A) ─────────

    [Fact]
    public async Task CreateUser_Assigns_Role_Groups_Services_Org_And_TempPassword()
    {
        using var alice = Alice();
        using var resp = await PostJsonAsync(alice, "/api/users", new
        {
            email = "new.user@orga.example.com",
            firstName = "New",
            lastName = "User",
            role = "auditor",
            groups = new[] { "orga-team-a" },
            services = new[] { "cryptoservice", "cadastralservice" },
            password = "temporary-Passw0rd",
            temporaryPassword = true,
        });
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);

        var created = _factory.FakeAdmin.User("new.user@orga.example.com");
        Assert.Equal("org-orga-id", created.OrgId);                       // член org A
        Assert.Contains("user", created.Roles);
        Assert.Contains("auditor", created.Roles);                        // роль назначена
        Assert.Contains("group-orga-team-a-id", created.GroupIds);        // группа назначена
        // личная группа — по email: <org>-<username>_<domain> (инвариант 5), пользователь — её член
        Assert.Contains("orga-new.user_orga.example.com",
            created.GroupIds.Select(id => _factory.FakeAdmin.Groups[id].Name));
        Assert.Equal("cryptoservice cadastralservice", created.ServicesAttr); // атрибут services
        Assert.True(created.PasswordTemporary);                           // temporary + UPDATE_PASSWORD
        Assert.False(created.PasswordChangeDisabled);                     // признака «запретить смену пароля» нет
    }

    [Fact]
    public async Task CreateUser_Adds_Personal_Group_Named_From_Email_And_Reuses_It()
    {
        // личная группа: email → <org>-<username>_<domain> (нижний регистр, «@» → «_», префикс организации);
        // при пересоздании пользователя группа не дублируется, а переиспользуется
        using var alice = Alice();
        using var first = await PostJsonAsync(alice, "/api/users", new
        {
            email = "Ivan.Petrov@Orga.Example.com", role = "user",
            groups = Array.Empty<string>(), services = Array.Empty<string>(),
        });
        try
        {
            Assert.Equal(HttpStatusCode.Created, first.StatusCode);
            const string groupName = "orga-ivan.petrov_orga.example.com";
            var group = _factory.FakeAdmin.Groups.Values.Single(g => g.Name == groupName);
            Assert.Equal([group.Id], _factory.FakeAdmin.User("ivan.petrov@orga.example.com").GroupIds.ToList());

            // та же почта в другой организации — своя личная группа (префикс не даёт пересечься)
            using var dave = Dave();
            using var other = await PostJsonAsync(dave, "/api/users", new
            {
                email = "ivan.petrov@orgb.example.com", role = "user",
                groups = Array.Empty<string>(), services = Array.Empty<string>(),
            });
            Assert.Equal(HttpStatusCode.Created, other.StatusCode);
            Assert.Contains(_factory.FakeAdmin.Groups.Values, g => g.Name == "orgb-ivan.petrov_orgb.example.com");

            // пользователь удалён и создан снова: группа уже есть — новая не создаётся
            _factory.FakeAdmin.Users.TryRemove(_factory.FakeAdmin.User("ivan.petrov@orga.example.com").Id, out _);
            using var again = await PostJsonAsync(alice, "/api/users", new
            {
                email = "ivan.petrov@orga.example.com", role = "user",
                groups = Array.Empty<string>(), services = Array.Empty<string>(),
            });
            Assert.Equal(HttpStatusCode.Created, again.StatusCode);
            Assert.Equal([group.Id], _factory.FakeAdmin.User("ivan.petrov@orga.example.com").GroupIds.ToList());
            Assert.Equal(1, _factory.FakeAdmin.Groups.Values.Count(g => g.Name == groupName));
        }
        finally
        {
            foreach (var email in new[] { "ivan.petrov@orga.example.com", "ivan.petrov@orgb.example.com" })
            {
                var u = _factory.FakeAdmin.Users.Values.FirstOrDefault(x => x.Username == email);
                if (u is not null) _factory.FakeAdmin.Users.TryRemove(u.Id, out _);
            }
            foreach (var name in new[] { "orga-ivan.petrov_orga.example.com", "orgb-ivan.petrov_orgb.example.com" })
                foreach (var g in _factory.FakeAdmin.Groups.Values.Where(g => g.Name == name).ToList())
                    _factory.FakeAdmin.Groups.TryRemove(g.Id, out _);
        }
    }

    [Fact]
    public async Task CreateUser_Password_Flags_Are_Mutually_Exclusive()
    {
        // temporaryPassword («Изменить при входе») → UPDATE_PASSWORD; passwordChangeDisabled → признак в атрибуте
        // и постоянный пароль; оба вместе → 400 до первой записи (ни пользователя, ни личной группы)
        using var alice = Alice();
        using var temporary = await PostJsonAsync(alice, "/api/users", new
        {
            email = "tmp@orga.example.com", role = "user",
            groups = Array.Empty<string>(), services = Array.Empty<string>(),
            password = "temporary-Passw0rd", temporaryPassword = true,
        });
        using var locked = await PostJsonAsync(alice, "/api/users", new
        {
            email = "locked@orga.example.com", role = "user",
            groups = Array.Empty<string>(), services = Array.Empty<string>(),
            password = "temporary-Passw0rd", temporaryPassword = false, passwordChangeDisabled = true,
        });
        try
        {
            Assert.Equal(HttpStatusCode.Created, temporary.StatusCode);
            var tmp = _factory.FakeAdmin.User("tmp@orga.example.com");
            Assert.True(tmp.PasswordTemporary);
            Assert.False(tmp.PasswordChangeDisabled);

            Assert.Equal(HttpStatusCode.Created, locked.StatusCode);
            var lk = _factory.FakeAdmin.User("locked@orga.example.com");
            Assert.False(lk.PasswordTemporary);
            Assert.True(lk.PasswordChangeDisabled);
        }
        finally
        {
            foreach (var email in new[] { "tmp@orga.example.com", "locked@orga.example.com" })
            {
                var u = _factory.FakeAdmin.Users.Values.FirstOrDefault(x => x.Username == email);
                if (u is not null) _factory.FakeAdmin.Users.TryRemove(u.Id, out _);
                foreach (var g in _factory.FakeAdmin.Groups.Values.Where(g => g.Name == Portal.Services.PortalAdminService.PersonalGroupName("orga", email)).ToList())
                    _factory.FakeAdmin.Groups.TryRemove(g.Id, out _);
            }
        }

        using var both = await PostJsonAsync(alice, "/api/users", new
        {
            email = "both@orga.example.com", role = "user",
            groups = Array.Empty<string>(), services = Array.Empty<string>(),
            password = "temporary-Passw0rd", temporaryPassword = true, passwordChangeDisabled = true,
        });
        Assert.Equal(HttpStatusCode.BadRequest, both.StatusCode);
        Assert.DoesNotContain(_factory.FakeAdmin.Users.Values, u => u.Username == "both@orga.example.com");
        Assert.DoesNotContain(_factory.FakeAdmin.Groups.Values, g => g.Name == "orga-both_orga.example.com");
    }

    [Fact]
    public async Task CreateUser_With_Unknown_Service_Is_400()
    {
        using var alice = Alice();
        using var resp = await PostJsonAsync(alice, "/api/users", new
        {
            email = "bad@orga.example.com", role = "user",
            groups = Array.Empty<string>(), services = new[] { "notaservice" },
        });
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task CreateUser_With_Service_Outside_Org_AvailableServices_Is_400()
    {
        using var root = Root();
        // суперадмин сужает availableServices orga до cryptoservice
        using (var update = await PutJsonAsync(root, "/api/organizations/orga", new
        {
            services = new[] { "cryptoservice" },
        }))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        }

        using var alice = Alice();
        using var resp = await PostJsonAsync(alice, "/api/users", new
        {
            email = "svc-outside@orga.example.com", role = "user",
            groups = Array.Empty<string>(), services = new[] { "cadastralservice" },
        });
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);

        // возвращаем полный набор для остальных тестов
        using var restore = await PutJsonAsync(root, "/api/organizations/orga", new
        {
            services = new[] { "cryptoservice", "cadastralservice", "cadastralanalyticservice" },
        });
        Assert.Equal(HttpStatusCode.OK, restore.StatusCode);
    }

    [Fact]
    public async Task CreateUser_Rolls_Back_User_When_A_Later_Step_Fails()
    {
        // аудит 01.12.2026 H2: пользователь создавался в Keycloak до членства в организации; сбой на любом
        // следующем шаге оставлял его в realm БЕЗ организации (а такой пользователь раньше был суперадмином).
        // Теперь членство — сразу после создания, а при сбое пользователь удаляется (компенсация)
        _factory.FakeAdmin.FailOn = r => r.Method == HttpMethod.Put
                                         && r.RequestUri!.AbsolutePath.EndsWith("/groups/group-orga-team-a-id", StringComparison.Ordinal);
        try
        {
            using var alice = Alice();
            using var resp = await PostJsonAsync(alice, "/api/users", new
            {
                email = "rollback@orga.example.com", role = "user",
                groups = new[] { "orga-team-a" }, services = Array.Empty<string>(),
            });

            Assert.Equal(HttpStatusCode.BadGateway, resp.StatusCode); // KeycloakAdminException → 502
            Assert.DoesNotContain(_factory.FakeAdmin.Users.Values, u => u.Username == "rollback@orga.example.com");
        }
        finally
        {
            _factory.FakeAdmin.FailOn = null;
        }
    }

    [Fact]
    public async Task CreateUser_With_Service_From_Keycloak_Outside_Catalog_Succeeds()
    {
        // Keycloak — мастер-данные availableServices (task-12): сервис, которого нет в ServiceCatalog, но который
        // задан организации в Keycloak (атрибут availableServices), назначается пользователю
        var orga = _factory.FakeAdmin.Orgs["org-orga-id"];
        _factory.FakeAdmin.Orgs["org-orga-id"] = orga with { Services = [.. orga.Services, "someservice"] };
        try
        {
            using var alice = Alice();
            using var resp = await PostJsonAsync(alice, "/api/users", new
            {
                email = "some@orga.example.com", role = "user",
                groups = Array.Empty<string>(), services = new[] { "someservice", "cryptoservice" },
            });
            Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
            Assert.Equal("someservice cryptoservice", _factory.FakeAdmin.User("some@orga.example.com").ServicesAttr);
        }
        finally
        {
            _factory.FakeAdmin.Orgs["org-orga-id"] = orga;
        }
    }

    [Fact]
    public async Task CreateUser_With_Role_Outside_Fixed_Set_Is_400()
    {
        using var alice = Alice();
        using var resp = await PostJsonAsync(alice, "/api/users", new
        {
            email = "root2@orga.example.com", role = "superrole",
            groups = Array.Empty<string>(), services = Array.Empty<string>(),
        });
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task SetPassword_Requires_Min_Length()
    {
        var bobId = _factory.FakeAdmin.User("bob@orga.example.com").Id;
        using var alice = Alice();
        using var resp = await PostJsonAsync(alice, $"/api/users/{bobId}/password",
            new { password = "short", temporary = false });
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    // ── группы (префикс <org>-, изоляция) ───────────────────────────────────────

    [Fact]
    public async Task Groups_List_Contains_Only_Own_Org_Prefix()
    {
        using var alice = Alice();
        var groups = await GetJsonAsync(alice, "/api/groups");
        var names = groups.EnumerateArray().Select(g => g.GetProperty("name").GetString()).ToList();
        Assert.All(names, n => Assert.StartsWith("orga-", n));
        Assert.Contains("orga-team-a", names);
    }

    [Fact]
    public async Task CreateGroup_Adds_Org_Prefix_Automatically()
    {
        using var alice = Alice();
        using var resp = await PostJsonAsync(alice, "/api/groups", new { name = "team-c" });
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        var created = JsonDocument.Parse(await resp.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("orga-team-c", created.GetProperty("name").GetString());
        Assert.Contains(_factory.FakeAdmin.Groups.Values, g => g.Name == "orga-team-c");
    }

    [Fact]
    public async Task CreateGroup_With_Foreign_Prefix_Is_Rejected()
    {
        using var alice = Alice();
        using var resp = await PostJsonAsync(alice, "/api/groups", new { name = "orgb-hack" });
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Theory]
    [InlineData("x');alert(1);//")]
    [InlineData("a<b>&c")]
    [InlineData("quote\"name")]
    [InlineData("скобки (1)")]
    public async Task CreateGroup_With_Characters_Outside_The_Rule_Is_400(string name)
    {
        // аудит 01.12.2026 M7: имя группы выводится в UI — только буквы (в т.ч. кириллица), цифры, «.», «_», «-»
        using var alice = Alice();
        using var resp = await PostJsonAsync(alice, "/api/groups", new { name });
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        Assert.DoesNotContain(_factory.FakeAdmin.Groups.Values, g => g.Name == "orga-" + name);
    }

    [Fact]
    public async Task CreateGroup_With_Cyrillic_Name_Succeeds()
    {
        using var alice = Alice();
        using var resp = await PostJsonAsync(alice, "/api/groups", new { name = "Бухгалтерия.2026_q1" });
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        var id = _factory.FakeAdmin.Groups.Values.Single(g => g.Name == "orga-Бухгалтерия.2026_q1").Id;
        _factory.FakeAdmin.Groups.TryRemove(id, out _);
    }

    [Fact]
    public async Task DeleteGroup_Of_Foreign_Org_Is_Forbidden()
    {
        var orgbGroupId = _factory.FakeAdmin.Groups.Values.First(g => g.Name == "orgb-managers").Id;
        using var alice = Alice();
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.DeleteAsync($"/api/groups/{orgbGroupId}")).StatusCode);
    }

    // ── суперадмин: организации и availableServices (план §7 P4) ────────────────

    [Fact]
    public async Task SuperAdmin_Lists_Creates_And_Updates_Organizations()
    {
        using var root = Root();

        var orgs = await GetJsonAsync(root, "/api/organizations");
        Assert.Contains(orgs.EnumerateArray(), o => o.GetProperty("alias").GetString() == "orga");

        using var created = await PostJsonAsync(root, "/api/organizations", new
        {
            alias = "orgc", name = "Org C",
            services = new[] { "cryptoservice", "cadastralservice" },
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var orgc = _factory.FakeAdmin.Orgs.Values.Single(o => o.Alias == "orgc");
        Assert.Equal(new[] { "cadastralservice", "cryptoservice" }, orgc.Services.OrderBy(s => s).ToList());

        using var updated = await PutJsonAsync(root, "/api/organizations/orgc", new
        {
            services = new[] { "cadastralanalyticservice" },
        });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal(["cadastralanalyticservice"],
            _factory.FakeAdmin.Orgs.Values.Single(o => o.Alias == "orgc").Services.ToList());
    }

    [Fact]
    public async Task Organizations_List_Reads_AvailableServices_From_Keycloak_Attributes()
    {
        // KC 26 отвечает на список организаций кратким представлением (без attributes) — портал запрашивает
        // briefRepresentation=false; фейк повторяет это поведение (без параметра attributes нет)
        using var root = Root();
        var orgs = await GetJsonAsync(root, "/api/organizations");
        foreach (var alias in new[] { "orga", "orgb" })
        {
            var org = orgs.EnumerateArray().Single(o => o.GetProperty("alias").GetString() == alias);
            Assert.Equal(["cadastralanalyticservice", "cadastralservice", "cryptoservice"],
                org.GetProperty("availableServices").EnumerateArray().Select(v => v.GetString()!).OrderBy(s => s).ToList());
        }
    }

    [Fact]
    public async Task Org_Attributes_Are_Read_Even_If_List_Omits_Them()
    {
        // KC/прокси без briefRepresentation: список всегда без attributes → портал дочитывает GET /organizations/{id}
        _factory.FakeAdmin.ListOmitsAttributes = true;
        try
        {
            using var root = Root();
            var orgs = await GetJsonAsync(root, "/api/organizations");
            Assert.Equal(3, orgs.EnumerateArray()
                .Single(o => o.GetProperty("alias").GetString() == "orga").GetProperty("availableServices").GetArrayLength());

            using var alice = Alice();
            using var created = await PostJsonAsync(alice, "/api/users", new
            {
                email = "brief@orga.example.com", role = "user",
                groups = Array.Empty<string>(), services = new[] { "cryptoservice" },
            });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            Assert.Equal("cryptoservice", _factory.FakeAdmin.User("brief@orga.example.com").ServicesAttr);
        }
        finally
        {
            _factory.FakeAdmin.ListOmitsAttributes = false;
        }
    }

    [Fact]
    public async Task SuperAdmin_Creates_Org_With_New_Service_Name_That_Becomes_Known()
    {
        // локального каталога нет: имя, которого Keycloak ещё не знал, — не ошибка, а новый элемент реестра
        // (scope организации задаёт суперадмин, PRD FR 6); после создания оно предлагается и остальным.
        // alias уникален: SuperAdmin_Lists_Creates_And_Updates_Organizations оставляет в фейке свою orgc
        using var root = Root();
        using var created = await PostJsonAsync(root, "/api/organizations", new
        {
            alias = "orgnew", name = "Org New",
            services = new[] { "cryptoservice", "newservice", " cryptoservice " },
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var org = _factory.FakeAdmin.Orgs.Values.Single(o => o.Alias == "orgnew");
        try
        {
            Assert.Equal(["cryptoservice", "newservice"], org.Services.OrderBy(s => s).ToList()); // trim + без дубля

            var catalog = Strings((await GetJsonAsync(root, "/api/catalog")).GetProperty("services"));
            Assert.Equal(["cadastralanalyticservice", "cadastralservice", "cryptoservice", "newservice"], catalog);
        }
        finally
        {
            _factory.FakeAdmin.Orgs.TryRemove(org.Id, out _); // иначе new-service попадёт в реестр для остальных тестов
        }
    }

    [Fact]
    public async Task SuperAdmin_Cannot_Create_Org_With_Prefix_Collision()
    {
        // аудит 01.12.2026 L7: alias orga-x сделал бы группы orga-x-* «своими» для админа orga (проверка по префиксу имени)
        using var root = Root();
        using var resp = await PostJsonAsync(root, "/api/organizations", new
        {
            alias = "orga-x", name = "Org A X", services = new[] { "cryptoservice" },
        });
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        var body = JsonDocument.Parse(await resp.Content.ReadAsStringAsync()).RootElement;
        Assert.Contains("конфликтует по префиксу", body.GetProperty("error").GetString());
        Assert.DoesNotContain(_factory.FakeAdmin.Orgs.Values, o => o.Alias == "orga-x");

        // обратный случай: существующий orga-x сделал бы невозможным orga — здесь orgc/orgnew уже есть, проверяем orgc-c → orgc
        using var nested = await PostJsonAsync(root, "/api/organizations", new
        {
            alias = "orgc-c", name = "Org C C", services = new[] { "cryptoservice" },
        });
        Assert.Equal(HttpStatusCode.BadRequest, nested.StatusCode);
    }

    [Fact]
    public async Task SuperAdmin_Cannot_Create_Org_With_Invalid_Service_Name()
    {
        // имя сервиса — идентификатор без пробелов (атрибут services и клейм — строка имён через пробел):
        // каждое недопустимое имя — своя строка в details[], организация не создаётся
        using var root = Root();
        using var resp = await PostJsonAsync(root, "/api/organizations", new
        {
            alias = "orgbad", name = "Bad",
            services = new[] { "cryptoservice", "bad name", "{\"name\":\"json\"}", "-leading", new string('x', 65) },
        });
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        var body = JsonDocument.Parse(await resp.Content.ReadAsStringAsync()).RootElement;
        var details = Strings(body.GetProperty("details"));
        Assert.Equal(4, details.Count);
        Assert.All(details, d => Assert.Contains("недопустимое имя сервиса", d));
        Assert.Contains(details, d => d.Contains("'bad name'"));
        Assert.DoesNotContain(_factory.FakeAdmin.Orgs.Values, o => o.Alias == "orgbad");
    }

    [Fact]
    public async Task SuperAdmin_Cannot_Set_Invalid_Service_Name_On_Existing_Org()
    {
        using var root = Root();
        using var resp = await PutJsonAsync(root, "/api/organizations/orgb", new
        {
            services = new[] { "cryptoservice", "bad name" },
        });
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        Assert.Equal(SeedServices,
            _factory.FakeAdmin.Orgs["org-orgb-id"].Services.OrderBy(s => s).ToList()); // набор не тронут
    }

    // ── UI smoke ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Root_Page_Challenges_With_Oidc_Redirect()
    {
        using var client = _factory.CreateClient(
            new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var resp = await client.GetAsync("/");
        Assert.Equal(HttpStatusCode.Found, resp.StatusCode);
        Assert.NotNull(resp.Headers.Location);
        Assert.StartsWith(MockOidcAuthority.AuthorityUrl, resp.Headers.Location.ToString());
        Assert.Contains("client_id=portal", resp.Headers.Location.Query); // OIDC-клиент portal
    }
}
