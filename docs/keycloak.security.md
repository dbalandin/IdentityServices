# Keycloak (idp.rulink.io) + nginx — рекомендации по устранению замечаний аудита 2026-12-01

Объект: инстанс Keycloak 26.7.5 (`deploy/keycloak-rulink`: `docker-compose.yml`, `init/realm-bootstrap.sh`,
nginx `keycloak-rulink.site`), realm `rulink` и `master`, общие snippet'ы nginx (`ssl.conf`, `https.common.conf`,
`httpsite.conf`, `headers.conf`) и эксплуатационные файлы стенда srv-05 (`.env`, бэкапы).
Исходный аудит — `docs/security-audit-2026-12-01.md`; смежные: `portal.security.md`, `demoapps.security.md`.

Приоритеты: P0 — сегодня/спринт, P1 — ближайший релиз, P2 — по возможности.

## Сводка

| ID (аудита) | Приоритет | Замечание | Где исправлять |
|---|---|---|---|
| H1 | **P0** | Seed-пользователи (`alice…erin`) и `root@rulink.example` (realm-admin) с общим `INIT_DEMO_PASSWORD` в prod realm | `realm-bootstrap.sh`, стенд |
| H3 | **P0** | Консоль администратора Keycloak открыта в Интернет (`/admin/*` → 200); brute force/OTP на master realm не настроены; bootstrap-админ постоянный | nginx, master realm, `.env` |
| M2 | **P0** | Password grant (Direct Access Grants) включён у `demo-api` в prod | `realm-bootstrap.sh`, клиент `demo-api` |
| M8 | **P0** | Эксплуатационные: `.env` 755, инцидент с `KC_DB_PASSWORD`, дамп БД в `~/backups`, `*.bak-*` в `nginx_sites`, default-server отдаёт чужой сайт | стенд, nginx |
| M3 | P1 | Нет MFA для realm-админов, суперадмина, админов организаций | realm `rulink`, `master` |
| M5 | P1 | Сервис-аккаунт `portal` — realm-wide `manage-users`; один клиент для OIDC-логина и Admin REST | клиенты `portal`/`portal-admin` |
| M6 | P1 | CORS `webOrigins=+` у `demo-api` → `Access-Control-Allow-Origin: <любой>` + credentials | клиент `demo-api`, `.env` |
| L1 | P1 | Password policy `length(8)`; brute force только по username, без IP-лимитов; refresh token без ротации | realm `rulink`, nginx `limit_req` |
| L3 | P1 | Нет HSTS на `idp-portal.rulink.io`, `idp-test.rulink.io`, `idp-test2.rulink.io` | nginx `headers.conf` |
| L4 | P1 | Нет CSP / Permissions-Policy на сайтах портала и демо | nginx `headers.conf` + код приложений |
| K-NGINX | P1 | Ограничение методов, `client_max_body_size`, логи, `server_tokens` | nginx |
| L11 | P2 | Keycloak 26.7.5 (ветка 26.7 закрыта по CVE); актуальна 26.8.2 — обновить, подписаться на advisories | образ/compose |
| K-M1 | P2 | Audience mapper для клиента `portal` (для `IDENTITY__AUDIENCE=portal`) | `realm-bootstrap.sh` |

---

## H1 (P0) — Демо-учётные записи в продуктовом realm

**Что.** `init/realm-bootstrap.sh` (разделы 5–8) при каждом запуске создаёт/обновляет организации `orga`/`orgb`,
группы `orga-*`/`orgb-*`, пользователей `alice@orga.example.com` (role `admin`), `bob@`, `carol@` (auditor),
`dave@orgb.example.com` (role `admin`), `erin@` и **`root@rulink.example` с `realm-management/realm-admin`** — всем
ставит пароль `INIT_DEMO_PASSWORD`. На стенде скрипт выполнялся (CHANGELOG 29.11 23:30, 30.11 09:04; `verify-jwt-server.sh`
успешно получает токен `root` через password grant с этим паролем). Имена известны из репозитория; один пароль на
семь учётных записей, включая суперадмина realm.

**Как исправить.**
1. **Немедленно (стенд):** убедиться, что `INIT_DEMO_PASSWORD` — случайный ≥ 24 символов; если он когда-либо был
   шаблонным (`change-me-demo-password`) или совпадал с dev — считать скомпрометированным.
