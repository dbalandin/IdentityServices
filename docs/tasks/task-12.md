# Task 12: Доступные для организации сервисы

- **Статус:** done (код + Portal.Tests 53/53 на моке Admin REST; живой прогон на стенде — владелец, нужен UPDATE-деплой idp-portal)
- **Фаза:** P4 (портал)
- **Зависимости:** task-02 (организации с атрибутом `availableServices`), task-07 (портал)

## Цель

keycloak должен быть мастер системой информации по организации. 
Данные об availableService храниться в keycloak

## Как сейчас
1. В keycloak создаются организации, в которых создаются пользователи.
2. Пользователь всегда принадлежит организации, таким образом у пользователя должны быть данные об организации
3. В приложении Portal, в котором администраторы организации могут управлять пользователями, есть функционал создания пользователей.
4. При создании пользователя, есть раздел "Сервисы (availableServices организации: )", далее в разделе представлены checkbox с названиями доступных сервисов. Данные для checkbox берутся из `src/portal/ServiceCatalog.cs`

## Что сделать

1. Сделай следующие изменения:
	- для страницы `/Users` и `/Users/{user_uuid}` список сервисов бери из keycloak organization / attributes
    - key = availableServices, value это string объект.
    - для отображения списка сервисов - прочитай yaml файл @src/portal/Data/services.yml, десериализуй yaml, найти `title` для соответствующего сервиса. В списке отображай его, если найти не удалось - отображай attribute.value 
    - если у пользователя уже есть выбранные значения - поставь check на элементах соответствующих checkbox
2. на странице `/Users` в форме создания нового пользователя отображай список с checkbox для выбора доступных пользователю сервисов.
3. на обоих страницах отображай список сервисов в столбец (сейчас единой строкой)
4. если требуется, сделай пометку в проекте об обязательном копировании файла  @src/portal/Data/services.yml при публикации сервиса

## Критерии готовности

- [x] `/Users` и `/Users/{id}`: чекбоксы «Сервисы» — из атрибута организации `availableServices` в Keycloak (значения — строки), не из констант `ServiceCatalog`; атрибуты реально дочитываются из Keycloak (список — с `briefRepresentation=false`, без них — `GET /organizations/{id}`) — `Create_User_Form_Service_Checkboxes_Come_From_Keycloak_With_Titles`, `Edit_Page_Service_Checkboxes_Come_From_Keycloak_With_Titles_And_Check_User_Services`, `Organizations_List_Reads_AvailableServices_From_Keycloak_Attributes`, `Org_Attributes_Are_Read_Even_If_List_Omits_Them`
- [x] Надпись — `title` из `Data/services.yml` (YamlDotNet), нет записи — значение атрибута; файл отсутствует/битый — портал работает без названий — `ServiceDirectoryTests`
- [x] Назначенные пользователю сервисы отмечены; сервис вне набора организации — disabled и при сохранении снимается; сервис из Keycloak вне `ServiceCatalog` назначается — `Edit_Page_Service_Checkboxes_…`, `CreateUser_With_Service_From_Keycloak_Outside_Catalog_Succeeds`
- [x] Список сервисов на обеих страницах — в столбик (`.checks.column`)
- [x] Копирование `Data/services.yml` при публикации зафиксировано в проекте: `Portal.csproj` (`CopyToOutputDirectory`/`CopyToPublishDirectory=Always`, комментарий), README портала и `deploy/idp-portal/README.md` (файл уезжает внутри образа); проверено `dotnet publish -o` → `Data/services.yml` в выходе
- [x] Запись в `docs/CHANGELOG.md`

## Ссылки

- `src/portal/Services/ServiceDirectory.cs` — чтение/разбор `Data/services.yml`
- `docs/contracts/jwt-claims.md` §4 — хранение `availableServices` и справочник названий


