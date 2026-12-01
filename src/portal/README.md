# portal — ASP.NET 10 портал администратора (task-07, PRD P4)

CRUD пользователей и групп **своей** организации, назначение ролей/сервисов, смена пароля;
суперадмин управляет организациями и их `availableServices`. Поверх Keycloak Admin REST API;
org-изоляция — в логике портала (`PortalAdminService` — единственное место инвариантов).

## Как устроено

| Компонент | Что делает |
|---|---|
| Аутентификация | библиотека `IdentityService` (каталог `../IdentityService` рядом с репозиторием): `AddRulinkIdentityService` в режиме **Hybrid** — диспетчер схем, cookie + OIDC, JWT Bearer, `RealmRolesTransformer` (realm-роли), перенос клеймов контракта в сессию, хелперы `KeycloakClaims`. Собственных схем и хелперов в портале нет; параметры — секция `Identity` (см. «Конфигурация») |
| OIDC-логин (UI) | confidential-клиент `portal` (создаётся init-скриптом task-02): authorization code + PKCE; cookie-сессия `rulink_idp` (8 ч, sliding), `SaveTokens=false` — токены порталу не нужны. Роли и `organization` довносятся из access-токена, если их нет в ID-токене (`OidcAccessTokenClaims`), поэтому политики UI не зависят от мапперов realm |
| Выход | `POST /Account/Logout` — эндпоинт библиотеки (`MapRulinkAccount`): удаление cookie + завершение сессии в Keycloak (`end_session_endpoint`), возврат на `/` |
| API `/api/*` | Bearer-JWT realm `rulink` (подпись + `iss`; `Audience` пуст — `aud` не проверяется, контракт §3). Запрос с заголовком `Authorization: Bearer` на любом маршруте тоже аутентифицируется JWT: невалидный токен — 401 вместо редиректа на логин |
| Admin REST | сервис-аккаунт того же клиента `portal` (client_credentials; `AdminTokenProvider` кэширует токен, учётные данные — `Identity:ClientId/ClientSecret`); адрес Admin REST — `Portal:KeycloakBaseUrl`. Список организаций запрашивается с `briefRepresentation=false` (по умолчанию KC 26 отдаёт его **без** `attributes`), а если атрибутов всё равно нет — дочитывается `GET /organizations/{id}` |
| Инварианты | `PortalAdminService`: org-изоляция (403), `services ⊆ availableServices` организации — набор из Keycloak (400), фиксированные роли, префикс групп `<org>-`, личная группа `<org>-<username>_<domain>` у каждого созданного порталом пользователя (создаётся, если её нет, пользователь — её член) |
| availableServices | мастер-данные о доступных организации сервисах — **Keycloak**: атрибут организации `availableServices`, значения — строки-имена сервисов (task-12). Оттуда берутся чекбоксы «Сервисы» на `/Users` и `/Users/{id}` и `GET /api/services`. Надписи — `ServiceDirectory` из `Data/services.yml` (см. ниже): нет записи — показывается само значение атрибута. **Локального каталога сервисов в портале нет**: формы суперадмина (`/Organizations`) и `GET /api/catalog` берут реестр имён, уже известных Keycloak (объединение `availableServices` всех организаций), новое имя суперадмин вводит сам; портал проверяет только формат имени (`ServiceName`: 1–64 символа, латиница/цифры/`.`, `_`, `-`, без пробелов — атрибут `services` и клейм идут через пробел) |
| Страницы UI | `/` обзор · `/Users` список (колонка «Сервисы» — с названиями) + создание (в строке кнопка «редактировать»; разделы формы: «Доступные сервисы» — чекбоксы availableServices организации из Keycloak, в столбик; «Пароль» — пароль, «Изменить при входе» (по умолчанию) и «Запретить смену пароля» — взаимоисключающие, отмеченный блокирует второй; см. «Создание пользователя» ниже) · `/Users/{id}` карточка пользователя: имя/фамилия, активность, роль, группы, сервисы (заменяются целиком; чекбоксы — из Keycloak, назначенные пользователю отмечены, вне набора организации — disabled и при сохранении снимаются), установка пароля (`Pages/Users/Edit.cshtml`; те же `PortalAdminService`, что и `PUT /api/users/{id}`, ошибки валидации — в форме, чужая организация → 403) · `/Groups` · `/Organizations` (суперадмин: таблица организаций с `availableServices` из Keycloak; создание — чекбоксы реестра известных Keycloak имён + поле «Новые сервисы»; изменение набора — выбрать организацию → форма с отмеченным текущим набором, замена целиком) |
| Структура кода | папка = подпространство имён `Portal.<Папка>`: `Program.cs` — только composition root (конфигурация, политики, pipeline); `Services/` — `PortalAdminService` (инварианты), `SessionValidator`, `ServiceDirectory`; `Models/` — запросы/выдача API и UI (`PortalModels.cs`: `CreateUserRequest`, `UpdateUserRequest`, `Portal*View`), `ServiceCatalog`, правила имён `GroupName`/`ServiceName`, исключения `Portal*Exception`; `Configuration/` — `PortalOptions`, `Configuration`; `KeycloakAdmin/` — клиент Admin REST; `MinimalApi/` — маршруты `/api/*`; `Pages/` — Razor Pages |