2. **Удалить seed-данные из prod realm** (после входа `kcadm config credentials` в master):
   ```bash
   KC=/opt/keycloak/bin/kcadm.sh
   for u in alice@orga.example.com bob@orga.example.com carol@orga.example.com dave@orgb.example.com erin@orgb.example.com; do
     id=$($KC get users -r rulink -q "username=$u" -q exact=true --fields id --format csv --noquotes | grep -oE '^[0-9a-f-]{36}')
     [ -n "$id" ] && $KC delete "users/$id" -r rulink
   done
   for g in orga-managers orga-team-a orgb-managers orgb-team-b; do
     id=$($KC get groups -r rulink -q "search=$g" --fields id,name --format csv --noquotes | grep ",$g$" | cut -d, -f1)
     [ -n "$id" ] && $KC delete "groups/$id" -r rulink
   done
   for a in orga orgb; do
     id=$($KC get organizations -r rulink --fields id,alias --format csv --noquotes | grep ",$a$" | cut -d, -f1)
     [ -n "$id" ] && $KC delete "organizations/$id" -r rulink
   done
   ```
   (удаление организаций — только после удаления их членов; у реальной `oblakotechopengroup` не трогать).
3. **Суперадмин `root@rulink.example`:** уникальный пароль (не `INIT_DEMO_PASSWORD`), реальный e-mail (возможен
   сброс), OTP (см. M3), имя — не из README. Лучше — персональные учётные записи администраторов с ролью `realm-admin`
   вместо одной «root».
4. **`realm-bootstrap.sh`:** seed-данные — только по флагу; отдельный секрет суперадмина:
   ```bash
   SEED_DEMO_DATA="${SEED_DEMO_DATA:-false}"          # prod: false; dev/тест-стенд: true
   : "${SUPERADMIN_PASSWORD:?нужна SUPERADMIN_PASSWORD (отдельный от INIT_DEMO_PASSWORD)}"
   …
   if [ "$SEED_DEMO_DATA" = "true" ]; then
       # разделы 5 (группы), 6 (организации), 7 (пользователи alice..erin)
   fi
   # раздел 8: root — kc set-password … --new-password "$SUPERADMIN_PASSWORD"; роль superadmin (см. portal.security.md H2)
   ```
   `INIT_DEMO_PASSWORD` при этом используется только при `SEED_DEMO_DATA=true`.
5. README/AGENTS.md: убрать упоминания seed-входов как «рабочих» для стенда; пометить как dev-only.

**Проверка.** `GET /admin/realms/rulink/users` (от admin) — 7 seed-записей нет; `verify*.sh` на проде не запускается;
в `.env` стенда нет `INIT_DEMO_PASSWORD` (или он не используется).

## H3 (P0) — Консоль администратора в Интернете

**Что.** `https://idp.rulink.io/admin/master/console/` и `/admin/rulink/console/` → 200, форма входа master realm
доступна. Защита master realm — только `KC_BOOTSTRAP_ADMIN_USERNAME/PASSWORD` (имя в `.envexample` — `admin`);
brute force detection на master realm скриптом **не включается** (дефолт — выключен); OTP нет. Bootstrap-админ
существует постоянно (переменные в compose пересоздают его при каждом старте).

**Как исправить.**
1. nginx (`deploy/keycloak-rulink/nginx/keycloak-rulink.site`): закрыть `/admin/` и вход в master realm по IP
   (офис/VPN), остальное — как раньше:
   ```nginx
   location /admin/ {
       allow 10.0.0.0/8;            # офис / VPN — реальные сети стенда
       allow 127.0.0.1;
       deny  all;
       proxy_pass http://localhost:10020;
       include snippets/httpsite.conf;
       include snippets/headers.conf;
   }
   location /realms/master/ {      # форма входа master realm
       allow 10.0.0.0/8;
       deny  all;
       proxy_pass http://localhost:10020;
       include snippets/httpsite.conf;
       include snippets/headers.conf;
   }
   ```
   Для админов вне офиса — VPN. Альтернатива: отдельный внутренний hostname (`admin.idp.rulink.io`, только в
   внутренней сети/DNS split-horizon).
