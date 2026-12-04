# Личный кабинет RuLink

Account — приложение Razor Pages для пользователей realm `rulink`. Профиль читается и сохраняется через `/realms/rulink/account/` с access token вошедшего пользователя. Группы и realm-роли отображаются из клеймов текущей OIDC-сессии. Действия с паролем и электронной почтой открывают соответствующую форму Keycloak и возвращают пользователя в кабинет.

## Публикация на srv-05

| Параметр | Значение |
|---|---|
| Сервер | `srv-05.oblakotech.ru` |
| Публичный адрес | `https://account.rulink.io` |
| Порт хоста → порт контейнера | `127.0.0.1:10015` → `8080/tcp` |
| Контейнер | `identityservice-account` |
| Образ | `cr.yandex/crp9et2dv05vocv8pagt/identityservice-account:latest` |
| OIDC-клиент | `rulink-account`, realm `rulink` |
| Секрет | `ACCOUNT_CLIENT_SECRET`, выдаёт Keycloak для этого клиента |

Для стенда callback входа — `https://account.rulink.io/signin-oidc`, выхода — `https://account.rulink.io/signout-callback-oidc`. Установщик проверяет, что upstream nginx совпадает с портом в `envexample` и что порт доступен.

Файлы стенда и порядок сборки приведены в [инструкции деплоя Account](../../deploy/account/README.md).

## Подготовка Keycloak 26.7.5

1. Создайте OIDC-клиент `rulink-account`. Включите Client authentication и Standard flow, задайте PKCE S256. Оставьте Service accounts, Direct access grants и Implicit flow выключенными. Для локального запуска задайте Valid redirect URIs `https://localhost:7006/signin-oidc` и Valid post logout redirect URIs `https://localhost:7006/signout-callback-oidc`.
2. Подключите клиентские scopes `openid` (в протоколе), `profile`, `email`, `roles` и созданный bootstrap-скриптом `groups`. Для групп и ролей используйте существующие мапперы realm. Для чтения и записи профиля в access token пользователя должны попадать аудитория `account` и роль клиента `account/manage-account`. Встроенный клиент Keycloak `account` должен быть включён.
3. На srv-05 по решению владельца используется существующая схема User profile. В ней отсутствуют `middleName`, `phoneNumber` и `passwordChangeDisabled`. В разделе «Личные данные» пользователь редактирует имя и фамилию. Кабинет показывает телефон, если Account API вернул номер, и блокирует смену пароля, если API вернул `passwordChangeDisabled=true`. Если API скрывает или отбрасывает флаг, кабинет разрешает переход к смене пароля.
4. Настройте SMTP в Realm settings → Email. В Authentication → Required actions включите `VERIFY_EMAIL`, `UPDATE_PASSWORD` и `UPDATE_EMAIL`. Для последнего действия нужна серверная feature `update-email`. Включите в его настройках Force Email Verification, чтобы Keycloak проверял новый адрес до замены. Атрибут email должен быть доступен пользователю для изменения. Восстановление забытого пароля до входа доступно на странице Keycloak при включённом Forgot password.

На srv-05 у трёх действий включён `enabled` и выключен `defaultAction`. У `UPDATE_EMAIL` задано `config.verifyEmail=true`, а у realm сохранено `verifyEmail=false`. Новый адрес подтверждается до замены, текущий адрес пользователь может подтвердить по кнопке. Эти настройки проверены через Admin REST 03.12.2026.

## Запуск из src

Передайте секрет созданного клиента через переменную окружения `ACCOUNT_CLIENT_SECRET` (либо `IDENTITY__CLIENTSECRET`). Локальный issuer по умолчанию — `http://127.0.0.1:10020/realms/rulink`. Переопределение — `IDENTITY__AUTHORITY`.

```powershell
dotnet run --project Account --launch-profile https
dotnet test Account/tests/Account.Tests/Account.Tests.csproj
```

Локальный адрес — `https://localhost:7006`. Приложению нужен доступ на запись в каталог ключей Data Protection (`OTECHSERVICE__PERSISTENTKEY`). В контейнере можно подключить конфигурацию приложения и NLog по путям `/opt/resources/appsettings.json` и `/opt/resources/nlog.config`, как у Portal. Внешний appsettings целиком заменяет встроенный. Пример секций Identity и OTechService находится в appsettings.json проекта.
