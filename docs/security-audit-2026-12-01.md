# Аудит безопасности idp-portal.rulink.io — 2026-12-01

Объект: портал администратора **https://idp-portal.rulink.io** (образ `idp-portal:latest`, `main` `1a15b5f`,
деплой 2026-11-30 23:52) и его IdP **https://idp.rulink.io** (Keycloak 26.7.5, realm `rulink`) — вход в портал
проходит через Keycloak, поэтому защита от несанкционированного входа проверялась на обеих сторонах.

## 1. Резюме

| Итог | Оценка |
|---|---|
| Портал как приложение (код + конфигурация + HTTP-поведение) | **хорошо**: все страницы/API закрыты аутентификацией, токены проверяются корректно, org-изоляция в одном месте и покрыта тестами (69/69), секреты вне репозитория, контейнер не-root, порты наружу не торчат, TLS 1.3, базовые security-заголовки есть |
| Конфигурация окружения (стенд srv-05 / realm) | **слабо**: демо-учётные записи с общим паролем в продуктовом IdP, fail-open логика суперадмина, консоль админа Keycloak открыта в Интернет, password grant включён, нет MFA, сессия не отзывается |
| Известные уязвимости компонентов | **чисто**: Keycloak 26.7.5 закрывает все CVE из advisory-списка (включая критический CVE-2026-18963 от 19.11.2026, патч 26.7.2); .NET 10.0.15 — актуальный патч |

Найдено: **3 высоких**, **8 средних**, **11 низких** замечаний. Критических подтверждённых нет, но H1 до проверки
владельца следует считать потенциально критическим.

| # | Уровень | Находка | Где |
|---|---|---|---|
| H1 | High (потенциально Critical) | В продуктовом realm созданы seed-пользователи `alice@…`, `bob@…`, `carol@…`, `dave@…`, `erin@…` и суперадмин `root@rulink.example` (realm-admin) с общим паролем `INIT_DEMO_PASSWORD` | стенд / realm |
| H2 | High | Суперадмин = «аутентифицирован и НЕТ клейма `organization`» — fail-open: пользователь вне организации, любой service-account токен realm'а, частичный сбой при создании пользователя → полный SuperAdmin API | код портала |
| H3 | High | Консоль администратора Keycloak доступна из Интернета (`/admin/master/console/`, `/admin/rulink/console/` → 200); brute force на master realm не настраивался | nginx / Keycloak |
| M1 | Medium | `/api/*` принимает access-токен любого клиента realm (аудитория не проверяется) | код / конфиг |
| M2 | Medium | Public-клиент `demo-api` с Direct Access Grant (password) включён в проде (подтверждено живым запросом) | realm |
| M3 | Medium | Нет MFA (OTP) для админов портала, суперадмина и администраторов Keycloak | realm |
| M4 | Medium | Сессия портала — самодостаточная cookie 8 ч (sliding), не отзывается при блокировке/удалении пользователя в Keycloak | библиотека/конфиг |
| M5 | Medium | Сервис-аккаунт `portal` — realm-wide `manage-users` + организации; один секрет = OIDC-логин + Admin REST; компрометация = полный контроль над realm | realm |
| M6 | Medium | CORS Keycloak для `demo-api`: `webOrigins=+` → `Access-Control-Allow-Origin: <любой>` + `Allow-Credentials: true` на token endpoint | realm |
| M7 | Medium | Stored-XSS вектор на `/Groups`: имя группы подставляется в JS внутри `onsubmit` (валидация имени не запрещает `'`, `(`, `)`); CSP нет | код |
| M8 | Medium | Эксплуатационные: `.env` стенда 755 (мировое чтение); инцидент 30.11 23:00 — `KC_DB_PASSWORD` попал в лог; дамп БД с хешами в `/home/dbalandin/backups`; `*.bak-*` в `nginx_sites` | стенд |
| L1 | Low | Password policy `length(8)`; brute force только по username, без IP-лимитов; lockout временный | realm |
| L2 | Low | `GET /Account/Logout` работает без токена (CSRF-logout картинкой/ссылкой) | библиотека |
| L3 | Low | Нет `Strict-Transport-Security` на idp-portal.rulink.io (и idp-test) | nginx |
| L4 | Low | Нет `Content-Security-Policy`, `Permissions-Policy` | nginx/код |
| L5 | Low | Ключи DataProtection на хосте `755` (`chmod -R 755` в deploy-скриптах), без `ProtectKeysWith*` — локальный пользователь хоста может подделать cookie-сессию с любыми клеймами | deploy |
| L6 | Low | `ForwardedHeaders`: `KnownProxies`/`KnownIPNetworks` очищены → доверие к X-Forwarded-* от любого peer (сейчас спасает только bind `127.0.0.1:10013`) | OTech.Shared |
| L7 | Low | Коллизия префиксов организаций: `orga-` ⊂ `orga-x-…` (`IsOwnOrgGroupName`, regex alias это допускает) | код |
| L8 | Low | `/signin-oidc?code=…&state=…` с мусором → 500 + ERROR в лог (шум/лог-флуд); Error-страница показывает `Exception.Message` | код |
| L9 | Low | В лог пишутся e-mail пользователей (политика AGENTS.md: не логировать e-mail) | код |
| L10 | Low | `GET /api/me`, `/api/catalog` доступны любому аутентифицированному — раскрывают весь реестр имён сервисов | код |
| L11 | Info | Keycloak 26.7.5 (ветка 26.7, актуальная 26.8.2 от 05.11.2026); .NET 10.0.15 — актуально | образ |