2. Master realm — brute force + OTP (скрипт уже входит в master):
   ```bash
   kc update realms/master -s bruteForceProtected=true -s failureFactor=5 \
       -s waitIncrementSeconds=60 -s maxFailureWaitSeconds=900 -s permanentLockout=false
   kc update authentication/required-actions/CONFIGURE_TOTP -r master -s defaultAction=true   # OTP при первом входе
   ```
3. Bootstrap-админ: после создания персональных администраторов master — удалить его и убрать
   `KC_BOOTSTRAP_ADMIN_USERNAME/PASSWORD` из `.env` и compose (документация Keycloak: временный админ только для
   первого запуска). Для аварийного восстановления — `kc.sh bootstrap-admin` на хосте (без сети).
4. `KC_HOSTNAME=idp.rulink.io` уже строгий; убедиться, что `KC_HTTP_ENABLED=true` обслуживает только nginx
   (`127.0.0.1:10020`), management-порт 9000 наружу не опубликован (проверено: закрыт).

**Проверка.** Снаружни `curl -o /dev/null -w '%{http_code}' https://idp.rulink.io/admin/master/console/` → 403;
из офисной сети → 200; вход в master требует OTP; 5 неверных паролей master-админа → «Account is temporarily disabled».

## M2 (P0) — Password grant у `demo-api`

**Что.** Подтверждено: discovery `grant_types_supported` содержит `password`; запрос
`grant_type=password&client_id=demo-api` → `Invalid user credentials` (клиент включён). Public-клиент без секрета →
подбор паролей напрямую через `/protocol/openid-connect/token` без браузера; brute force Keycloak считает неудачи
**по username** (5 → 60…900 с блокировки) → известные имена (`root@…`, пользователи организации) можно непрерывно
блокировать, password spraying по многим именам не блокируется.

**Как исправить.**
1. `realm-bootstrap.sh`, клиент `demo-api`: `-s directAccessGrantsEnabled="${DEMO_DIRECT_GRANTS:-false}"`
   (в compose Keycloak — `DEMO_DIRECT_GRANTS`, в `.env` стенда — не задавать/false).
2. `deploy/keycloak-rulink/verify.sh`, `verify-jwt-server.sh`, `tests/Identity.IntegrationTests` (task-08): перейти на
   отдельный **тестовый** клиент `verify-cli` (confidential, DAG on, только dev-стенд) либо authorization code +
   PKCE через `curl`. В prod-`.env` клиента `verify-cli` не должно быть.
3. nginx — rate limit на token endpoint и форму входа (shared-memory zone в `http{}` — добавить в общий конфиг):
   ```nginx
   limit_req_zone $binary_remote_addr zone=kc_token:10m rate=10r/m;
   limit_req_zone $binary_remote_addr zone=kc_login:10m rate=20r/m;
   # в server idp.rulink.io:
   location = /realms/rulink/protocol/openid-connect/token {
       limit_req zone=kc_token burst=10 nodelay;
       proxy_pass http://localhost:10020; include snippets/httpsite.conf; include snippets/headers.conf;
   }
   location ~ ^/realms/rulink/login-actions/(authenticate|reset-credentials)$ {
       limit_req zone=kc_login burst=10 nodelay;
       proxy_pass http://localhost:10020; include snippets/httpsite.conf; include snippets/headers.conf;
   }
   ```
   (10 r/m с burst 10 достаточно для `client_credentials` портала — раз в ~5 мин; при NAT офиса — увеличить burst).

**Проверка.** Discovery больше не содержит `password`; `grant_type=password&client_id=demo-api` →
`unauthorized_client: Client not enabled to retrieve browser session from login protocol`/`invalid_grant`;
50 запросов подряд к token endpoint с одного IP → 429.

## M8 (P0) — Эксплуатационные вопросы стенда

