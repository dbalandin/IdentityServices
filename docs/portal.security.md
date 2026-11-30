# Portal — рекомендации по устранению замечаний аудита 2026-12-01

Объект: приложение **`src/portal`** (https://idp-portal.rulink.io), его конфигурация аутентификации
(библиотека `IdentityService`), подключаемые библиотеки `OTech.Shared` и деплой `deploy/idp-portal`.
Исходный аудит с доказательствами — `docs/security-audit-2026-12-01.md`; смежные файлы: `keycloak.security.md`
(realm, клиенты, nginx), `demoapps.security.md` (demo-api / demopage).

Каждый пункт: **что** → **где** → **как исправить** → **как проверить**. Приоритет: P0 — спринт, P1 — ближайший
релиз, P2 — по возможности.

## Статус реализации (2026-12-01)

Все пункты реализованы в коде (незакоммичено, решение о коммите — за владельцем); тесты `Portal.Tests` 69 → 89,
`Demopage.Tests` 19 → 17, `IdentityService.Tests` 106 → 105 (теории про GET-выход заменены), `DemoApi.Tests` 21 — зелёные.

| ID | Статус | Где |
|---|---|---|
| H2 | ✅ | `Program.cs` (политика `SuperAdmin` = роль `superadmin` + не `service-account-*`), `ServiceCatalog.SuperAdminRole`, `PortalAdminService.IsSuperAdmin/IsOrgAdmin/IsServiceAccount`, `CreateUserAsync` — членство сразу после создания + компенсация; `realm-bootstrap.sh` — роль `superadmin` и назначение `root` |
| M1 | ✅ | `appsettings.json`/compose `Identity:Audience=portal`; audience mapper `portal-audience` в `realm-bootstrap.sh`; dev: `PORTAL_DIRECT_GRANTS` (password grant клиента portal для интеграционных тестов) |
| M7 | ✅ | `Pages/Groups.cshtml` (`data-confirm`/`data-name`), `wwwroot/js/portal.js`, `wwwroot/css/portal.css`, `_Layout` без инлайн-стилей, `UseStaticFiles`; `GroupName` (whitelist); CSP + Permissions-Policy + HSTS в `deploy/idp-portal/nginx/idp-portal.site` |
| M4 | ✅ | `Program.cs` PostConfigure cookie: `SecurePolicy.Always`, `SameSite=Lax`, `OnValidatePrincipal` → `SessionValidator`; `Identity:CookieLifetime=02:00:00`; `Portal:SessionCheckInterval` (10 мин) |
| L2 | ✅ | библиотека `IdentityService`: `MapRulinkAccount` — только POST + `IAntiforgery` (GET → 405, без токена → 400), `AddAntiforgery`; `_Layout` (и demopage) — `asp-antiforgery="true"` |
| L5 | ✅ | `12-idp-portal_deploy.sh`/`update-idp-portal.sh`: ключи `700`, папка `750`; `OTech.Shared.AddCustomDataProtection`: каталог 700 на Linux, опциональное шифрование ключей сертификатом (`OTechService:DataProtection:CertificatePath`) |
| L6 | ✅ | `OTech.Shared.AddForwardHeaders(IConfiguration?)`: доверенные сети по умолчанию (loopback, 172.16.0.0/12, 192.168.0.0/16), переопределение `OTechService:ForwardedHeaders:KnownNetworks` |
| M5 | ✅ | `PortalOptions.AdminClientId/AdminClientSecret` (env `PORTAL_ADMIN_CLIENT_ID/SECRET`), `AdminTokenProvider` — клиент для `client_credentials`; compose |
| L7 | ✅ | `CreateOrganizationAsync` — префиксная коллизия alias → 400 |
| L8 | ✅ | `Program.cs` PostConfigure OIDC `OnRemoteFailure` → 400 |
| L9 | ✅ | логи по `sub` (`AdminIdOf`) вместо e-mail |
| L10 | ✅ | `/api/catalog` — политика `OrgAdminOrSuperAdmin`; `catalog.services` в `/api/me` — по роли |

**Порядок развёртывания** — `deploy/idp-portal/README.md`, «Зависимости», п. 4: сначала обновлённый `realm-bootstrap.sh`
(роль `superadmin`, audience mapper), затем образ портала; на стенде один раз `chmod 700` на каталог ключей.

## Сводка

| ID (аудита) | Приоритет | Замечание | Компонент |
|---|---|---|---|
| H2 | **P0** | Суперадмин = «аутентифицирован и нет клейма `organization`» (fail-open) | `Program.cs`, `PortalAdminService` |
| M1 | **P0** | `/api/*` не проверяет `aud` — принимает токен любого клиента realm | `appsettings.json` / env (+ mapper в Keycloak) |
| M7 | **P0** | Stored-XSS вектор на `/Groups` (имя группы в JS-атрибуте); нет CSP | `Pages/Groups.cshtml`, `Pages/Users.cshtml`, `_Layout.cshtml` |
| M4 | P1 | Cookie-сессия 8 ч sliding, самодостаточная, не отзывается при блокировке пользователя | библиотека `IdentityService` / env |
| L2 | P1 | `GET /Account/Logout` без токена (CSRF-logout) | библиотека `RulinkAccountEndpoints` |
| L5 | P1 | Ключи DataProtection на хосте `755`, без шифрования | `deploy/idp-portal/*.sh`, `OTech.Shared` |
| L6 | P1 | `ForwardedHeaders` доверяет `X-Forwarded-*` от любого peer | `OTech.Shared/GeneralDependencies.cs` |
| L7 | P2 | Коллизия префиксов организаций `orga` / `orga-x` | `PortalAdminService` |
| L8 | P2 | `/signin-oidc` с мусором → 500 + ERROR в логе | `Program.cs` (PostConfigure OIDC) |
| L9 | P2 | E-mail в логах (политика AGENTS.md) | `PortalAdminService`, страницы |
| L10 | P2 | `/api/me`, `/api/catalog` любому аутентифицированному | `Program.cs` |
| M5 (часть) | P1 | Один клиент `portal` для OIDC-логина и для Admin REST | код `AdminTokenProvider` + realm (см. `keycloak.security.md`) |

---

## H2 (P0) — SuperAdmin fail-open

**Что.** `Program.cs`:
```csharp
o.AddPolicy("SuperAdmin", p => p.RequireAuthenticatedUser().RequireAssertion(ctx =>
    !ctx.User.HasClaim(c => c.Type == KeycloakClaims.OrganizationClaim)));
```
и `PortalAdminService.IsSuperAdmin` — то же. Суперадмин — любой, у кого **нет** клейма `organization`:
пользователь вне организации / удалённый из неё; **любой токен `client_credentials`** realm'а (в service-account
токене клейма нет); пользователь, оставшийся без организации при сбое `CreateUserAsync` между
`CreateUserAsync` (создание пользователя в KC) и `AddOrgMemberAsync` (пароль ему затем задаётся через
forgot-password, т.к. `resetPasswordAllowed=true`); любой будущий клиент без scope `organization`.