## 2. Что проверялось и как

**Статический анализ** — весь код портала (`src/portal`), библиотека `IdentityService` (Hybrid-режим, OIDC/JWT/
cookie), `OTech.Shared` (`AddForwardHeaders`, `DataProtection`, middleware), `realm-bootstrap.sh`, docker-compose
портала и Keycloak, nginx-сайты, Dockerfile, деплой-скрипты, `.gitignore` и история git (секретов в истории нет),
`docs/CHANGELOG.md` (фактическое состояние стенда). Юнит-тесты портала: `dotnet test tests/Portal.Tests` → **69/69**
(в т.ч. орг-изоляция и OIDC-вход/выход).

**Динамические проверки (только не-деструктивные)** — выполнялись снаружи, как обычный интернет-клиент:

| Проверка | Результат |
|---|---|
| `http://` → `https://` | 301 ✔ |
| Анонимно `/`, `/Users`, `/Groups`, `/Organizations`, `/Users/{id}`, `/Organizations?alias=` | 302 → Keycloak (PAR) ✔ |
| Анонимно `/api/me`, `/api/catalog`, `/api/services`, `/api/users`, `/api/users/{id}`, `/api/groups`, `/api/organizations` | 401 ✔ |
| Анонимно `POST /api/users`, `DELETE /api/users/{id}`, `POST /api/organizations`, `POST /api/users/{id}/password` | 401 ✔ |
| `Authorization: Bearer` с мусором / `alg=none` / поддельной подписью | 401 `invalid_token` ✔ |
| Bearer на UI-странице | 401 без редиректа ✔ |
| `X-Forwarded-Host: evil.example`, `X-Forwarded-Host: 127.0.0.1:10013`, `X-Forwarded-Proto: http` | Location/cookie не изменились (nginx переопределяет) ✔ |
| CORS `/api/me` с `Origin: https://evil.example` | заголовков `Access-Control-*` нет ✔ |
| `/swagger`, `/metrics`, `/health`, `/.env`, `/logs/…`, `/appsettings.json`, `/resources/*`, `/data-protection-keys/`, `/.git/config` | 404 ✔ |
| `TRACE /` | 405 ✔ |
| Заголовки ответа портала | `X-Content-Type-Options: nosniff`, `X-Frame-Options: SAMEORIGIN`, `Referrer-Policy: strict-origin-when-cross-origin`, `Cross-Origin-Resource-Policy: cross-origin`, `Cache-Control: no-store` ✔; **HSTS нет**, CSP нет |
| TLS | TLS 1.3 only (1.2 и ниже отклоняются), `*.rulink.io` (GlobalSign DV, до 15.03.2027), цепочка валидна ✔ |
| Порты srv-05, которые должны быть внутренними: 10013, 10020, 10030, 10040, 8080, 9000, 5432, 15194 | закрыты/фильтруются снаружи ✔ |
| Keycloak discovery | `grant_types_supported` содержит `password` (включён Direct Access Grant) ⚠ |
| Keycloak `/admin/master/console/`, `/admin/rulink/console/` | **200** ⚠ |
| Keycloak registration endpoint | «Registration not allowed» ✔ |
| Keycloak redirect_uri для `portal` (`https://evil.example/cb`) | 400 «Invalid parameter: redirect_uri» ✔ |
| Keycloak redirect_uri для `demo-api` (`http://127.0.0.1:1337/cb`) | 400 (на стенде только `https://idp-test.rulink.io/*`) ✔ |
| Keycloak token endpoint, `grant_type=password`, `client_id=demo-api`, **несуществующий** пользователь | 400 `Invalid user credentials` → password grant **включён** ⚠ |
| Keycloak token endpoint, `client_credentials`, `client_id=portal`, пустой секрет | 401 `unauthorized_client` ✔ |
| Keycloak CORS preflight token endpoint с `Origin: https://evil.example`, `client_id=demo-api` | `Access-Control-Allow-Origin: https://evil.example`, `Allow-Credentials: true` ⚠ |
| Keycloak forgot-password, **несуществующий** e-mail | единое сообщение «You should receive an email shortly…» — перечисления нет ✔ |
| CVE Keycloak (GitHub security-advisories, 30 последних) | для 26.7.5 незакрытых нет (CVE-2026-18963 critical → патч 26.7.2; CVE-2026-90997 → 26.7.4; остальные < 26.7.1) ✔ |
| Версия .NET (releases.json) | 10.0.15 — последний патч (10.11.2026), без CVE ✔ |