| Что | Действие |
|---|---|
| `/opt/services/rulink-compose/.env` — 755 (мировое чтение; так делает `update-compose.sh`) | `chmod 640 .env`, владелец — пользователь deploy; в `update-compose.sh` убрать/заменить `chmod 755` на `640`; проверить права на `/opt/services/*/.env` |
| Инцидент 30.11 23:00 — `KC_DB_PASSWORD` напечатан в лог сессии агента | Ротировать: `ALTER ROLE keycloak WITH PASSWORD '…'` (PostgreSQL), обновить `.env`, `docker compose up -d keycloak`; проверить, что лог сессии недоступен третьим лицам |
| Дамп `~/backups/keycloak-rulink/identitydev-20261129231408.sql.gz` (хеши паролей, секреты клиента) | Удалить после подтверждения, что восстановление не нужно; правило: дампы — только в защищённое хранилище с ограниченным сроком |
| `nginx_sites/*.bak-2026…` | Удалить (не подхватываются, но мусор и история конфигурации) |
| Неизвестный `Host` на 443 отдаёт сайт `cadastraldms.rulink.io` (default server) | Явный default: `server { listen 80 default_server; server_name _; return 444; }` и `server { listen 443 ssl default_server; server_name _; include snippets/ssl.conf; return 444; }` |
| `.envexample` в репо | Оставить только заглушки; пароли — только через секрет-менеджер/`pass` |

**Проверка.** `ls -l /opt/services/rulink-compose/.env` → `-rw-r-----`; `curl -k https://95.163.220.165/ -H 'Host: x'` → пустой ответ (444).

## M3 (P1) — MFA

**Что.** Пароль — единственный фактор для администраторов организаций (портал), суперадмина и администраторов
Keycloak; password policy `length(8)`.

**Как исправить.**
- Realm `rulink`: браузерный flow с **условным** OTP для ролей `admin`/`superadmin` — Keycloak 26: Authentication →
  Flows → копия «Browser» → после «Username Password Form» добавить «Condition - User Role» (`admin`, `superadmin`,
  «Logic: Positive») + «OTP Form»; назначить как Browser flow realm'а (или включить встроенный «Browser - Conditional
  OTP», если он есть в версии). Для суперадмина — OTP безусловно (`CONFIGURE_TOTP` defaultAction).
- Master realm — OTP обязателен (см. H3, п. 2).
- `realm-bootstrap.sh`: зафиксировать настройки OTP (`otpPolicyCodeLength=6`, `otpPolicyPeriod=30`,
  `otpPolicyType=totp`, `otpPolicyAlgorithm=HmacSHA256`... — дефолты приемлемы) и `kc update
  authentication/required-actions/CONFIGURE_TOTP -r "$REALM" -s defaultAction=<true|false>`.

**Проверка.** Вход `alice` (role admin) требует код OTP; вход обычного пользователя — по паролю.

## M5 (P1) — Сервис-аккаунт `portal`: least privilege и разделение клиентов

**Что.** `service-account-portal` имеет `manage-users` (realm-wide: сменить пароль/роли **любого** пользователя, включая
`root`), `view-realm`, manage/view/query-organizations. Один клиент `portal` = OIDC-логин (standard flow) + service
account (client_credentials). Компрометация секрета = полный контроль над realm.

**Как исправить.**
1. Два клиента: `portal` — только OIDC-логин (`serviceAccountsEnabled=false`), `portal-admin` — только service
   account (`standardFlowEnabled=false`, `directAccessGrantsEnabled=false`, свой секрет). Код портала —
   `Portal:AdminClientId/AdminClientSecret` (см. `portal.security.md`).
2. Права `portal-admin`: в Keycloak 26 — Admin permissions (fine-grained, FGAP v2) — только ресурсы `users`,
   `groups`, `organizations` с `manage` (без `view-realm`, без доступа к клиентам/realm-настройкам). Если FGAP
   нежелателен — минимум: убрать `view-realm` (для работы портала не нужен), оставить users/groups/orgs.
3. Ротация `PORTAL_CLIENT_SECRET` (и нового admin-секрета) при любом изменении команды/доступа; хранение — секрет-менеджер;
   в `.env` стенда — 640.

**Проверка.** Токен `portal-admin` → `GET /admin/realms/rulink/clients` → 403; `GET /admin/realms/rulink/users` → 200.

## M6 (P1) — CORS `demo-api`

**Что.** `DEMO_API_WEB_ORIGINS` не задан → bootstrap ставит `webOrigins="+"`; preflight к token endpoint с
`Origin: https://evil.example` → `Access-Control-Allow-Origin: https://evil.example`,
`Access-Control-Allow-Credentials: true`. Любой сайт может слать запросы к token endpoint от браузера жертвы.

