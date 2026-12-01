# identityservice-idm (портал администратора) — deploy на srv-05

Портал администратора Keycloak (`src/portal`): Razor Pages; аутентификация — библиотека
`IdentityService` в режиме `Hybrid` (UI — OIDC-логин через realm `rulink`, cookie `rulink_idp`;
`/api/*` и `Authorization: Bearer` — JWT), управление пользователями/организациями — через
Keycloak Admin REST (сервис-аккаунт клиента `portal`).

| Параметр | Значение |
|---|---|
| URL | https://idm.rulink.io |
| Порт хоста | `127.0.0.1:10014` → контейнер `8080` |
| Образ registry | `cr.yandex/crp9et2dv05vocv8pagt/identityservice-idm:latest` |
| Локальный тег | `identityservice-idm:latest` |
| Контейнер | `identityservice-idm` |
| Пользователь контейнера | uid/gid `1654` (`app`, `APP_UID` .NET-образов; `user` в compose) — владелец `/opt/services/identityservice-idm` |

Порт `10014` — по решению владельца (на стенде заняты 10002–10013, 10020, 11001–11002; `10013` —
выводимый из эксплуатации `idp-portal`); `10030` остаётся девелоперским портом портала для `dotnet run`.
DNS `idm.rulink.io` → 95.163.220.165 (srv-05), сертификат wildcard `*.rulink.io` (`snippets/ssl.conf`).
Имя образа — `identityservice-idm` (по заданию владельца 01.12.2026; у тестовых приложений стенда имена
без дефисов — `idptestapp*`).

**Переезд с `idp-portal` (01.12.2026).** До 01.12.2026 портал публиковался как `idp-portal`
(`https://idp-portal.rulink.io`, `127.0.0.1:10013`, папка `deploy/idp-portal`). Новые данные владельца —
образ `identityservice-idm`, домен `idm.rulink.io`; на стенде сервис публикуется как новый (FIRST),
старый контейнер `idp-portal`, его секция в общем `compose.yaml` и nginx-сайт `z-config/nginx_sites/idp-portal`
удаляются владельцем. Переменные общего `.env` `IDPPORTAL_*` сохранены (тот же Keycloak), а
`PORTAL_REDIRECT_URIS` / `PORTAL_WEB_ORIGINS` переключаются на новый домен — см. «Зависимости», п. 1.

## Сборка образа (из корня репо)

Аутентификация — библиотека `IdentityService`, общие библиотеки — `OTech.Shared` (ProjectReference
на каталоги вне репозитория), поэтому их исходники передаются именованными контекстами (BuildKit):

```bash
docker build --build-context identityservice=../IdentityService/IdentityService \
             --build-context otech=../../OTech.Shared \
  --provenance=false --sbom=false \
  -t cr.yandex/crp9et2dv05vocv8pagt/identityservice-idm:latest src/portal
docker push cr.yandex/crp9et2dv05vocv8pagt/identityservice-idm:latest
```

`--provenance=false --sbom=false` — Yandex Container Registry не принимает manifest list /
attestations. Контекст сборки — `src/portal` (`.dockerignore`: без `bin/obj/tests`); проекты
`OTech.Shared` копируются каталогами — их `.dockerignore` в корне действует и для именованного
контекста, хостовые `bin/obj` в образ не попадают.

## Конфигурация

| Что | Где |
|---|---|
| `IDENTITY__AUTHORITY`, `PORTAL__KEYCLOAKBASEURL` | `envexample` → `.env` сервиса → merge в общий `.env` стенда (12-скрипт); префикс переменных — `IDPPORTAL_` |
| `IDENTITY__CLIENTSECRET` | `${PORTAL_CLIENT_SECRET}` общего `.env` стенда — та же переменная, которой `keycloak-rulink/init/realm-bootstrap.sh` создаёт/обновляет клиента `portal`. В репозитории и в `.env` сервиса секрета нет |
| `IDENTITY__CLIENTID=portal`, `PORTAL__REALM=rulink`, `IDENTITY__MODE=Hybrid` | в compose — фиксированы: клиент и сервис-аккаунт `service-account-portal` создаются realm-bootstrap с этими именами |
| nginx-сайт | `nginx/identityservice-idm.site`: буферы ответа upstream `32k` (большие `Set-Cookie` на `/signin-oidc`) и заголовка запроса `large_client_header_buffers 4 32k` — cookie-сессия из кусков `rulink_idpC1…` (клеймы контракта; токены портал не хранит) возвращается браузером одной строкой `Cookie:`, с дефолтом nginx `4 8k` при превышении было бы «400 Request Header Or Cookie Too Large» (как у idp-test-appweb 29.11) |
| `OTECHSERVICE__PERSISTENTKEY=/opt/data-protection-keys` | ключи DataProtection (шифрование cookie сессии, antiforgery) — на mount volume `/opt/services/identityservice-idm`, иначе после пересоздания контейнера все сессии инвалидны |
| uid `1654` | контейнер работает от пользователя `app` .NET-образа (`APP_UID`); рабочая папка и каталоги volume должны принадлежать ему — `CONTAINERUSER="1654"` в `12-`/`update-`-скриптах, та же конвенция, что у остальных .NET-сервисов стенда (`cadastralservice`, `captchaservice`) |
| `resources/nlog.config` | логирование: console (`docker logs identityservice-idm`) + файл `/app/logs/YYYY-MM-DD.log` (mount `/opt/services/identityservice-idm/logs:/app/logs`) |
| `Data/services.yml` | справочник названий сервисов для UI (`title`/`url`/`description` по имени сервиса = значению атрибута организации `availableServices` в Keycloak, task-12). Уезжает **внутри образа**: файл входит в контекст сборки, `Portal.csproj` копирует его в bin и publish (`CopyToOutputDirectory`/`CopyToPublishDirectory=Always`), `Dockerfile` делает `dotnet publish` — в `resources/` и `.env` ничего добавлять не нужно. Меняются названия — пересобирается образ; файла в образе нет — в UI останутся только имена сервисов (портал работает) |