**Чего я сознательно не делал**: ни одной попытки входа с паролем по реальным учётным записям (5 неудач = блокировка
пользователя в Keycloak на 15 мин — это DoS против владельца), подбора паролей, сканирования портов всего хоста,
изменений на стенде и в realm. Поэтому H1 — «требует проверки владельца», а не «подтверждено».

## 3. Находки

### H1 — Демо-учётные записи с общим паролем в продуктовом IdP (High / потенциально Critical)

**Факт** (CHANGELOG, записи 2026-11-29 23:30 и 2026-11-30 09:04): на стенде realm `rulink` пересоздавался скриптом
`deploy/keycloak-rulink/init/realm-bootstrap.sh`, который создаёт `alice@orga.example.com` (role `admin`, orga),
`bob@…`, `carol@…` (auditor), `dave@orgb.example.com` (role `admin`, orgb), `erin@…` и **`root@rulink.example`
с ролью `realm-management/realm-admin`** — всем с одним паролем `INIT_DEMO_PASSWORD` из `.env` стенда. Запись 09:04
подтверждает, что `root` успешно получает токен через password grant с этим паролем (`verify-jwt-server.sh` — то же
для alice/dave/erin).

**Почему это важно**: имя суперадмина и шести учётных записей — публичное знание (репозиторий, README). Один общий
пароль, который к тому же кочует между средствами проверки (`verify*.sh`), `.envexample` предлагает шаблон
`change-me-demo-password`. Если значение слабое или шаблонное — это полный захват IdP (сброс любого пароля в realm,
включая пользователей реальной организации `oblakotechopengroup`) и портала. Даже при сильном значении это
неуправляемые «вечные» учётные записи с e-mail на `example.com` (письмо восстановления не дойдёт, владелец — никто).

**Рекомендации**: (1) немедленно убедиться, что `INIT_DEMO_PASSWORD` на стенде — длинный случайный (≥ 24 симв.);
(2) удалить из продуктового realm seed-пользователей и организации `orga`/`orgb` (скрипт — для dev/тест-стендов);
(3) для `root` — отдельный сильный пароль, хранение в менеджере секретов, реальный e-mail, OTP; (4) разделить
bootstrap: `SEED_DEMO_DATA=true/false`, по умолчанию `false`.

### H2 — Суперадмин определяется отсутствием клейма (fail-open) (High)