**Как исправить.** `.env` стенда: `DEMO_API_WEB_ORIGINS=https://idp-test.rulink.io` (явный список); в
`realm-bootstrap.sh` дефолт `+` заменить на пустой список (Keycloak: пусто → CORS выключен):
```bash
DEMO_ORIGINS_JSON='['"$(printf '%s' "${DEMO_API_WEB_ORIGINS:-}" | tr ',' '\n' | sed '/^$/d; s/^/"/;s/$/"/' | paste -sd, -)"']'
```
(если демо-приложения переезжают в отдельный realm — см. `demoapps.security.md` — CORS настраивается там и не
касается `rulink`).

**Проверка.** Preflight с `Origin: https://evil.example` → нет `Access-Control-Allow-Origin`; с `Origin:
https://idp-test.rulink.io` → есть.

## L1 (P1) — Password policy, brute force, refresh token

**Что.** `passwordPolicy=length(8)`; brute force 5/60→900 с, `permanentLockout=false`, только по username; refresh
token без ротации (дефолты `revokeRefreshToken=false`).

**Как исправить.** `realm-bootstrap.sh`:
```bash
kc update "realms/$REALM" \
  -s 'passwordPolicy=length(12) specialChars(1) digits(1) passwordHistory(3)' \
  -s bruteForceProtected=true -s failureFactor=5 -s waitIncrementSeconds=60 -s maxFailureWaitSeconds=900 \
  -s permanentLockout=false -s quickLoginCheckSeconds=1 \
  -s revokeRefreshToken=true -s refreshTokenMaxReuse=0 \
  -s accessTokenLifespan=300 -s ssoSessionIdleTimeout=1800 -s ssoSessionMaxLifespan=36000 \
  -s registrationAllowed=false -s rememberMe=false -s sslRequired=external
```
плюс IP-лимиты в nginx (см. M2, п. 3). `passwordHistory`/сложность — по решению владельца (влияет на UX);
`sslRequired=external` — дефолт, зафиксировать.

## L3 (P1) — HSTS

**Что.** `Strict-Transport-Security` есть только у Keycloak (его заголовок); `idp-portal.rulink.io`,
`idp-test.rulink.io`, `idp-test2.rulink.io` — без HSTS.

**Как исправить.** В общий `snippets/headers.conf` (или в каждый `.site`):
```nginx
add_header Strict-Transport-Security "max-age=31536000; includeSubDomains" always;
```
Предварительно убедиться, что все субдомены `*.rulink.io` работают по HTTPS (директива с `includeSubDomains`
действует на весь домен; если где-то остался HTTP-only хост — сначала без `includeSubDomains`).

## L4 (P1) — CSP / Permissions-Policy

**Что.** На сайтах `.NET` нет `Content-Security-Policy` и `Permissions-Policy`. Портал использует инлайн `<style>`
и инлайн `<script>` (см. `portal.security.md` M7 — сначала вынести в статические файлы).

**Как исправить.** nginx `headers.conf` (для всех .NET-сайтов):
```nginx
add_header Content-Security-Policy "default-src 'self'; frame-ancestors 'self'; form-action 'self'; base-uri 'self'; object-src 'none'; img-src 'self' data:" always;
add_header Permissions-Policy "camera=(), microphone=(), geolocation=(), payment=()" always;
add_header Referrer-Policy strict-origin-when-cross-origin always;
add_header Cross-Origin-Resource-Policy cross-origin always;
```
Для Keycloak (`idp.rulink.io`) CSP осторожно: темы/виджеты Keycloak и Account Console используют инлайн-скрипты →
начать с `Content-Security-Policy-Report-Only`, либо не ставить.

## K-NGINX (P1) — Общие рекомендации nginx

- Методы: `if ($request_method !~ ^(GET|POST|PUT|DELETE|OPTIONS|HEAD)$) { return 405; }` для всех proxy-сайтов.
- `client_max_body_size 1m;` (портал и Keycloak Admin REST принимают JSON; большие тела не нужны), для Keycloak
  импорта realm — временно больше.
- `proxy_hide_header X-Powered-By;` (ASP.NET не шлёт, но на всякий случай), `server_tokens off` (уже `Server: Smolensk`).
- `proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for; X-Forwarded-Proto $scheme; X-Forwarded-Host $host;`
  — зафиксировать в `httpsite.conf` (приложения доверяют `X-Forwarded-*`, см. `portal.security.md` L6).