Остальное — `appsettings.json` образа. **Не** кладите в `resources/` файл `appsettings.json`, если не
хотите заменить всю конфигурацию: `WebAppServicesExtensions.AddCustomConfiguration` при его наличии
очищает все источники и читает только этот файл + переменные окружения.

## Деплой на сервер (FIRST)

```bash
# 1. перенести папку deploy/identityservice-idm -> /home/dbalandin/identityservice-idm
#    scp -i C:/Users/User/.ssh/dsh.key -r deploy/identityservice-idm/* dbalandin@srv-05.oblakotech.ru:/home/dbalandin/identityservice-idm/
# 2. на сервере (из папки сервиса):
cp envexample .env          # секретов нет
chmod +x *.sh
printf '%s\n' '<IAM-token>' | sudo ./11-identityservice-idm_image.sh
sudo ./12-identityservice-idm_deploy.sh          # каталоги, resources/, volume-каталоги (uid 1654), nginx-сайт, merge compose/.env
sudo /opt/services/z-config/update-nginx.sh      # применить nginx-сайт
sudo /opt/services/z-config/update-compose.sh    # перезапустить compose-стек
```

## Зависимости (до первого входа)

1. **Клиент `portal` в realm rulink**: в redirect URIs должен быть `https://idm.rulink.io/*`,
   web origins — `https://idm.rulink.io`. На стенде обе переменные (`PORTAL_REDIRECT_URIS` / `PORTAL_WEB_ORIGINS`)
   лежат в общем `.env` и параметризуют секцию `keycloak` общего `compose.yaml` (в репозиторном
   `keycloak-rulink/docker-compose.yml` — `${PORTAL_REDIRECT_URIS}` / `${PORTAL_WEB_ORIGINS}`; секция
   стенда параметризована при первом деплое 2026-11-29).
   `realm-bootstrap.sh` ставит клиенту **ровно один** redirect URI из `PORTAL_REDIRECT_URIS` (вся строка —
   один элемент массива), поэтому старый `idp-portal.rulink.io` и новый `idm.rulink.io` одновременно через
   клиента `portal` не работают. Порядок на стенде (переезд 01.12.2026):
   (а) заменить в `/opt/services/z-config/rulink-compose/.env`:
   `PORTAL_REDIRECT_URIS=https://idm.rulink.io/*`, `PORTAL_WEB_ORIGINS=https://idm.rulink.io`
   (контейнер `keycloak-rulink` получит новые значения только при пересоздании — для клиента это не важно, см. б);
   (б) применить к клиенту **точечно, без полного bootstrap** (его полный прогон сбрасывает пароли
   seed-пользователей и `root` на `INIT_DEMO_PASSWORD` — H1 аудита 01.12.2026; контейнер Keycloak — healthy):
   ```bash
   sudo docker exec keycloak-rulink bash -c '
     K=/opt/keycloak/bin/kcadm.sh; S=http://127.0.0.1:8080
     $K config credentials --server $S --realm master --user "$KC_BOOTSTRAP_ADMIN_USERNAME" --password "$KC_BOOTSTRAP_ADMIN_PASSWORD" &&
     PID=$($K get clients -r rulink -q clientId=portal --fields id --format csv --noquotes | grep -oE "[0-9a-f-]{36}") &&
     $K update clients/$PID -r rulink -s "redirectUris=[\"https://idm.rulink.io/*\"]" -s "webOrigins=[\"https://idm.rulink.io\"]" &&
     $K get clients/$PID -r rulink --fields redirectUris,webOrigins'
   ```
   Без этого OIDC-challenge падает с 500 `OpenIdConnectProtocolException: invalid_request,
   Invalid parameter: redirect_uri` — Keycloak 26 проверяет redirect_uri уже на PAR.
   Прямой запрос `GET /` с Host `127.0.0.1:10014` даёт ту же ошибку 500 — Host не в redirect URIs;
   проверять через публичный URL. После переключения клиента вход через `https://idp-portal.rulink.io`
   перестаёт работать.