`Program.cs`:
```csharp
o.AddPolicy("SuperAdmin", p => p.RequireAuthenticatedUser().RequireAssertion(ctx =>
    !ctx.User.HasClaim(c => c.Type == KeycloakClaims.OrganizationClaim)));
```
`PortalAdminService.IsSuperAdmin` — то же. Суперадмином становится **любой** аутентифицированный принципал, у которого
нет клейма `organization`:

1. пользователь, созданный/заведённый в Keycloak вне портала (консоль Keycloak, федерация, будущая
   саморегистрация, повторный invitation-флоу Organizations) и не добавленный в организацию;
2. пользователь, **удалённый из организации** (или организация удалена) — мгновенно SuperAdmin;
3. **любой токен `client_credentials`** realm'а (`service-account-portal` и любой будущий клиент с service account):
   в нём нет `organization` → `GET/POST/PUT /api/organizations` выполняются (проверено по коду: `RequireSuperAdmin`
   → `IsSuperAdmin` → true);
4. **частичный сбой `CreateUserAsync`**: `CreateUserAsync` → роли → группы → `AddOrgMemberAsync` → личная группа →
   пароль. Ошибка на шаге «роли/группы» (например, гонка с удалением группы) оставляет пользователя **без
   организации**; `resetPasswordAllowed=true` даёт админу организации задать ему пароль через forgot-password
   (почтовик атакующего) → вход в портал → SuperAdmin. Требует гонки, но скриптуемо.

Дополнительно: клейм `organization` — это один из client scope'ов; новый клиент realm'а без scope `organization`
по умолчанию выпускает токены без клейма → все его пользователи — суперадмины портала.

**Рекомендация**: fail-closed — явная realm-роль (например `superadmin`) или группа, `RequireAssertion(ctx =>
ctx.User.IsInRole("superadmin"))`; в `IsSuperAdmin` — то же; `CreateUserAsync` — добавлять в организацию сразу после
создания пользователя (или компенсирующее удаление при сбое); отклонять в SuperAdmin-политике принципалы
`service-account-*` (`sub`/`preferred_username`).

### H3 — Консоль администратора Keycloak открыта в Интернет (High)

`https://idp.rulink.io/admin/master/console/` и `/admin/rulink/console/` отвечают 200, страница входа master realm
доступна. `KC_BOOTSTRAP_ADMIN_USERNAME/PASSWORD` — единственная защита master realm; brute force detection на
master realm скриптом **не включается** (только для `rulink`), т.е. по умолчанию выключен; MFA нет. Имя
bootstrap-админа в `.envexample` — `admin`.

**Рекомендации**: nginx `location /admin/ { allow <офис/VPN>; deny all; }` (или отдельный внутренний hostname);
в master realm включить brute force detection и OTP; после настройки создать персонального администратора и
отключить bootstrap-админа (рекомендация Keycloak docs); `KC_BOOTSTRAP_ADMIN_*` — только для первого запуска.

### M1 — Аудитория JWT не проверяется (Medium)

`IdentityConfiguration.Audience` пусто → `ConfigureJwt`: `ValidateAudience = false`, проверяются только подпись и
`iss`. Портал принимает access-токены **любого** клиента realm `rulink` (`demo-api`, `account`, будущие клиенты).
Токен, выданный для низкодоверительного клиента/приложения, даёт доступ к админ-API портала (confused deputy);
широкий выбор токенов упрощает атаки типа token substitution.

**Рекомендация**: у клиента `portal` — audience mapper (`included.client.audience=portal`, access token), в
конфиг портала `IDENTITY__AUDIENCE=portal`. Библиотека уже поддерживает (`IdentityConfiguration.Audience`).

### M2 — Password grant (Direct Access Grants) на `demo-api` в проде (Medium)

Подтверждено: `grant_types_supported` содержит `password`; запрос `grant_type=password&client_id=demo-api` с
несуществующим пользователем возвращает `Invalid user credentials` (клиент DAG включён). Public-клиент без секрета
позволяет подбор паролей **напрямую через token endpoint** (без браузера, cookie, страницы входа), а также
использование учетных записей из скриптов/ботов. Brute force detection Keycloak считает неудачи **по username**:
5 попыток → блокировка 60 с…900 с → известные имена (alice@…, root@…) можно непрерывно блокировать (DoS), а
password spraying по многим именам не блокируется вовсе.