Запреты (PRD FR 6): портал **не позволяет** создавать realm-роли (только `user`/`admin`/`auditor`)
Элементы scope (сервисы) организации задаёт суперадмин: формы `/Organizations` предлагают имена, уже известные
Keycloak, и принимают новые (локального каталога в портале нет). Какие сервисы доступны
конкретной организации, решает Keycloak (атрибут `availableServices`; task-12). Суперадмин — пользователь с явной realm-ролью
**`superadmin`** (создаёт `realm-bootstrap.sh` — seeded `root@rulink.example`; порталом не назначается). До 01.12.2026
суперадмином считался любой аутентифицированный без клейма `organization` — fail-open (аудит безопасности, H2).

## Запуск (dev)

Keycloak должен работать (`deploy/docker-compose.yml` + `deploy/init-realm.sh`, task-01/02):

```bash
cd src/portal
export PORTAL_CLIENT_SECRET=…   # из .env (PORTAL_CLIENT_SECRET, выдаёт init-скрипт)
dotnet run --urls http://127.0.0.1:10030
```

- Портал: http://127.0.0.1:10030 (redirect URI `http://127.0.0.1:10030/*` — дефолт
  `PORTAL_REDIRECT_URIS` из `.envexample`,task-02; он же покрывает `/signin-oidc` и возврат
  после выхода `/signout-callback-oidc`)
- Вход: админ организации — `alice@orga.example.com` (orga) / `dave@orgb.example.com` (orgb);
  суперадмин — `root@rulink.example` (пароли — `INIT_DEMO_PASSWORD` из `.env`)
- После обновления на версию с аудита 01.12.2026 выполните `deploy/init-realm.sh` ещё раз (идемпотентно): скрипт
  создаёт роль `superadmin` (без неё `root` — обычный пользователь), audience mapper `portal-audience` (без него
  `/api/*` отвечает 401 — `Identity:Audience=portal`) и, при `PORTAL_DIRECT_GRANTS=true`, password grant клиента portal
- Выход — «Выход» в шапке (`POST /Account/Logout`)

### Конфигурация

Аутентификация — секция `Identity` библиотеки (`appsettings.json`, переопределяется env `Identity__*`):

| Ключ | Значение | Что |
|---|---|---|
| `Authority` | `http://127.0.0.1:10020/realms/rulink` | адрес realm: issuer токенов, discovery/JWKS, OIDC-эндпоинты |
| `Mode` | `Hybrid` | `/api/*` и запросы с Bearer — JWT, остальное — cookie + OIDC-логин |
| `ClientId` | `portal` | confidential-клиент: OIDC-логин и client_credentials сервис-аккаунта |
| `ClientSecret` | только env | `IDENTITY__CLIENTSECRET`; если не задан — `PORTAL_CLIENT_SECRET` (та же переменная `.env`, которой init-скрипт создаёт клиента). Без секрета портал не стартует |
| `SaveTokens` | `false` | access/refresh-токены в cookie не сохраняются (порталу не нужны; cookie меньше; при выходе клиент передаётся в Keycloak как `client_id`) |
| `Audience` | `portal` | строгая проверка `aud` access-токенов `/api/*`: принимаются только токены, выпущенные клиенту `portal` (audience mapper `portal-audience` на клиенте — `realm-bootstrap.sh`). Токены `demo-api`/других клиентов → 401 (аудит 01.12.2026, M1) |
| `CookieLifetime` | `02:00:00` | срок cookie-сессии (sliding; было 8 ч по умолчанию библиотеки) — аудит M4 |

