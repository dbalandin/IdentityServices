namespace Portal.Models;

// Модели портала для API (/api/*) и UI (Razor Pages): запросы и выдача PortalAdminService — одни и те же типы
// для обоих входов (task-07). Инварианты и org-изоляция — Services/PortalAdminService (единственное место правил).

/// <summary>
/// Запрос на создание пользователя (API + Web UI используют одно и то же).
/// <see cref="TemporaryPassword"/> — сменить пароль при первом входе (required action UPDATE_PASSWORD);
/// <see cref="PasswordChangeDisabled"/> — признак «запретить смену пароля» (сохраняется в атрибуте пользователя
/// <c>passwordChangeDisabled</c>; сам Keycloak 26 смену пароля отдельному пользователю не запрещает).
/// Вместе не выбираются (иначе 400).
/// </summary>
public sealed record CreateUserRequest(
    string Email,
    string? FirstName,
    string? LastName,
    string Role,
    IReadOnlyList<string> Groups,
    IReadOnlyList<string> Services,
    string? Password,
    bool TemporaryPassword,
    bool PasswordChangeDisabled = false);

/// <summary>Запрос на обновление пользователя (назначения заменяются целиком).</summary>
public sealed record UpdateUserRequest(
    string? FirstName,
    string? LastName,
    bool? Enabled,
    string? Role,
    IReadOnlyList<string>? Groups,
    IReadOnlyList<string>? Services);

/// <summary>Пользователь организации в выдаче API/UI.</summary>
public sealed record PortalUserView(
    string Id,
    string Username,
    string? FirstName,
    string? LastName,
    bool Enabled,
    IReadOnlyList<string> Services,
    IReadOnlyList<string>? Roles = null,
    IReadOnlyList<string>? Groups = null);

/// <summary>Группа для выдачи.</summary>
public sealed record PortalGroupView(string Id, string Name);

/// <summary>
/// Сервис из availableServices организации для UI (task-12): <see cref="Name"/> — значение атрибута
/// (имя сервиса, им назначается пользователь), <see cref="Title"/> — надпись: title из Data/services.yml,
/// если записи нет — само имя.
/// </summary>
public sealed record PortalServiceView(string Name, string Title);

/// <summary>Организация для выдачи (суперадмин).</summary>
public sealed record PortalOrgView(string Alias, string Name, IReadOnlyList<string> AvailableServices);