**Рекомендация**: в проде `directAccessGrantsEnabled=false` у `demo-api` (включать только на dev-стенде или в
отдельном тестовом клиенте); `verify*.sh` перевести на authorization code + PKCE или отдельный тестовый клиент;
nginx `limit_req` на `/realms/rulink/protocol/openid-connect/token` и `/login-actions/authenticate`.

### M3 — Нет MFA (Medium)

Для портала, управляющего пользователями всех сервисов rulink, и для консоли Keycloak нет второго фактора
(required action OTP не настроен, браузерный flow дефолтный). Пароль = единственный фактор; password policy — `length(8)`.

**Рекомендация**: браузерный flow с условным OTP для ролей `admin`/`superadmin`/realm-admin (Keycloak 26:
«Browser - Conditional OTP»); для консоли Keycloak — OTP обязателен.

### M4 — Сессия портала не отзывается (Medium)

Cookie `rulink_idp` — самодостаточная (клеймы из ID/access-токена, `SaveTokens=false`), `ExpireTimeSpan=8h`,
`SlidingExpiration=true`, к Keycloak на каждом запросе не обращается. Блокировка пользователя, снятие роли `admin`
или удаление из организации в Keycloak **не действует до 8 часов** (или пока жива активность — sliding).
`CookieSecurePolicy.SameAsRequest` — зависит от корректности `X-Forwarded-Proto` (сейчас корректно).

**Рекомендация**: `CookieLifetime` 1–2 ч; `OnValidatePrincipal` с периодической проверкой пользователя в Keycloak
(`enabled`, роли) или короткий доступ + refresh; явно `Cookie.SecurePolicy = Always`.

### M5 — Сервис-аккаунт `portal`: избыточные права и один секрет на всё (Medium)

Сервис-аккаунт клиента `portal` имеет `manage-users` realm-wide: через Admin REST можно сменить пароль **любого**
пользователя realm (включая `root`), назначить любые роли. Портал ограничивает это своей логикой (org-изоляция), но
сам секрет `PORTAL_CLIENT_SECRET` = (а) OIDC-логин клиента, (б) `client_credentials` с правами manage-users, (в) через
H2 — SuperAdmin API портала. Компрометация секрета (образ, `.env`, лог) = полный захват IdP.

**Рекомендация**: отдельные клиенты для OIDC-логина и для Admin REST; fine-grained admin permissions (KC 26 FGAP v2)
для сервис-аккаунта; ротация секрета; хранение в secrets manager; запрет `manage-users` там, где хватает
`view-users` + narrow.

### M6 — CORS `+` у `demo-api` (Medium)

Preflight на token endpoint с произвольным `Origin` и `client_id=demo-api` → `Access-Control-Allow-Origin:
https://evil.example`, `Access-Control-Allow-Credentials: true`. Любой сайт может выполнять запросы к token endpoint
от браузера жертвы (password grant с IP жертвы, exchange кода и т.п.).

**Рекомендация**: `DEMO_API_WEB_ORIGINS` — явный список (`https://idp-test.rulink.io`), не `+`.

### M7 — Stored-XSS вектор на `/Groups` + нет CSP (Medium)

`Pages/Groups.cshtml:20`:
```cshtml
onsubmit="return confirm('Удалить группу @g.Name?')"
```
Razor кодирует для HTML-атрибута (`'` → `&#x27;`), но браузер декодирует сущности **до** выполнения JS → имя группы
`x');alert(document.cookie);//` даёт выполнение скрипта. Валидация имени (`CreateGroupAsync`) запрещает только `/`
и пробелы; группы с произвольными именами могут прийти и из Keycloak (консоль, другие клиенты). Эксплуатация —
админом своей организации (или тем, кто имеет доступ к Admin REST), т.е. «внутри доверенной границы», но на
админ-портале это нежелательно; CSP отсутствует.

**Рекомендация**: данные в `data-*` атрибут + внешний JS (`addEventListener('submit', …)`), CSP с nonce/hash
(сейчас есть инлайн `<style>` и один инлайн `<script>` на `/Users` — вынести в статические файлы), `Permissions-Policy`.