Прочие ключи (`ApiPathPrefixes`, `CookieName`, `LogoutPath`…) — значения по умолчанию
библиотеки (см. её README). Настройки вне аутентификации — секция `Portal` (env `Portal__*`): `Realm` (`rulink`),
`KeycloakBaseUrl` (адрес Admin REST), `SessionCheckInterval` (`00:10:00`; `Timeout.InfiniteTimeSpan` = выключено) —
как часто cookie-сессия сверяется с Keycloak (`SessionValidator`: пользователь существует и `enabled`, состоит в организации
из клейма, прикладные роли не менялись; иначе сессия завершается; недоступность Admin REST сессию не рвёт),
`AdminClientId`/`AdminClientSecret` — отдельный сервис-клиент для Admin REST (M5; пусто — клиент OIDC-логина `portal`;
секрет только из env `PORTAL__ADMINCLIENTSECRET` / `PORTAL_ADMIN_CLIENT_SECRET`, без секрета портал не стартует).

Cookie сессии: `Secure` всегда (`SecurePolicy.Always`), `HttpOnly`, `SameSite=Lax`, непостоянная (закрывается с браузером;
срок — в тикете). Выход `/Account/Logout` — только POST с antiforgery-токеном формы (GET → 405, POST без токена → 400).

### Безопасность (аудит 01.12.2026 — `docs/portal.security.md`)

| Что | Как |
|---|---|
| SuperAdmin | fail-closed: роль `superadmin` + не сервис-аккаунт (`preferred_username` не `service-account-*`); пользователь без клейма `organization` суперадмином не является |
| создание пользователя | членство в организации — сразу после `CreateUserAsync`; сбой на любом следующем шаге → пользователь удаляется (компенсация), «полусозданных» без организации не остаётся |
| группы | имя: 1–100 символов, буквы (латиница/кириллица), цифры, `.`, `_`, `-` (`GroupName`); подтверждение удаления — `data-*` + внешний JS, не JS в `onsubmit` |
| организации | alias не может быть префиксом (через `-`) существующего alias'а и наоборот (`orga` / `orga-x` — коллизия групп по префиксу) |
| статические файлы | `wwwroot/css/portal.css`, `wwwroot/js/portal.js` (`UseStaticFiles`), без инлайн `<style>/<script>` → в nginx CSP `default-src 'self'` + HSTS (`deploy/idp-portal/nginx/idp-portal.site`) |
| `/signin-oidc` | некорректный/устаревший ответ IdP → 400 с пояснением (не 500 + ERROR в логе) |
| логи | e-mail в лог не пишется — id (`sub`) пользователя и администратора |
| `/api/catalog` | только админ организации / суперадмин; `catalog.services` в `/api/me` — реестр суперадмину, своя организация — админу, пусто — остальным |

Неверный секрет (в отличие от отсутствующего) на старте не виден: портал запускается, но первый же логин
падает с 500 — `OpenIdConnectProtocolException: invalid_request, Authentication failed` (так Keycloak 26
отвечает 401 на push-авторизацию, PAR, конфиденциальному клиенту с неверным секретом).

Контейнер: `Dockerfile` (SDK → ASP.NET Core 10.0.15, не-root) собирает проект через именованные
контексты BuildKit — `IdentityService` и `OTech.Shared` лежат вне репозитория (команда сборки —
`deploy/idp-portal/README.md`). Деплой на стенд srv-05 — https://idp-portal.rulink.io (порт
`127.0.0.1:10013`): папка `deploy/idp-portal/` (compose-фрагмент общего `rulink-compose`, nginx-сайт,
скрипты `11-/12-/update-`, `resources/nlog.config`). В dev-compose фазы 1 портал по-прежнему
не включён (issuer/redirect по `127.0.0.1:10020`, hostname v2) — dev-режим `dotnet run` на хосте.
В контейнере важно: `/opt` монтируется с рабочей папки сервиса (`resources/nlog.config`);
при наличии `resources/appsettings.json` приложение читает **только** его + env (сброс источников
в `WebAppServicesExtensions.AddCustomConfiguration`); ключи DataProtection — на volume
(`OTECHSERVICE__PERSISTENTKEY=/opt/data-protection-keys`, права каталога 700 — аудит L5), контейнер работает от uid 1654.

### Справочник сервисов `Data/services.yml`

