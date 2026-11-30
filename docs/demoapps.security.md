# demo-api и demopage — рекомендации по устранению замечаний аудита 2026-12-01

Объект: **demo-api** (`examples/demo-api`, ресурс-сервер JWT, https://idp-test2.rulink.io, nginx → `127.0.0.1:11002`)
и **demopage** (`examples/demopage`, OIDC-сайт, https://idp-test.rulink.io, nginx → `127.0.0.1:11001`); деплой —
`deploy/idp-test-appapi`, `deploy/idp-test-appweb`. Оба аутентифицируются библиотекой `IdentityService` и живут в
продуктовом realm `rulink` инстанса https://idp.rulink.io.

Исходный аудит — `docs/security-audit-2026-12-01.md`; смежные: `keycloak.security.md` (настройки realm/клиентов,
nginx), `portal.security.md`.

Приоритеты: P0 — сегодня/спринт, P1 — ближайший релиз, P2 — по возможности.

## Сводка

| ID | Приоритет | Замечание | Где исправлять |
|---|---|---|---|
| D1 | **P0** | Демо-приложения живут в продуктовом realm `rulink` (общие клиенты, пользователи, policy) — ослабляют prod | композиция стенда |
| D2 | **P0** | Клиент `demo-api`: public + Direct Access Grants (password) включён в prod (подтверждено живым запросом) | `realm-bootstrap.sh`, клиент `demo-api` (= M2 аудита) |
| D3 | **P0** | `webOrigins=+` у `demo-api` → CORS token endpoint для любого origin с credentials (подтверждено) | `DEMO_API_WEB_ORIGINS`, bootstrap (= M6 аудита) |
| D4 | P1 | Один клиент `demo-api` для UI (demopage) и для API (audience) | клиенты `demopage` / `demo-api` |
| D5 | P1 | demopage хранит access/refresh/id-токены в cookie (`SaveTokens=true` по умолчанию, ~7.8 КБ, чанки) | `Identity:SaveTokens`, библиотека |
| D6 | P1 | `GET /Account/Logout` без токена (CSRF-logout) — подтверждено на idp-test | библиотека (= L2 аудита) |
| D7 | P1 | Демо-сайты публично доступны в Интернете на хосте продуктового IdP | nginx (`allow`/`auth_basic`) |
| D8 | P2 | Нет HSTS / CSP / Referrer-Policy / CORP на demo-сайтах (у demo-api только nosniff+XFO) | nginx `headers.conf` (= L3/L4) |
| D9 | P2 | `/public` демо-API раскрывает URL IdP | `demo-api/Program.cs` |
| D10 | Info | demopage: ключи DataProtection не сохраняются (контейнер без volume) — сессии сбрасываются при рестарте | compose idp-test-appweb |

Подтверждено корректно (не трогать): PKCE + code flow (demopage), `aud=demo-api` строго проверяется (demo-api —
лучше, чем портал), все защищённые эндпоинты без токена → 401, мусорный Bearer → 401, HTTP → HTTPS 301,
`/appsettings.json`, `/.env`, `/logs/`, `/swagger` → 404, redirect_uri demopage на стенде — только
`https://idp-test.rulink.io/*` (чужой → 400).

---

## D1 (P0) — Вынести демо-приложения из продуктового realm

**Что.** `demo-api` (public client, DAG, CORS `+`), demopage и seed-пользователи `alice…erin` (ими логинится demopage,
`GroupData:AllowedGroups=orga-team-a`) находятся в realm `rulink` — том же, где реальные пользователи и организации.
Каждое «удобство» демо (password grant для verify-скриптов, wildcard CORS, общие пароли) ослабляет prod realm; при
удалении seed-данных (см. `keycloak.security.md` H1) демо перестанут работать.

**Как исправить.** Отдельный realm **`demo`** на том же инстансе:
1. `realm-bootstrap.sh` — параметризовать realm: `REALM="${KC_REALM:-rulink}"`, `SEED_REALM="${SEED_REALM:-demo}"`;
   отдельный скрипт `demo-realm-bootstrap.sh` (или `--profile demo`) создаёт realm `demo` с клиентами `demo-api`
   (public, PKCE, redirect `https://idp-test.rulink.io/*`, web origins `https://idp-test.rulink.io`), `demopage`
   (см. D4), группами/пользователями `alice…erin` с `INIT_DEMO_PASSWORD` (только там), `verify-cli` (DAG — только в
   `demo`).
2. compose демо-приложений: `IDENTITY__AUTHORITY=https://idp.rulink.io/realms/demo` (`IDPTESTAPPAPI_IDENTITY_AUTHORITY`,
   `IDPTESTAPPWEB_IDENTITY_AUTHORITY` в `.env` стенда); `demo-api/appsettings.json` → Authority `demo`.
3. В realm `rulink`: удалить клиент `demo-api`, seed-пользователей/организации (см. `keycloak.security.md` H1),
   `DEMO_*` переменные из `.env` Keycloak.
4. Интеграционные тесты (`tests/Identity.IntegrationTests`) — против dev-стенда с realm `demo`.

**Проверка.** Discovery `https://idp.rulink.io/realms/rulink/.well-known/openid-configuration` больше не содержит
`password` в `grant_types_supported`; demopage логинится через `/realms/demo/…`; в `rulink` нет клиента `demo-api`.

## D2 (P0) — Password grant у `demo-api`

**Что.** `grant_type=password&client_id=demo-api` → `Invalid user credentials` (клиент DAG включён; публичный, без
секрета) — канал подбора паролей без браузера и блокировки известных пользователей по имени.

**Как исправить.** В prod realm: `directAccessGrantsEnabled=false` (`realm-bootstrap.sh`:
`-s directAccessGrantsEnabled="${DEMO_DIRECT_GRANTS:-false}"`). Если демо остаются в `rulink` (без D1) — DAG
выключить, `verify*.sh`/task-08 перевести на отдельный тестовый клиент (dev only). Подробности — `keycloak.security.md`
M2 (включая nginx `limit_req`).

**Проверка.** Тот же запрос → `unauthorized_client`/`invalid_grant` с текстом про disabled grant.

## D3 (P0) — CORS `+`

**Что.** Preflight `POST /realms/rulink/protocol/openid-connect/token` с `Origin: https://evil.example` →
`Access-Control-Allow-Origin: https://evil.example`, `Access-Control-Allow-Credentials: true` (webOrigins `+`).

**Как исправить.** `.env` стенда: `DEMO_API_WEB_ORIGINS=https://idp-test.rulink.io`; в bootstrap дефолт `+` → пустой
список (`keycloak.security.md` M6). После D1 — те же значения для клиентов realm'а `demo`.

**Проверка.** Preflight с чужим origin → без `Access-Control-*`; со своим → есть.

## D4 (P1) — Разделить клиентов UI и API

**Что.** demopage (UI) логинится клиентом `demo-api` — тем же, для которого demo-api проверяет `aud`. Клиент
одновременно: redirect URIs, web origins, DAG, audience. Отключение/ограничение чего-либо одного бьёт по другому.

**Как исправить.** `realm-bootstrap.sh`: клиент **`demopage`** — public, `standardFlowEnabled=true`,
`directAccessGrantsEnabled=false`, `redirectUris=[https://idp-test.rulink.io/*]`, `webOrigins=[https://idp-test.rulink.io]`,
scope `organization` (если нужен клейм) — для OIDC-логина сайта; клиент **`demo-api`** — без standard flow
(`standardFlowEnabled=false`), без DAG, без web origins — только audience (`oidc-audience-mapper` уже есть; добавить
`included.client.audience=demopage` не нужно). demopage: `IDENTITY__CLIENTID=demopage`; при вызове demo-API токен
с `aud=demo-api` — добавить audience mapper **в клиент `demopage`** (`included.client.audience=demo-api`,
`access.token.claim=true`), чтобы access-токен demopage проходил проверку `aud` в demo-api.

**Проверка.** Токен demopage (`aud` содержит `demo-api`) → `/me` demo-api 200; клиент `demo-api` в списке клиентов
без галочек Standard Flow/Direct Access Grants.

## D5 (P1) — Токены в cookie demopage

**Что.** `Identity:SaveTokens` не задан → дефолт библиотеки `true`: access/refresh/id-токены (и клеймы контракта)
лежат в cookie `rulink_idp` (+чанки C1/C2, ~7.8 КБ, из-за чего nginx поднял `large_client_header_buffers 4 32k`).
Cookie зашифрована DataProtection, HttpOnly, но: украденная cookie = refresh-токен до конца SSO-сессии (30 мин idle /
10 ч max по дефолту Keycloak); большие cookie → 400 при росте клеймов, лаги на каждый запрос.

**Как исправить.**
- Для демо: осознанно оставить, но (а) `IDENTITY__COOKIELIFETIME=00:30:00`, (б) включить ротацию refresh-токенов в
  realm (`revokeRefreshToken=true`, `keycloak.security.md` L1), (в) не хранить `id_token` (он нужен только для
  `id_token_hint` при выходе — библиотека уже передаёт `client_id` при `SaveTokens=false`).
- Для реальных UI-приложений (образец P2/P3): `IDENTITY__SAVETOKENS=false` + серверский кэш токенов по идентификатору
  сессии (`IMemoryCache`/`HybridCache`/Redis, ключ — `sub`+`session_state`), cookie — только claims. Задокументировать
  в `docs/integrations/dotnet-oauth.md` как рекомендацию.
- Библиотека (предложение): опция `Identity:StoreTokensServerSide=true` — держать токены в `IDistributedCache`,
  cookie — только ключ.

**Проверка.** После логина в браузере размер `Cookie:` для idp-test < 4 КБ (одна cookie без чанков) при
`SaveTokens=false`; `/Private` по-прежнему вызывает demo-api.

## D6 (P1) — Logout только POST

Подтверждено: `GET https://idp-test.rulink.io/Account/Logout` → 302 на `end_session_endpoint` Keycloak (CSRF-logout
картинкой/ссылкой). Исправление — в библиотеке (`RulinkAccountEndpoints`: только POST + `ValidateAntiforgery`), см.
`portal.security.md` L2; для demopage ничего дополнительно не нужно (форма выхода уже POST).

**Проверка.** `GET /Account/Logout` → 405.

## D7 (P1) — Ограничить доступ к демо-сайтам

**Что.** `idp-test.rulink.io` и `idp-test2.rulink.io` публичны; через них любой может логиниться в продуктовый IdP
(demopage) и дёргать demo-API. Демо не должны быть интернет-точкой входа в prod IdP.

**Как исправить.** nginx (`deploy/idp-test-appweb/nginx/idp-test-appweb.site`, `…/idp-test-appapi/nginx/idp-test-appapi.site`):
```nginx
location / {
    allow 10.0.0.0/8;          # офис / VPN
    deny  all;
    # или: auth_basic "demo"; auth_basic_user_file /etc/nginx/.htpasswd-demo;
    proxy_pass http://localhost:11001;
    include snippets/httpsite.conf;
    include snippets/headers.conf;
}
```
(`/public` demo-API, который использует healthcheck контейнера, идёт на `127.0.0.1:8080` внутри контейнера — не
затрагивается.) После D1 (realm `demo`) ограничение можно ослабить.

## D8 (P2) — Заголовки

demo-api отдаёт только `X-Content-Type-Options` и `X-Frame-Options` (нет `Referrer-Policy`, `Cross-Origin-Resource-Policy`);
HSTS нет ни на одном демо-сайте. Исправление — в общем `snippets/headers.conf` (HSTS, CSP, Permissions-Policy,
Referrer-Policy, CORP) — `keycloak.security.md` L3/L4/K-NGINX. CSP для demopage: проверить, что в `Pages/` нет инлайн
скриптов/стилей (или вынести в `wwwroot`), затем `default-src 'self'`.

## D9 (P2) — `/public`

`GET https://idp-test2.rulink.io/public` отдаёт `identityAuthority: https://idp.rulink.io/realms/rulink` —
раскрытие адреса IdP (низкий риск; URL и так известен). Убрать поле или отвечать только `{ status, service }`;
healthcheck контейнера (`grep "200 OK"`) не зависит от тела.

## D10 (Info) — DataProtection demopage

`idp-test-appweb` без volume: ключи DataProtection генерируются в контейнере → при рестарте все сессии demopage
инвалидируются (это не уязвимость; для демо допустимо). Если нужна стабильность — mount volume + права `700`, как у
портала (`portal.security.md` L5). Не использовать один каталог ключей с порталом (изоляция `SetApplicationName`).

---

## Что уже сделано правильно (не трогать)

- demopage: code + PKCE, `ResponseType=code`, `GetClaimsFromUserInfoEndpoint=false`, `RequireHttpsMetadata=true`,
  `MapInboundClaims=false`, `Cookie`-режим (JWT на UI не принимается), `/Index` анонимный, `/Private` → 302 на IdP.
- demo-api: режим Jwt, `Audience=demo-api` (строгая проверка `aud`), роли через `RealmRolesTransformer`, групповой
  ресурс по клейму `groups`, без токена → 401 на `/me`, `/admin`, `/audit`, `/group-data` (проверено).
- Деплой: не-root, порты `127.0.0.1:11001/11002`, секретов нет (resource-server / public-клиент), nginx → HTTPS 301.

## Чек-лист

- [ ] D1: realm `demo`, клиенты/пользователи демо — там; `rulink` очищен от `demo-api` и seed
- [ ] D2: DAG off у `demo-api` (prod); verify-скрипты — dev/`verify-cli`
- [ ] D3: `DEMO_API_WEB_ORIGINS` явный
- [ ] D4: клиенты `demopage` (UI) и `demo-api` (audience); audience mapper в `demopage`
- [ ] D5: `CookieLifetime` 30 мин; решение по `SaveTokens` (демо/прод-образец); документация P2/P3
- [ ] D6: logout POST only (библиотека)
- [ ] D7: nginx allow/auth_basic на демо-сайтах
- [ ] D8/D9: заголовки в `headers.conf`; `/public` без `identityAuthority`
- [ ] CHANGELOG-запись; `dotnet test examples/demo-api/tests/DemoApi.Tests` (21), `examples/demopage/tests/Demopage.Tests` (19)