### M8 — Эксплуатационные вопросы стенда (Medium)

По CHANGELOG (30.11 23:00) и deploy-скриптам: `.env` стенда `/opt/services/rulink-compose/.env` — 755 (мировое
чтение, так делает `update-compose.sh`); при том же деплое `KC_DB_PASSWORD` попал в лог сессии агента —
**проверить, что пароль БД ротирован**; дамп `identitydev-20261129231408.sql.gz` (хешы паролей, секреты клиента) в
`/home/dbalandin/backups` — удалить; `*.bak-*` в `nginx_sites/` (не подхватываются, но мусор); nginx при
неизвестном `Host` отдаёт сайт `cadastraldms.rulink.io` (default server) — задать явный default `return 444`.

### Низкие (L1–L11)

- **L1** password policy `length(8)` → `length(12) + specialChars/digits + passwordHistory(3)`; brute force
  `permanentLockout=false` ок, но добавить IP-лимиты в nginx; `quickLoginCheck` — по умолчанию включён.
- **L2** `MapMethods(LogoutPath, [GET, POST])` — GET-logout без antiforgery: `<img src="…/Account/Logout">`
  разлогинивает. Оставить только POST (+ antiforgery в форме, которая уже есть в `_Layout`).
- **L3** HSTS: `add_header Strict-Transport-Security "max-age=31536000; includeSubDomains"` в nginx для
  idp-portal / idp-test (у Keycloak свой HSTS есть).
- **L4** CSP/Permissions-Policy — см. M7.
- **L5** `chmod -R 755` в `12-idp-portal_deploy.sh`/`update-idp-portal.sh` делает ключи DataProtection
  (`/opt/services/idp-portal/data-protection-keys`, mount volume) читаемыми всеми пользователями хоста; тот, кто
  их прочитает, подделает cookie-сессию с любыми клеймами (в т.ч. SuperAdmin). → `chmod 700` на каталог ключей;
  `ProtectKeysWithDpapi`/X509/`PersistKeysTo*` с шифрованием.
- **L6** `AddForwardHeaders` очищает `KnownProxies`/`KnownIPNetworks` → middleware доверяет `X-Forwarded-*` от любого
  peer. Сейчас контейнер слушает только `127.0.0.1:10013` и nginx переопределяет заголовки (проверено), но при
  изменении привязки порта это станет exploitable. → указать KnownProxies (docker gateway) или loopback.
- **L7** `IsOwnOrgGroupName` (`StartsWith("<alias>-")`) и regex alias `[a-z0-9-]{1,30}` допускают `orga-x`:
  админ `orga` видит/удаляет группы `orga-x-*`. → запретить alias, начинающиеся с другого alias + `-`, или
  проверять по атрибуту группы.
- **L8** `/signin-oidc` с мусорными `code/state` → 500 + ERROR в логе; `/Error` отображает `Exception.Message`
  (сейчас общий текст). → `OnRemoteFailure` → 400 без исключения (`HandleRemoteFailureCallback`).
- **L9** `_logger.LogInformation("… создал пользователя {Email} …")` — e-mail в логе, против политики AGENTS.md.
  → логировать id/username-хеш.
- **L10** `/api/me`, `/api/catalog` для любого аутентифицированного отдают весь реестр имён сервисов — минимальная
  утечка; можно ограничить политиками.
- **L11** Версии: Keycloak 26.7.5 — все известные CVE закрыты (список GitHub advisories, включая CVE-2026-18963
  critical «account takeover via reset-credentials», патч 26.7.2; CVE-2026-90997 high, патч 26.7.4). Текущая ветка —
  26.8.2 (05.11.2026): запланировать обновление, подписаться на keycloak advisories. .NET 10.0.15 — последний патч.
  `Microsoft.AspNetCore.Authentication.*` 10.0.15 — актуально.

## 4. Что сделано правильно (подтверждено)

- OIDC authorization code + PKCE (`UsePkce`, `ResponseType=code`), confidential-клиент `portal` с секретом только в
  env; `redirect_uri` проверяется Keycloak (400 на чужой), саморегистрация выключена, `directAccessGrants` у `portal`
  выключен.