- Access-log: не логировать query string для `/signin-oidc` и `/login-actions/*` (там `code`, `session_code`,
  `client_data`): `map $uri $loggable { ~^/(signin-oidc|realms/.*/login-actions) 0; default 1; }` →
  `access_log /var/log/nginx/access.log combined if=$loggable;`.
- Timeout'ы `proxy_read_timeout 3600s` — только там, где нужны (портал/Keycloak ок; для demo-api — 60 с).
- `limit_req` (см. M2) и `limit_conn perip 50`.

## L11 (P2) — Версия и обновления

- 26.7.5: все CVE из GitHub advisories закрыты (CVE-2026-18963 critical — патч 26.7.2; CVE-2026-90997 — 26.7.4;
  остальные < 26.7.1). Текущая ветка — **26.8.2** (05.11.2026); ветка 26.7 — maintenance.
- План: обновить `11-keycloak-rulink_image.sh`/compose до `quay.io/keycloak/keycloak:26.8.2` (dev-стенд →
  `verify.sh` → прод, после бэкапа БД), повторить `realm-bootstrap.sh` (идемпотентен).
- Подписка: https://www.keycloak.org/security-advisories / GitHub advisories RSS; ежемесячная сверка.

## K-M1 (P2) — Audience mapper для `portal`

Для `IDENTITY__AUDIENCE=portal` (см. `portal.security.md` M1) в `realm-bootstrap.sh`, после блока клиента `portal`:
```bash
if ! kc get "clients/$portal_id/protocol-mappers/models" -r "$REALM" --fields name --format csv --noquotes 2>/dev/null | grep -qx portal-audience; then
  kc create "clients/$portal_id/protocol-mappers/models" -r "$REALM" \
    -s name=portal-audience -s protocol=openid-connect -s protocolMapper=oidc-audience-mapper \
    -s 'config={"included.client.audience":"portal","access.token.claim":"true","introspection.token.claim":"true"}'
fi
```

---

## Что уже сделано правильно (не трогать)

- `KC_HOSTNAME=idp.rulink.io`, `KC_PROXY_HEADERS=xforwarded`, порт `127.0.0.1:10020`, management 9000 не опубликован;
  TLS 1.3, валидный wildcard-сертификат; HTTP → HTTPS 301.
- Realm `rulink`: brute force 5/60→900, `passwordPolicy=length(8)`, `resetPasswordAllowed=true`, регистрация
  выключена (проверено), forgot-password без перечисления пользователей (проверено), redirect_uri проверяется
  (400 на чужой), `portal` — confidential без DAG, PKCE.
- Ключи/секреты не в git; `.envexample` — заглушки; `.env` в `.gitignore`.
- Версия 26.7.5 без известных CVE.

## Чек-лист

- [ ] H1: ротация `INIT_DEMO_PASSWORD`/удаление seed-данных из prod; `SUPERADMIN_PASSWORD`; `SEED_DEMO_DATA=false`
- [ ] H3: nginx allow/deny `/admin/`, `/realms/master/`; brute force + OTP master; удалить bootstrap-админа и env-переменные
- [ ] M2: `directAccessGrantsEnabled=false` у `demo-api`; verify-скрипты на `verify-cli`/PKCE; nginx `limit_req`
- [ ] M8: `.env` 640 (+ `update-compose.sh`), ротация `KC_DB_PASSWORD`, удалить дамп, `*.bak-*`, default_server 444
- [ ] M3: OTP для admin/superadmin (browser flow), master
- [ ] M5: клиенты `portal`/`portal-admin`, FGAP, ротация секретов
- [ ] M6: `DEMO_API_WEB_ORIGINS` явный список
- [ ] L1: password policy, refresh rotation; L3/L4: HSTS, CSP, Permissions-Policy в `headers.conf`
- [ ] K-NGINX: методы, body size, логи без query string, `limit_conn`
- [ ] L11: обновление до 26.8.2, подписка на advisories; K-M1: audience mapper
- [ ] CHANGELOG-запись; после изменений — `deploy/keycloak-rulink/verify.sh` на dev, health-проверки на стенде
