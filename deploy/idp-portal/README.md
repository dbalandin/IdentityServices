# idp-portal (портал администратора) — deploy на srv-05

Портал администратора Keycloak (`src/portal`): Razor Pages; аутентификация — библиотека
`IdentityService` в режиме `Hybrid` (UI — OIDC-логин через realm `rulink`, cookie `rulink_idp`;
`/api/*` и `Authorization: Bearer` — JWT), управление пользователями/организациями — через
Keycloak Admin REST (сервис-аккаунт клиента `portal`).

| Параметр | Значение |
|---|---|
| URL | https://idp-portal.rulink.io |
| Порт хоста | `127.0.0.1:10013` → контейнер `8080` |
| Образ registry | `cr.yandex/crp9et2dv05vocv8pagt/idp-portal:latest` |
| Локальный тег | `idp-portal:latest` |
| Контейнер | `idp-portal` |
| Пользователь контейнера | uid/gid `1654` (`app`, `APP_UID` .NET-образов; `user` в compose) — владелец `/opt/services/idp-portal` |

Порт `10013` — по решению владельца (на стенде свободен: заняты 10002–10012, 10020, 11001–11002);
`10030` остаётся девелоперским портом портала для `dotnet run`. DNS `idp-portal.rulink.io` →
95.163.220.165 (srv-05), сертификат wildcard `*.rulink.io` (`snippets/ssl.conf`). Имя образа —
`idp-portal` (по заданию владельца; у тестовых приложений стенда имена без дефисов — `idptestapp*`).

## Сборка образа (из корня репо)

Аутентификация — библиотека `IdentityService`, общие библиотеки — `OTech.Shared` (ProjectReference
на каталоги вне репозитория), поэтому их исходники передаются именованными контекстами (BuildKit):

```bash
docker build --build-context identityservice=../IdentityService/IdentityService \
             --build-context otech=../../OTech.Shared \
  --provenance=false --sbom=false \
  -t cr.yandex/crp9et2dv05vocv8pagt/idp-portal:latest src/portal
docker push cr.yandex/crp9et2dv05vocv8pagt/idp-portal:latest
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
| nginx-сайт | `nginx/idp-portal.site`: буферы ответа upstream `32k` (большие `Set-Cookie` на `/signin-oidc`) и заголовка запроса `large_client_header_buffers 4 32k` — cookie-сессия из кусков `rulink_idpC1…` (клеймы контракта; токены портал не хранит) возвращается браузером одной строкой `Cookie:`, с дефолтом nginx `4 8k` при превышении было бы «400 Request Header Or Cookie Too Large» (как у idp-test-appweb 29.11) |
| `OTECHSERVICE__PERSISTENTKEY=/opt/data-protection-keys` | ключи DataProtection (шифрование cookie сессии, antiforgery) — на mount volume `/opt/services/idp-portal`, иначе после пересоздания контейнера все сессии инвалидны |
| uid `1654` | контейнер работает от пользователя `app` .NET-образа (`APP_UID`); рабочая папка и каталоги volume должны принадлежать ему — `CONTAINERUSER="1654"` в `12-`/`update-`-скриптах, та же конвенция, что у остальных .NET-сервисов стенда (`cadastralservice`, `captchaservice`) |
| `resources/nlog.config` | логирование: console (`docker logs idp-portal`) + файл `/app/logs/YYYY-MM-DD.log` (mount `/opt/services/idp-portal/logs:/app/logs`) |
| `Data/services.yml` | справочник названий сервисов для UI (`title`/`url`/`description` по имени сервиса = значению атрибута организации `availableServices` в Keycloak, task-12). Уезжает **внутри образа**: файл входит в контекст сборки, `Portal.csproj` копирует его в bin и publish (`CopyToOutputDirectory`/`CopyToPublishDirectory=Always`), `Dockerfile` делает `dotnet publish` — в `resources/` и `.env` ничего добавлять не нужно. Меняются названия — пересобирается образ; файла в образе нет — в UI останутся только имена сервисов (портал работает) |

Остальное — `appsettings.json` образа. **Не** кладите в `resources/` файл `appsettings.json`, если не
хотите заменить всю конфигурацию: `WebAppServicesExtensions.AddCustomConfiguration` при его наличии
очищает все источники и читает только этот файл + переменные окружения.

## Деплой на сервер (FIRST)

```bash
# 1. перенести папку deploy/idp-portal -> /home/dbalandin/idp-portal
#    scp -i C:/Users/User/.ssh/dsh.key -r deploy/idp-portal/* dbalandin@srv-05.oblakotech.ru:/home/dbalandin/idp-portal/
# 2. на сервере (из папки сервиса):
cp envexample .env          # секретов нет
chmod +x *.sh
printf '%s\n' '<IAM-token>' | sudo ./11-idp-portal_image.sh
sudo ./12-idp-portal_deploy.sh          # каталоги, resources/, volume-каталоги (uid 1654), nginx-сайт, merge compose/.env
sudo /opt/services/z-config/update-nginx.sh      # применить nginx-сайт
sudo /opt/services/z-config/update-compose.sh    # перезапустить compose-стек
```

## Зависимости (до первого входа)

1. **Клиент `portal` в realm rulink**: в redirect URIs должен быть `https://idp-portal.rulink.io/*`,
   web origins — `https://idp-portal.rulink.io`. На стенде в секции `keycloak` общего `compose.yaml`
   стоят девелоперские `PORTAL_REDIRECT_URIS: http://127.0.0.1:10030/*` / `PORTAL_WEB_ORIGINS:
   http://127.0.0.1:10030` — заменить (в репозиторном `keycloak-rulink/docker-compose.yml` обе
   переменные параметризованы: `${PORTAL_REDIRECT_URIS}` / `${PORTAL_WEB_ORIGINS}` из общего `.env`),
   затем `update-compose.sh` и повторно идемпотентный bootstrap (контейнер Keycloak — healthy):
   ```bash
   sudo docker exec keycloak-rulink bash /keycloak-init/realm-bootstrap.sh
   ```
   Без этого OIDC-challenge падает с 500 `OpenIdConnectProtocolException: invalid_request,
   Invalid parameter: redirect_uri` — Keycloak 26 проверяет redirect_uri уже на PAR.
   Так сделано при первом деплое (2026-11-29): переменные добавлены в `.env` сервиса до `12-`скрипта
   (он долепил их в общий `.env`), секция `keycloak` в `compose.yaml` стенда параметризована `${...}`.
   Прямой запрос `GET /` с Host `127.0.0.1:10013` даёт ту же ошибку 500 — Host не в redirect URIs;
   проверять через публичный URL.
