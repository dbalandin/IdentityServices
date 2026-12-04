# Развёртывание Account на srv-05

Для `https://account.rulink.io` nginx пересылает запросы на `127.0.0.1:10015`. Docker направляет их на порт `8080/tcp` контейнера `identityservice-account`. Порт хоста задаётся в `envexample`, адрес upstream — в `nginx/identityservice-account.site`.

## Сборка из корня IdentityPortal

```bash
docker build --build-context identityservice=../IdentityService/IdentityService \
             --build-context otech=../../OTech.Shared \
             --provenance=false --sbom=false \
             -t cr.yandex/crp9et2dv05vocv8pagt/identityservice-account:latest src/Account
docker push cr.yandex/crp9et2dv05vocv8pagt/identityservice-account:latest
```

## Первая установка

1. Перенесите содержимое `deploy/account/` в `/home/dbalandin/account/`. Файл `.env` в этом каталоге содержит `ACCOUNT_CLIENT_SECRET` клиента `rulink-account`; владелец файла — root, права — `0600`. Публичные параметры установщик читает отдельно из `envexample`.
2. Передайте IAM-токен через stdin скрипту `sudo bash 11-identityservice-account_image.sh`.
3. Проверьте конфигурацию командой `docker compose config --quiet` для собранного проекта. Скрипт `sudo bash 12-identityservice-account_deploy.sh` проверяет порт, переносит публичные параметры в общий dotenv, устанавливает секрет в отдельный `/opt/services/z-config/identityservice-account.env` (root:oblakotech-srv, 0640) и готовит каталоги ресурсов, логов и ключей Data Protection.
4. Примените конфигурацию штатными скриптами `sudo /opt/services/z-config/update-compose.sh` и `sudo /opt/services/z-config/update-nginx.sh`.
5. Проверьте статус `docker inspect --format '{{.State.Health.Status}}' identityservice-account`. Запрос `https://account.rulink.io/` без cookie должен вернуть 302 на Keycloak с callback на домене Account.

После обновления ресурсов примените их через `sudo /opt/services/z-config/update-identityservice-account.sh`. Настройки атрибутов профиля, почты и действий Keycloak описаны в [README приложения](../../src/Account/README.md).

При первой установке на srv-05 рабочая конфигурация Compose отличалась от копии в z-config. В обе копии внесли только секцию Account и публичные переменные сервиса. Контейнер запустили из `/opt/services/rulink-compose` командой `docker compose up -d --no-deps identityservice-account`, затем включили сайт nginx, проверили `nginx -t` и выполнили reload.

Для проверки напрямую с хоста используйте `curl -s -o /dev/null -w '%{http_code}\n' http://127.0.0.1:10015/css/site.css` (200). Для проверки входа передайте тот же внешний адрес и протокол, что передаёт nginx:

```bash
curl -s -o /dev/null -w '%{http_code}\n' -H 'Host: account.rulink.io' \
  -H 'X-Forwarded-Proto: https' http://127.0.0.1:10015/   # 302
```

При обращении к корню по внутреннему HTTP-адресу без этих заголовков Account формирует callback на loopback, Keycloak отклоняет его и приложение отвечает 500.