**Как исправить (fail-closed).**

1. Явная realm-роль `superadmin` (создаёт только `realm-bootstrap.sh`/консоль Keycloak; в портале она не
   назначается — `ServiceCatalog.Roles` неизменен). В `realm-bootstrap.sh` (раздел 2):
   ```bash
   for role in user admin auditor superadmin; do … done
   # и суперадмину root — kc add-roles -r "$REALM" --uid "$su_id" --rolename superadmin
   ```
2. Политика и предикат:
   ```csharp
   o.AddPolicy("SuperAdmin", p => p.RequireAuthenticatedUser()
       .RequireRole("superadmin")                 // ClaimTypes.Role после RealmRolesTransformer
       .RequireAssertion(ctx => !IsServiceAccount(ctx.User)));
   // …
   static bool IsServiceAccount(ClaimsPrincipal u) =>
       u.FindFirst("preferred_username")?.Value.StartsWith("service-account-", StringComparison.Ordinal) == true;

   public static bool IsSuperAdmin(ClaimsPrincipal user)
       => user.Identity?.IsAuthenticated == true && user.IsInRole("superadmin") && !IsServiceAccount(user);
   ```
   `RequireRole` работает, т.к. `RealmRolesTransformer` уже переносит `realm_access.roles` в `ClaimTypes.Role`.