2. **`PORTAL_CLIENT_SECRET`** в общем `.env` — значение секрета клиента `portal` на стенде (init-скрипт
   тем же значением клиента обновляет). Неверный секрет: портал стартует, но первый логин падает
   с 500 (PAR 401 «Authentication failed»).
3. Права сервис-аккаунта `portal` (realm-management: users/orgs) выдаёт realm-bootstrap.
4. **Обновление с аудита безопасности 01.12.2026 — порядок**: сначала обновлённый `keycloak-rulink/init/realm-bootstrap.sh`
   на стенде (`z-config/keycloak-rulink/init`, `/opt/services/keycloak-rulink/init` — с LF) и его повторный запуск
   (`sudo docker exec keycloak-rulink bash /keycloak-init/realm-bootstrap.sh`, контейнер healthy), **затем** новый образ
   портала. Скрипт создаёт realm-роль `superadmin` (без неё `root` — обычный пользователь, `/Organizations` → 403)
   и audience mapper `portal-audience` на клиенте `portal` (без него `/api/*` нового образа отвечает 401 —
   `Identity:Audience=portal`). `PORTAL_DIRECT_GRANTS` на стенде не задавать (password grant клиента portal — dev-only).
5. **Ключи DataProtection** — `12-`/`update-` скрипты ставят на `/opt/services/idp-portal/data-protection-keys` права `700`
   (было `chmod -R 755` — ключи читались всеми пользователями хоста, аудит L5); для уже развёрнутого стенда один раз:
   `sudo chmod 700 /opt/services/idp-portal/data-protection-keys && sudo chmod 750 /opt/services/idp-portal`.
   При желании — шифрование ключей сертификатом: `OTECHSERVICE__DATAPROTECTION__CERTIFICATEPATH` (PFX с закрытым ключом,
   mount в контейнер) + `…__CERTIFICATEPASSWORD`.
6. **nginx-сайт** (`nginx/idp-portal.site`) теперь отдаёт CSP (`default-src 'self'`), `Permissions-Policy` и HSTS:
   на сайте нет инлайн-скриптов/стилей (wwwroot), после `update-nginx.sh` проверить в браузере консоль на CSP-нарушения.
7. **Отдельный сервис-клиент Admin REST (M5, опционально)**: `PORTAL_ADMIN_CLIENT_ID`/`PORTAL_ADMIN_CLIENT_SECRET` в общем `.env`
   (клиент создаётся в консоли Keycloak: service account, роли realm-management users/groups/organizations, без standard flow).
   Не заданы — как раньше, клиент `portal`.

## Обновление (уже задеплоен)

- Новая сборка, переменные/конфиги не менялись: IAM-токен → `11-idp-portal_image.sh` →
  `update-compose.sh` (короткая процедура skill `rulink-service-deploy`).
- Изменились `resources/` или `.env`: актуализировать их в `/opt/services/z-config/idp-portal/`
  и в общем `.env`, затем `sudo /opt/services/z-config/update-idp-portal.sh` (копирует конфиги,
  восстанавливает владельца 1654, рестартит контейнер).

## Health-проверки

```bash
sudo docker ps --filter name=idp-portal                               # Up (healthy)
sudo docker logs --tail 50 idp-portal                                 # нет ошибок старта
curl -s -o /dev/null -w "%{http_code}\n" http://127.0.0.1:10013/api/me  # 401 (WWW-Authenticate: Bearer)
curl -s -o /dev/null -w "%{http_code}\n" https://idp-portal.rulink.io/  # 302 → Keycloak (authorization endpoint)
```

Healthcheck контейнера — `GET /api/me` без токена → `401` (приложение отвечает, Keycloak не нужен).
`/` анонимно → `302` на Keycloak — проверяет связку с IdP (discovery + PAR), только вручную: при
недоступном Keycloak `/` отдаёт 500, а не 302.

После рестарта всего стека (`update-compose.sh`) discovery Keycloak ещё ~1 мин недоступен ПОСЛЕ того, как
`keycloak-rulink` стал `healthy`: в это время `/`, `/Users`, `/Organizations` по публичному URL отвечают `500`
(в логе портала — `IDX20803`/`IDX20807` «Unable to retrieve document from …/.well-known/openid-configuration»),
затем `302`. 30.11: контейнер healthy через 35 с, discovery заработал к ~70–90 с. Проверку `/` делайте не раньше
чем через ~90 с после старта стека — иначе ложная тревога и три ERROR в логе портала.