Названия сервисов для UI (task-12): Keycloak хранит только имена (атрибут организации `availableServices` — строки),
а человекочитаемые `title`/`url`/`description` лежат в `src/portal/Data/services.yml`:

```yaml
services:
  - cadastralservice:          # ключ = значение атрибута availableServices / атрибута services пользователя
      title: Получение кадастровых данных
      url: https://cadastral.rulink.io
      description: …
```

- Читается один раз при старте (`ServiceDirectory`, YamlDotNet) из `{ContentRootPath}/Data/services.yml`
  — при `dotnet run` это каталог проекта, в контейнере — `/app`.
- Нет записи для сервиса → UI показывает само значение атрибута; файла нет / YAML битый → названия не отображаются
  вообще (портал работает), причина — в лог при старте.
- **Файл обязан попадать в bin и publish** — `Portal.csproj`: `<None Update="Data\services.yml">` с
  `CopyToOutputDirectory` и `CopyToPublishDirectory` (`Always`). Образ собирается через `dotnet publish`
  (`Dockerfile`), поэтому файл уезжает внутри образа; при любой другой публикации проверяйте, что `Data/services.yml`
  есть в выходном каталоге (без него в UI останутся только имена сервисов).

### Создание пользователя: личная группа и пароль

- **Личная группа.** Вместе с пользователем создаётся группа `<orgAlias>-<username>_<domain>` — email (нижний регистр)
  с «@» → «_» и префиксом организации (`PortalAdminService.PersonalGroupName`): `ivan.petrov@orga.example.com` в `orga`
  → `orga-ivan.petrov_orga.example.com`. Если группа уже есть (пользователя пересоздали), она переиспользуется; пользователь
  в неё включается. Группа обычная (верхнего уровня, с префиксом организации): видна на `/Groups` и в списках назначения групп,
  попадает в клейм `groups`. Существующая группа ищется по точному имени (`GET /groups?search=&exact=true`), а не по полному
  списку — личных групп по одной на пользователя, лимит списка (500) здесь не годится. На `/Users/{id}` членство в ней
  пока не защищено (снимается галочкой «группы заменяются целиком») — отдельное решение.
- **«Изменить при входе»** (по умолчанию) — пароль временный: `PUT /users/{id}/reset-password` с `temporary=true` →
  required action `UPDATE_PASSWORD`, при первом входе Keycloak потребует сменить пароль.
- **«Запретить смену пароля»** — сохраняется атрибут пользователя `passwordChangeDisabled=true`, пароль ставится
  постоянный. **Сам Keycloak 26 не запрещает смену пароля отдельному пользователю**: в Account Console кнопка «Update» у пароля
  идёт через application-initiated action (`kc.action=update_password`) без проверки прав (сверено по исходникам 26.7.5 —
  `UpdatePassword.initiatedActionSupport() = SUPPORTED`), а «Забыли пароль?» включена realm-wide. Отключить смену пароля
  можно только для всего realm (Authentication → Required actions → Update Password → Enabled: off), но это же отключает
  и «Изменить при входе». Признак — данные для приложений (скрыть смену пароля в своих UI); решение о принудительной
  блокировке — за владельцем. Флаги взаимоисключающие: в UI отмеченный блокирует второй (заблокированный чекбокс в форму
  не отправляется), сервер отвечает 400, если пришли оба.
- Без пароля пользователь создаётся (пароль задаётся на странице пользователя). Признак и пароль на странице `/Users/{id}`
  пока не меняются — только при создании.

## API

