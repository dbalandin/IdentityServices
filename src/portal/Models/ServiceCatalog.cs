using Portal.Services;

namespace Portal.Models;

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
    /// <summary>Прикладные realm-роли (realm `rulink`, task-02), назначаемые порталом; технические роли KC не входят.</summary>
    public static readonly IReadOnlyList<string> Roles = ["user", "admin", "auditor"];

    /// <summary>
    /// Роль суперадмина портала (аудит безопасности 01.12.2026, H2): управление организациями доступно только
    /// при её наличии — fail-closed. Роль создаёт только realm-bootstrap.sh / консоль Keycloak и порталом
    /// НЕ назначается (в <see cref="Roles"/> не входит). Прежнее правило «аутентифицирован вне организаций»
    /// делало суперадмином любого пользователя без клейма organization, в т.ч. токены client_credentials.
    /// </summary>
    public const string SuperAdminRole = "superadmin";

    /// <summary>Роли, которые портал учитывает в сессии/токене при проверке актуальности (<see cref="SessionValidator"/>).</summary>
    public static readonly IReadOnlyList<string> SessionRoles = [.. Roles, SuperAdminRole];

    public static bool IsKnownRole(string? role) => role is not null && Roles.Contains(role);
}