3. `CreateUserAsync`: переносить `AddOrgMemberAsync` **сразу** после `CreateUserAsync` (до ролей/групп), а при любом
   исключении после создания пользователя — компенсировать (`_kc.DeleteUserAsync(userId)` в `catch`), чтобы
   «полусозданный» пользователь не оставался в realm без организации:
   ```csharp
   var userId = await _kc.CreateUserAsync(user, ct);
   try
   {
       await _kc.AddOrgMemberAsync(org.Id!, userId, ct);   // членство — первым делом
       … роли, группы, личная группа, пароль …
   }
   catch
   {
       try { await _kc.DeleteUserAsync(userId, ct); } catch (KeycloakAdminException) { /* лог */ }
       throw;
   }
   ```
4. Тесты (`PortalApiTests`): токен без клейма `organization` и без роли `superadmin` → 403 на `/api/organizations`;
   токен `service-account-portal` (есть в `FakeKeycloakAdmin`/`MockOidcAuthority`?) → 403; токен с ролью
   `superadmin` → 200.

**Проверка.** `GET /api/organizations` с токеном обычного пользователя без организации → 403; с токеном
`client_credentials` клиента `portal` → 403; с токеном `root` → 200.

## M1 (P0) — Аудитория JWT

**Что.** `IdentityConfiguration.Audience` пусто → `ConfigureJwt` отключает `ValidateAudience`; проверяются только
подпись и `iss`. Портал принимает access-токены `demo-api`, `account`, любого будущего клиента.

**Как исправить.**
1. Keycloak, клиент `portal`: protocol mapper `oidc-audience-mapper`, `included.client.audience=portal`,
   `access.token.claim=true` (аналогично тому, что уже сделано для `demo-api` в `realm-bootstrap.sh`; добавить в тот же
   блок скрипта — см. `keycloak.security.md`, K-M1).
2. Портал, compose `deploy/idp-portal/docker-compose.yml`: `IDENTITY__AUDIENCE: portal` (или `Identity:Audience` в
   `appsettings.json`). Библиотека уже поддерживает: непустой `Audience` → `ValidateAudience=true`,
   `ValidAudience=portal`.

**Проверка.** Токен, полученный для `demo-api` (aud=demo-api), → 401 на `/api/me`; токен `portal` → 200.

## M7 (P0) — XSS-вектор на `/Groups` + CSP

**Что.** `Pages/Groups.cshtml:20` — `onsubmit="return confirm('Удалить группу @g.Name?')"`. Razor кодирует `'` как
`&#x27;`, но браузер декодирует сущности в атрибуте **до** выполнения JS → имя группы `x');alert(1);//` выполняется.
`CreateGroupAsync` запрещает только `/` и пробелы; группы с произвольными именами могут прийти из Keycloak.
Дополнительно: в `_Layout.cshtml` инлайн `<style>`, в `Users.cshtml` инлайн `<script>` → CSP с nonce/hash сейчас
невозможна; `UseStaticFiles` в портале не подключён, каталога `wwwroot` нет.

**Как исправить.**
1. `Groups.cshtml` — данные в `data-*`, JS — внешний:
   ```cshtml
   <form method="post" asp-page-handler="Delete" class="inline" data-confirm="Удалить группу" data-name="@g.Name">
   ```
   `wwwroot/js/portal.js`:
   ```js
   document.addEventListener('submit', function (e) {
       var f = e.target.closest('form[data-confirm]');
       if (f && !confirm((f.dataset.confirm || '') + ' ' + (f.dataset.name || '') + '?')) e.preventDefault();
   });
   ```
2. Инлайн-скрипт «Изменить при входе / Запретить смену пароля» из `Users.cshtml` → тот же `portal.js`;
   инлайн-стили из `_Layout.cshtml` → `wwwroot/css/portal.css`; в `Program.cs` перед `UseAuthentication`:
   `app.UseStaticFiles();`.
3. `_Layout.cshtml`: `<script src="~/js/portal.js" asp-append-version="true"></script>`,
   `<link rel="stylesheet" href="~/css/portal.css" asp-append-version="true" />`.
