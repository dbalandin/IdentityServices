# Task 07: src/portal — ASP.NET 10 портал администратора (P4)

- **Статус:** done (реализовано + тесты Portal.Tests 20/20 PASS на фейке Admin REST: org-изоляция 403, валидации 400, суперадмин, UI-challenge; живой прогон compose+init+портал — остаточная проверка владельца через suite task-08, docker-сокет в среде агента недоступен)
- **Фаза:** PRD P4
- **Зависимости:** task-02 (realm, клиент `portal`, организации, пользователи)
- **Источник:** план §5.7, §6; PRD FR 6, milestone P4

## Цель

Портал администратора: CRUD пользователей и групп своей организации, назначение ролей и сервисов, функции суперадмина. Поверх Keycloak Admin REST API, org-изоляция — в логике портала.

## Что сделать

`src/portal/` — ASP.NET Core **.NET 10**:

1. **Аутентификация**:
   - OIDC-логин администратора через Keycloak (конфиденциальный клиент `portal`);
   - сервис-аккаунт портала для вызовов Keycloak Admin REST API (секрет из `.env`).
2. **API (минимум)**:
   - CRUD пользователей своей организации: создание (email), назначение групп/ролей/атрибута `services`;
   - валидация `services ⊆ availableServices` организации пользователя (список сервисов — фиксированные константы портала: `cryptoservice`, `cadastralservice`, `cadastralanalyticservice`);
   - CRUD групп своей организации;
   - смена/сброс пароля пользователя (set-password / required action `UPDATE_PASSWORD`);
   - суперадмин: CRUD организаций, управление атрибутом `availableServices` организации.
3. **Org-изоляция** — единственное место инварианта «admin видит только свою организацию»:
   - admin организации A при запросе пользователей/групп организации B → 403/404;
   - покрыть тестами (task-08).
4. **Запреты** (по PRD):
   - создание realm-ролей через портал невозможно (роли только `user`/`admin`/`auditor`);
   - создание элементов scope невозможно (список фиксирован константами).
5. **Минимальный Web UI**: список пользователей/групп, формы создания (Razor Pages или минимальный JS — на усмотрение исполнителя).
6. Зафиксировать изменение в `docs/CHANGELOG.md`.

## Критерии готовности (из плана §7, P4)

- [x] Через API портала создан пользователь в org A (email, роль, группа, services) — тест `CreateUser_Assigns_Role_Groups_Services_Org_And_TempPassword` (мок Admin REST); живой прогон — suite task-08 (владелец)
- [x] admin org A получает 403 при доступе к пользователям org B — `Cross_Org_User_Access_Is_Forbidden` (GET/PUT/DELETE/password)
- [x] Суперадмин создаёт организацию и меняет её `availableServices` — `SuperAdmin_Lists_Creates_And_Updates_Organizations`
- [x] Назначение пользователю сервиса вне `availableServices` организации → 400 — `CreateUser_With_Service_Outside_Org_AvailableServices_Is_400`
- [x] Web UI показывает пользователей/группы и позволяет создать пользователя — Razor Pages (Users/Groups/Organizations/Index); автопроверка — OIDC-challenge (`Root_Page_Challenges_With_Oidc_Redirect`), живой просмотр в браузере — владелец
- [x] Запись в `docs/CHANGELOG.md`

## Ссылки

- план §4 «Целевая архитектура», §6 «Безопасность»
- docs/tasks/task-08.md — тесты орг-изоляции

## Уточнение 2026-11-30

Локальный каталог сервисов (`ServiceCatalog.Services`, пункты 2 и 4 выше: «список сервисов — фиксированные константы
портала», «создание элементов scope невозможно») удалён: список сервисов портал нигде не хранит — `availableServices`
организации и реестр известных имён (объединение `availableServices` всех организаций) читаются из Keycloak, новое имя
вводит суперадмин (проверяется только формат — `ServiceName`). См. CHANGELOG 2026-11-30 22:34.
