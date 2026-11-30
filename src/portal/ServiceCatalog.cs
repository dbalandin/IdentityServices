namespace Portal;

/// <summary>
/// Фиксированные константы портала (PRD FR 6): прикладные realm-роли.
/// Портал НЕ позволяет создавать роли — список ниже исчерпывающий; расширение — отдельное решение
/// (версия контракта + init-скрипт + CHANGELOG).
///
/// Каталога сервисов здесь намеренно нет: какие сервисы существуют и какие доступны организации — мастер-данные
/// Keycloak (атрибут организации availableServices, task-12). Реестр известных имён портал читает из Keycloak
/// (<see cref="PortalAdminService.ListKnownServicesAsync"/>), новое имя вводит суперадмин; проверяется только
/// формат имени (<see cref="ServiceName"/>).
/// </summary>
public static class ServiceCatalog
{
    /// <summary>Прикладные realm-роли (realm `rulink`, task-02); технические роли KC не входят.</summary>
    public static readonly IReadOnlyList<string> Roles = ["user", "admin", "auditor"];

    public static bool IsKnownRole(string? role) => role is not null && Roles.Contains(role);
}