4. CSP — в nginx (`deploy/idp-portal/nginx/idp-portal.site`, см. `keycloak.security.md`, K-L4):
   `add_header Content-Security-Policy "default-src 'self'; frame-ancestors 'self'; form-action 'self'; base-uri 'self'; object-src 'none'" always;`
   (после переноса стилей/скриптов в статические файлы инлайн-директивы не нужны; `form-action 'self'` не мешает
   OIDC `response_mode=query`).
5. Дополнительно в `CreateGroupAsync`: разрешать только `[A-Za-z0-9._\-]` (те же `ServiceName`-подобные правила) —
   тогда даже при регрессии JS-контекст безопасен.

**Проверка.** Создать группу `x');alert(1);//` → имя отображается текстом, alert нет; заголовок CSP в ответе;
браузерная консоль без CSP-нарушений на `/Users`, `/Groups`, `/Organizations`.

## M4 (P1) — Сессия

**Что.** `CookieLifetime=8h`, `SlidingExpiration=true`, principal хранится в cookie целиком (к клеймам
`OidcAccessTokenClaims` добавляет `realm_access/groups/services`), к Keycloak на запросах не обращается.
Блокировка/удаление пользователя, снятие роли `admin` или исключение из организации в Keycloak **не действует до 8 ч**
(продлевается при активности). `Cookie.SecurePolicy` — `SameAsRequest` (корректно, пока `X-Forwarded-Proto` за nginx).

**Как исправить.**
1. Библиотека `DependencyInjection.ConfigureCookie`:
   ```csharp
   o.Cookie.SecurePolicy = CookieSecurePolicy.Always;      // админ-портал — только HTTPS
   o.Cookie.SameSite = SameSiteMode.Lax;                   // уже дефолт; зафиксировать явно
   o.Events.OnValidatePrincipal = async ctx => {           // периодическая проверка в Keycloak
       var last = ctx.Properties.GetString("portal.lastChecked");
       if (last is null || DateTimeOffset.UtcNow - DateTimeOffset.Parse(last) > TimeSpan.FromMinutes(10))
       {
           var checker = ctx.HttpContext.RequestServices.GetRequiredService<SessionUserChecker>();
           if (!await checker.IsActiveAsync(ctx.Principal!)) { ctx.RejectPrincipal(); return; }
           ctx.Properties.SetString("portal.lastChecked", DateTimeOffset.UtcNow.ToString("O"));
           ctx.ShouldRenew = true;
       }
   };
   ```
   `SessionUserChecker` в портале: `GET /admin/realms/rulink/users/{sub}` → `enabled`, роли; кэш 60 с.
2. Env портала: `IDENTITY__COOKIELIFETIME=02:00:00` (2 ч sliding) — уже поддерживается `IdentityConfiguration`.
3. `UpdateUserAsync`/`DeleteUserAsync`: при самоизменении/самоудалении — `HttpContext.SignOutAsync()`.
   Отзыв «мгновенно» даст серверный store (см. ниже) либо `OnValidatePrincipal` из п. 1.

**Проверка.** Заблокировать пользователя в Keycloak → через ≤ 10 мин (или 2 ч без п. 1) `/api/me` → 401/302;
в браузере cookie `rulink_idp*` имеет `Secure; HttpOnly; SameSite=Lax`.

## L2 (P1) — Logout только POST

**Что.** `RulinkAccountEndpoints.MapRulinkAccount`: `MapMethods(LogoutPath, [GET, POST])` → `<img
src="https://idp-portal.rulink.io/Account/Logout">` на любом сайте разлогинивает пользователя (подтверждено: GET →
302 на end_session_endpoint).

**Как исправить.** `endpoints.MapMethods(config.LogoutPath, [HttpMethods.Post], …).ValidateAntiforgery()` —
в Razor Pages antiforgery уже зарегистрирована, `<form method="post">` в `_Layout` генерирует
`__RequestVerificationToken`. Если GET-выход нужен для совместимости — только с одноразовым токеном в ссылке.

**Проверка.** `GET /Account/Logout` → 405; `POST` без токена → 400; `POST` из формы — выход.

## L5 (P1) — Ключи DataProtection