| Endpoint | Кто | Что |
|---|---|---|
| `GET /api/me` | любой аутентифицированный | клеймы; `catalog.roles` — фиксированные роли портала, `catalog.services` — что пользователь видит в UI: реестр имён из Keycloak (объединение `availableServices`) — суперадмину, availableServices своей организации — админу, `[]` — остальным |
| `GET /api/catalog` | admin своей org / суперадмин | `roles` — фиксированные роли портала, `services` — реестр имён из Keycloak (объединение `availableServices` всех организаций); обычный пользователь → 403 |
| `GET /api/services` | admin своей org | availableServices СВОЕЙ организации из Keycloak: `[{name, title}]` — что можно назначать пользователям (тот же источник, что чекбоксы `/Users`) |
| `GET /api/users?search=` | admin своей org | пользователи своей организации |
| `GET/PUT/DELETE /api/users/{id}` | admin своей org | пользователь своей org (чужая → 403) |
| `POST /api/users` | admin своей org | создать: email, firstName/lastName, role, groups[], services[], password, `temporaryPassword` (сменить при первом входе), `passwordChangeDisabled` (признак «запретить смену пароля»; вместе с `temporaryPassword` → 400). Пользователь получает личную группу `<org>-<username>_<domain>` |
| `POST /api/users/{id}/password` | admin своей org | смена/сброс: `{password, temporary}` (temporary → required action UPDATE_PASSWORD) |
| `GET/POST/DELETE /api/groups[/{id}]` | admin своей org | группы своей org; имя создаётся с префиксом `<org>-`; допустимые символы имени — буквы (латиница/кириллица), цифры, `.`, `_`, `-` (иначе 400) |
| `GET/POST /api/organizations`, `PUT /api/organizations/{alias}` | суперадмин (роль `superadmin`) | организации и `availableServices` (имена — уже известные Keycloak или новые; недопустимое имя → 400); alias — префиксная коллизия с существующим (`orga` / `orga-x`) → 400 |

Ошибки: 400 (валидация, `details[]`), 403 (org-изоляция / нет роли), 404, 502 (Keycloak недоступен).

Код: маршруты — классы в `MinimalApi/` (регистрация одним вызовом `app.MapPortalApi()` в `Program.cs`, группа `/api`):
`MeEndpoints` (`/me`), `CatalogEndpoints` (`/catalog`, `/services`), `UsersEndpoints`, `GroupsEndpoints`, `OrganizationsEndpoints`;
body-модели `PasswordRequest`/`GroupRequest`/`CreateOrgRequest`/`UpdateOrgRequest` — рядом с эндпоинтами,
`CreateUserRequest`/`UpdateUserRequest` — общие с UI, в `Models/PortalModels.cs`. Маппинг ошибок выше — `ApiErrorHandling.UseApiErrorHandling`.

```bash
# токен администратора для API портала — только с aud=portal (Identity:Audience): клиент portal (confidential).
# dev-only: password grant клиента portal включается PORTAL_DIRECT_GRANTS=true (.envexample) + init-realm.sh;
# токен demo-api (aud=demo-api) портал отклоняет (401)
TOKEN=$(curl -s http://127.0.0.1:10020/realms/rulink/protocol/openid-connect/token \
  -d grant_type=password -d client_id=portal -d client_secret="$PORTAL_CLIENT_SECRET" \
  -d username=alice@orga.example.com -d password="$INIT_DEMO_PASSWORD" | jq -r .access_token)

curl -s http://127.0.0.1:10030/api/users -H "Authorization: Bearer $TOKEN" | jq .
curl -s -X POST http://127.0.0.1:10030/api/users -H "Authorization: Bearer $TOKEN" \
  -H 'Content-Type: application/json' \
  -d '{"email":"new.user@orga.example.com","role":"user","groups":["orga-team-a"],
       "services":["cryptoservice"],"password":"Temp-Passw0rd","temporaryPassword":true}'
# пользователь org B от alice → 403:
curl -s -o /dev/null -w '%{http_code}\n' http://127.0.0.1:10030/api/users/<dave-id> -H "Authorization: Bearer $TOKEN"
```

## Тесты

```bash
dotnet test src/portal/tests/Portal.Tests     # 89/89 — без Keycloak (мок IdP + мок Admin REST)
```

- `PortalApiTests` (41): орг-изоляция, валидации, суперадмин, анонимный `/api` → 401, UI-challenge → редирект на IdP;
  availableServices читаются из атрибутов организации Keycloak (список — с `briefRepresentation=false`, fallback —
  `GET /organizations/{id}`), сервис, известный только Keycloak, назначается; `GET /api/services` — availableServices своей
  организации; `/api/catalog` и `/api/me` — реестр имён из Keycloak (объединение availableServices; значение атрибута,
  не являющееся именем, в реестр не попадает); суперадмин задаёт новое имя (после создания оно в реестре), недопустимое имя → 400;
  личная группа `<org>-<username>_<domain>` создаётся по email и переиспользуется при пересоздании (префикс организации
  не даёт пересечься с другой), флаги пароля `temporaryPassword`/`passwordChangeDisabled` вместе → 400;
  аудит безопасности 01.12.2026: токен другой аудитории (`demo-api`) → 401; пользователь без клейма `organization` и без роли
  `superadmin`, токен `service-account-*` → 403 на `/api/organizations`; роль `superadmin` через портал не назначается (400);
  при сбое шага после создания пользователя он удаляется (компенсация); имя группы вне правила → 400 (кириллица допустима);
  alias организации с префиксной коллизией → 400; `/api/catalog` обычному пользователю → 403, `catalog.services` в `/api/me`
  по роли; отдельный сервис-клиент Admin REST (`Portal:AdminClientId/Secret`) используется для `client_credentials`.
