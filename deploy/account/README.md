# Развёртывание Account на srv-05

Для `https://account.rulink.io` nginx пересылает запросы на `127.0.0.1:10015`. Docker направляет их на порт `8080/tcp` контейнера `account`. Порт хоста задаётся в `envexample`, адрес upstream — в `nginx/account.site`.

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
3. Из каталога сервиса выполните `sudo bash 12-identityservice-account_deploy.sh`. Установщик проверяет порт и конфигурацию Compose, переносит параметры в общий dotenv и подготавливает каталоги для ресурсов, логов и ключей Data Protection.
4. Примените конфигурацию штатными скриптами `sudo /opt/services/z-config/update-compose.sh` и `sudo /opt/services/z-config/update-nginx.sh`.
5. Проверьте статус `docker inspect --format '{{.State.Health.Status}}' account`. Запрос `https://account.rulink.io/` без cookie должен вернуть 302 на Keycloak с callback на домене Account.

После обновления ресурсов примените их через `sudo /opt/services/z-config/update-identityservice-account.sh`. Настройки атрибутов профиля, почты и действий Keycloak описаны в [README приложения](../../src/Account/README.md).