**Что.** `12-idp-portal_deploy.sh` / `update-idp-portal.sh`: `sudo chmod -R 755 "${SERVICE_DIR}"` → каталог
`data-protection-keys/` (mount volume `/opt/services/idp-portal`) читаем всеми пользователями хоста. Ключи не
шифруются (`PersistKeysToFileSystem` без `ProtectKeysWith*`). Тот, кто прочитает ключи, подделает cookie-сессию
с любыми клеймами (в т.ч. SuperAdmin) и antiforgery-токены.

**Как исправить.**
- `12-idp-portal_deploy.sh` (`makeServiceVolumes`) и `update-idp-portal.sh`:
  ```bash
  sudo chown -R "${CONTAINERUSER}":"${CONTAINERUSER}" "${SERVICE_DIR}"
  sudo chmod 750 "${SERVICE_DIR}" "${SERVICE_DIR}/logs"
  sudo chmod -R 700 "${SERVICE_DIR}/data-protection-keys"     # только uid 1654
  ```
- `OTech.Shared.GeneralDependencies.AddCustomDataProtection`: шифровать ключи при хранении
  (`.ProtectKeysWithX509Certificate(cert)` / `ProtectKeysWithDpapiNG` в Windows-средах) либо, как минимум,
  `.SetApplicationName("idp-portal")` для изоляции ключей между сервисами, использующими общий каталог.

**Проверка.** `ls -ld /opt/services/idp-portal/data-protection-keys` → `drwx------ 1654 1654`; после рестарта
контейнера сессии живы (ключи сохраняются), у другого пользователя хоста нет доступа.

## L6 (P1) — ForwardedHeaders

**Что.** `AddForwardHeaders`: `KnownProxies.Clear(); KnownIPNetworks.Clear();` → при пустых списках middleware
принимает `X-Forwarded-For/Host/Proto` от любого peer. Сейчас контейнер слушает только `127.0.0.1:10013`, и nginx
переопределяет заголовки (проверено подстановкой `X-Forwarded-Host: evil.example` → Location/cookie не изменились),
но любая смена привязки порта / появление второго proxy делает это exploitable (подделка scheme/host/client IP,
`redirect_uri`, `Secure` у cookie).

**Как исправить.** `OTech.Shared/WebAppServicesExtensions/GeneralDependencies.cs`:
```csharp
options.KnownProxies.Clear();
options.KnownIPNetworks.Clear();
options.KnownIPNetworks.Add(new IPNetwork(IPAddress.Parse("172.16.0.0"), 12)); // docker/compose-сети стенда
// или конкретный gateway: options.KnownProxies.Add(IPAddress.Parse("172.17.0.1"));
```
и `ForwardLimit = 1` (уже). Проверить, что `snippets/httpsite.conf` задаёт `proxy_set_header X-Forwarded-For
$proxy_add_x_forwarded_for; X-Forwarded-Proto $scheme; X-Forwarded-Host $host;`.

**Проверка.** Запрос с `X-Forwarded-Proto: http` через nginx → cookie всё ещё с `Secure`; лог показывает реальный
IP клиента, а не значение из клиентского `X-Forwarded-For`.

## M5-часть (P1) — Разделить учётные данные OIDC-логина и Admin REST

**Что.** `AdminTokenProvider` берёт `_identity.ClientId/ClientSecret` — те же, что для OIDC-логина. Один секрет =
вход в портал как клиент + `manage-users` в Admin REST (+ через H2 — SuperAdmin API).

**Как исправить (код).** `PortalOptions`: `AdminClientId`, `AdminClientSecret` (env `PORTAL__ADMINCLIENTSECRET`);
`AdminTokenProvider` использует их. Клиенты в Keycloak — см. `keycloak.security.md`, K-M5.

## L7 (P2) — Коллизия префиксов организаций

**Что.** `IsOwnOrgGroupName(alias, name)` = `StartsWith(alias + "-")`; alias по regex `^[a-z0-9][a-z0-9-]{1,30}$`
допускает `orga-x` → админ `orga` видит/удаляет группы `orga-x-*`.