- JWT: подпись по JWKS, `iss`, `exp`; `alg=none`/поддельные подписи → 401; `MapInboundClaims=false`, роли через
  `RealmRolesTransformer`.
- Cookie-схема: `HttpOnly`, `SameSite=Lax`, `Secure` (за nginx), 8 ч sliding; OIDC correlation/nonce cookie —
  `Secure; HttpOnly; SameSite=None` (положено для возврата с IdP).
- Все страницы под `[Authorize]`/политиками, Razor Pages POST — antiforgery (form tag helper), `/api/*` — только
  Bearer (cookie на API не действует → CSRF к API невозможен).
- Org-изоляция: `EnsureOwnOrgMemberAsync` перед каждым изменением, группы по префиксу, сервисы ⊆ availableServices,
  роли фиксированы; 69 тестов зелёные, в т.ч. «чужая организация → 403».
- Заголовки: `X-Content-Type-Options`, `X-Frame-Options: SAMEORIGIN`, `Referrer-Policy`,
  `Cross-Origin-Resource-Policy`, `Cache-Control: no-store`; без CORS на API; без утечек
  (`/swagger`, `/metrics`, `/logs`, `.env` → 404); Error-страница без деталей исключений; `TRACE` → 405.
- Контейнер не-root (uid 1654), порт только `127.0.0.1:10013`, все внутренние порты srv-05 снаружи закрыты;
  TLS 1.3, валидный сертификат; HTTP → HTTPS.
- Keycloak: brute force (5/60→900 с) и password policy на realm `rulink`; forgot-password отвечает единым текстом
  (без перечисления); ключи/секреты не в git (`.env` в `.gitignore`, история чистая).
- Компоненты без известных уязвимостей: Keycloak 26.7.5, .NET 10.0.15.

## 5. План устранения (по приоритету)

**Сегодня (владелец стенда)**
1. H1: проверить/ротировать `INIT_DEMO_PASSWORD`; удалить `orga`/`orgb` и seed-пользователей из prod realm; `root` —
   уникальный пароль + реальный e-mail.
2. H3: закрыть `/admin/` в nginx по IP; включить brute force + OTP на master realm; отключить bootstrap-админа после
   создания персонального.
3. M8: ротировать `KC_DB_PASSWORD` (инцидент 30.11), `chmod 600 /opt/services/rulink-compose/.env`, удалить дамп
   из `~/backups`, убрать `*.bak-*` из `nginx_sites`.

**Спринт (код портала / библиотека)**
4. H2: SuperAdmin = явная роль `superadmin` (fail-closed); добавить пользователя в организацию сразу после
   `CreateUserAsync` (или удалять его при сбое); в политике — отсекать `service-account-*`.
5. M1: audience mapper на клиенте `portal` + `IDENTITY__AUDIENCE=portal`.
6. M2/M6: `demo-api` — `directAccessGrantsEnabled=false`, `webOrigins` — явный список; `limit_req` в nginx на
   token/authenticate.
7. L2: logout только POST; M4: `CookieLifetime` 1–2 ч + `SecurePolicy=Always` (+ проверка пользователя в Keycloak).

**Ближайшие релизы**
8. M3: OTP для admin/superadmin и консоли Keycloak; L1: password policy.
9. M7/L4: `/Groups` — данные в `data-*`, CSP с nonce, `Permissions-Policy`; L3: HSTS.
10. L5/L6: права 700 на ключи DataProtection (+ шифрование ключей); `KnownProxies` вместо trust-all; L7–L10 по тексту.
11. L11: обновление Keycloak до 26.8.x; подписка на security advisories; periodic `dotnet` patch.

## 6. Артефакты

- Отчёт: `docs/security-audit-2026-12-01.md` (этот файл); запись в `docs/CHANGELOG.md`.
- Рекомендации по компонентам (разделены 01.12.2026): `docs/portal.security.md` — приложение Portal,
  `docs/keycloak.security.md` — Keycloak + nginx + стенд, `docs/demoapps.security.md` — demo-api / demopage.
- Состояние репозитория на момент аудита: ветка `main`, коммит `1a15b5f` (деплой 30.11 23:52).