2. **`PORTAL_CLIENT_SECRET`** в общем `.env` — значение секрета клиента `portal` на стенде (init-скрипт
   тем же значением клиента обновляет). Неверный секрет: портал стартует, но первый логин падает
   с 500 (PAR 401 «Authentication failed»).
3. Права сервис-аккаунта `portal` (realm-management: users/orgs) выдаёт realm-bootstrap.
4. **Обновление с аудита безопасности 01.12.2026 — порядок**: сначала обновлённый `keycloak-rulink/init/realm-bootstrap.sh`
   на стенде (`z-config/keycloak-rulink/init`, `/opt/services/keycloak-rulink/init` — с LF) и его повторный запуск
   (`sudo docker exec keycloak-rulink bash /keycloak-init/realm-bootstrap.sh`, контейнер healthy), **затем** новый образ
   портала. Внимание: полный прогон скрипта сбрасывает пароли seed-пользователей и `root` на `INIT_DEMO_PASSWORD`
   (H1 аудита 01.12.2026) — на стенде 01.12 дельту realm применили без полного прогона (CHANGELOG, 01.12.2026). Скрипт создаёт realm-роль `superadmin` (без неё `root` — обычный пользователь, `/Organizations` → 403)
   и audience mapper `portal-audience` на клиенте `portal` (без него `/api/*` нового образа отвечает 401 —
   `Identity:Audience=portal`). `PORTAL_DIRECT_GRANTS` на стенде не задавать (password grant клиента portal — dev-only).
5. **Ключи DataProtection** — `12-`/`update-` скрипты ставят на `/opt/services/identityservice-idm/data-protection-keys` права `700`
   (было `chmod -R 755` — ключи читались всеми пользователями хоста, аудит L5); для уже развёрнутого стенда один раз:
   `sudo chmod 700 /opt/services/identityservice-idm/data-protection-keys && sudo chmod 750 /opt/services/identityservice-idm`.
   При желании — шифрование ключей сертификатом: `OTECHSERVICE__DATAPROTECTION__CERTIFICATEPATH` (PFX с закрытым ключом,
   mount в контейнер) + `…__CERTIFICATEPASSWORD`.
6. **nginx-сайт** (`nginx/identityservice-idm.site`) теперь отдаёт CSP (`default-src 'self'`), `Permissions-Policy` и HSTS:
   на сайте нет инлайн-скриптов/стилей (wwwroot), после `update-nginx.sh` проверить в браузере консоль на CSP-нарушения.
7. **Отдельный сервис-клиент Admin REST (M5, опционально)**: `PORTAL_ADMIN_CLIENT_ID`/`PORTAL_ADMIN_CLIENT_SECRET` в общем `.env`
   (клиент создаётся в консоли Keycloak: service account, роли realm-management users/groups/organizations, без standard flow).
   Не заданы — как раньше, клиент `portal`.

## Обновление (уже задеплоен)

- Новая сборка, переменные/конфиги не менялись: IAM-токен → `11-identityservice-idm_image.sh` →
  `update-compose.sh` (короткая процедура skill `rulink-service-deploy`).
- Изменились `resources/` или `.env`: актуализировать их в `/opt/services/z-config/identityservice-idm/`
  и в общем `.env`, затем `sudo /opt/services/z-config/update-identityservice-idm.sh` (копирует конфиги,
  восстанавливает владельца 1654, рестартит контейнер).

## Health-проверки

```bash
sudo docker ps --filter name=identityservice-idm                               # Up (healthy)
sudo docker logs --tail 50 identityservice-idm                                 # нет ошибок старта
curl -s -o /dev/null -w "%{http_code}\n" http://127.0.0.1:10014/api/me  # 401 (WWW-Authenticate: Bearer)
curl -s -o /dev/null -w "%{http_code}\n" https://idm.rulink.io/  # 302 → Keycloak (authorization endpoint)
```

Healthcheck контейнера — `GET /api/me` без токена → `401` (приложение отвечает, Keycloak не нужен).
`/` анонимно → `302` на Keycloak — проверяет связку с IdP (discovery + PAR), только вручную: при
недоступном Keycloak `/` отдаёт 500, а не 302.

После рестарта всего стека (`update-compose.sh`) discovery Keycloak ещё ~1 мин недоступен ПОСЛЕ того, как
`keycloak-rulink` стал `healthy`: в это время `/`, `/Users`, `/Organizations` по публичному URL отвечают `500`
(в логе портала — `IDX20803`/`IDX20807` «Unable to retrieve document from …/.well-known/openid-configuration»),
затем `302`. 30.11: контейнер healthy через 35 с, discovery заработал к ~70–90 с. Проверку `/` делайте не раньше
чем через ~90 с после старта стека — иначе ложная тревога и три ERROR в логе портала.