- `PortalAuthTests` (11) — то, что даёт библиотека: настоящий OIDC-вход (code flow через мок-Keycloak:
  обмен кода с секретом клиента и PKCE, клеймы контракта из access-токена → политика OrgAdmin в UI),
  суперадмин — роль `superadmin` (без неё пользователь без организации → 403 на `/Organizations`),
  выход `/Account/Logout` — только POST с antiforgery-токеном (GET → 405, POST без токена → 400; редирект на
  `end_session_endpoint`, удаление cookie), подделанный `/signin-oidc` → 400 (не 500), заголовок Bearer
  вне `/api` → 401 вместо редиректа, старт без секрета клиента, макет без инлайн `<script>/<style>` (статические
  `portal.css`/`portal.js`).
- `PortalSessionTests` (6) — cookie-сессия (аудит M4): отключение пользователя в Keycloak, исключение из организации,
  снятие роли admin → сессия завершается на следующем запросе (redирект на логин, cookie удалена); недоступность
  Admin REST сессию не рвёт; cookie `Secure; HttpOnly; SameSite=Lax`, срок тикета 2 ч; в пределах интервала
  `SessionCheckInterval` повторная проверка не выполняется.
- `PortalUserEditPageTests` (10) — страница `/Users/{id}` после настоящего OIDC-входа: кнопка в списке,
  данные пользователя в форме, «Сохранить» (профиль/роль/группы/сервисы; PRG + баннер TempData), ошибка
  валидации без частичных изменений, antiforgery (POST без токена → 400), установка пароля,
  чужая организация и суперадмин → 403; чекбоксы сервисов — из атрибута организации в Keycloak, с названиями
  из `Data/services.yml`, назначенные пользователю отмечены. Формы отправляются как из браузера (cookie antiforgery/TempData).
- `PortalUsersPageTests` (7) — форма «Создать пользователя» на `/Users`: успех → только зелёная плашка с тем,
  что назначено (роль/группы/сервисы/пароль), и пользователь создан целиком (в т.ч. членство в организации —
  Keycloak отвечает там `201 Created`, а не 204); дубль email → только красная; чекбоксы «Доступные сервисы» —
  availableServices организации из Keycloak в столбик, с названиями, подделанный чекбокс → красная. Разделы формы
  «Доступные сервисы»/«Пароль»; «Изменить при входе» отмечен, «Запретить смену пароля» — нет, рядом скрытые `false`
  (заблокированный чекбокс в форму не идёт); подача обоих флагов → красная и ничего не создано; личная группа
  `<org>-<username>_<domain>` у каждого нового пользователя (в т.ч. в плашке).
  Общий помощник `FormSession` (cookie-сессия OIDC + antiforgery + TempData) — и для страницы `/Users/{id}`.
- `ServiceDirectoryTests` (7) — разбор `Data/services.yml` (BOM/CRLF, список `имя: {title,url,description}`),
  fallback на имя без записи/при отсутствии файла/при битом YAML, дубли; настоящий файл — через DI тест-хоста.
- `PortalOrganizationsPageTests` (5) — `/Organizations` после настоящего OIDC-логина суперадмина: таблица и чекбоксы —
  из Keycloak (новое имя у организации появляется чекбоксом); создание организации — отмеченные имена реестра + новые
  из текстового поля (после создания новое имя уже в реестре); изменение набора в два шага (`?alias=` → форма
  с отмеченным текущим набором, замена целиком); подделанный чекбокс с недопустимым именем → красная плашка,
  ничего не создано; админ организации → 403.
- `PortalIndexPageTests` (2) — обзорная `/`: админ организации видит availableServices своей организации, суперадмин —
  реестр всех известных Keycloak имён; роли — по-прежнему константы портала.


Интеграционные тесты против живого Keycloak + портала — `tests/Identity.IntegrationTests` (task-08).