**Как исправить.** В `CreateOrganizationAsync`: отклонять alias, который является префиксом (через `-`) уже
существующего alias'а, или наоборот:
```csharp
var all = (await _kc.ListOrganizationsAsync(ct)).Select(o => o.Alias!).ToList();
if (all.Any(a => a.StartsWith(alias + "-", StringComparison.Ordinal) || alias.StartsWith(a + "-", StringComparison.Ordinal)))
    errors.Add($"alias '{alias}' конфликтует по префиксу с существующей организацией");
```
Надёжнее — хранить атрибут группы `org=<alias>` при создании и проверять принадлежность по нему.

## L8 (P2) — `/signin-oidc` → 500

**Что.** Любой `GET /signin-oidc?code=…&state=…` с мусором → `OpenIdConnectProtocolException` → 500 и ERROR в логе
(лог-флуд; страница при этом корректная, без деталей). Также `/Error` показывает `Exception.Message`.

**Как исправить.** `Program.cs`:
```csharp
builder.Services.AddOptions<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme).PostConfigure(o =>
{
    o.Events.OnRemoteFailure = ctx =>
    {
        ctx.HandleResponse();
        ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
        ctx.Response.ContentType = "text/html; charset=utf-8";
        return ctx.Response.WriteAsync("<html><body><h1>Вход не завершён</h1><p>Ответ IdP некорректен или устарел. <a href=\"/\">Начать заново</a>.</p></body></html>");
    };
});
```
`Pages/Error.cshtml.cs` — в Production не показывать `Error.Message`, только в Development.

## L9 (P2) — E-mail в логах

**Что.** `PortalAdminService`: `LogInformation("админ {Admin} создал пользователя {Email} …")` — e-mail
администратора и пользователя в логе (политика AGENTS.md: не логировать e-mail).

**Как исправить.** Логировать `sub`/id и организацию: `"админ {AdminId} создал пользователя {UserId} в организации
{Org}"` — `admin.FindFirst("sub")`, `userId`, `org.Alias`. То же в `Users.cshtml.cs` (`CreatedMessage` — только
в TempData, не в лог).

## L10 (P2) — `/api/me`, `/api/catalog`

**Что.** Любому аутентифицированному (включая пользователей без роли `admin`) отдают весь реестр имён сервисов
(объединение `availableServices` всех организаций) — минимальная утечка.

**Как исправить.** Политика `OrgAdminOrSuperAdmin` (`RequireAssertion(ctx => IsSuperAdmin || (IsInRole("admin") &&
HasClaim(organization)))`) для `/api/catalog`; в `/api/me` поле `catalog.services` — только своей организации для
OrgAdmin, реестр — для SuperAdmin (как на обзорной странице `/`).

---

## Что уже сделано правильно (не трогать)

- Все страницы под `[Authorize]`/политиками, `/api/*` — только Bearer (cookie на API не действует → CSRF к API
  невозможен); Razor Pages POST — antiforgery.
- PKCE, `response_type=code`, `MapInboundClaims=false`, валидация `iss`/`exp`/подписи; `alg=none`/поддельные
  токены → 401 (проверено).
- Org-изоляция (`EnsureOwnOrgMemberAsync` перед каждым изменением), роли фиксированы, сервисы ⊆ availableServices;
  69 тестов.
- Секреты только в env; контейнер не-root; порт `127.0.0.1:10013`; заголовки nosniff/XFO/Referrer/CORP;
  `Cache-Control: no-store`; Error-страница без стека.

## Чек-лист

- [ ] H2: роль `superadmin` + fail-closed политика + `IsServiceAccount`; org-членство сразу после создания пользователя + компенсация; тесты
- [ ] M1: audience mapper в Keycloak + `IDENTITY__AUDIENCE=portal`
- [ ] M7: `data-*` + внешний JS/CSS, `UseStaticFiles`, CSP в nginx, whitelist символов имени группы
- [ ] M4: `SecurePolicy.Always`, `CookieLifetime` 2 ч, `OnValidatePrincipal`
- [ ] L2: logout только POST + `ValidateAntiforgery`
- [ ] L5: `chmod 700` на ключи (deploy-скрипты), шифрование ключей в `OTech.Shared`
- [ ] L6: `KnownIPNetworks` docker-сетей вместо trust-all
- [ ] M5: отдельный клиент для Admin REST (`Portal:AdminClientId/Secret`)
- [ ] L7, L8, L9, L10
- [ ] CHANGELOG-запись; `dotnet test tests/Portal.Tests` зелёные
