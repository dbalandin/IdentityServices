using System.Text.Json.Serialization;

namespace Portal.KeycloakAdmin;

/// <summary>UserRepresentation Keycloak Admin REST (используемые порталом поля).</summary>
public sealed class KcUser
{
    public string? Id { get; set; }
    public string? Username { get; set; }
    public string? Email { get; set; }
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public bool Enabled { get; set; } = true;
    public bool EmailVerified { get; set; } = true;
    public Dictionary<string, List<string>>? Attributes { get; set; }
    public List<string>? RequiredActions { get; set; }

    /// <summary>Сервисы пользователя из атрибута services (строка через пробел — формат task-02).</summary>
    [JsonIgnore]
    public IReadOnlyList<string> Services =>
        Attributes is not null && Attributes.TryGetValue("services", out var values)
            ? (values.SelectMany(v => v.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToList())
            : [];

    /// <summary>
    /// Атрибут-признак «запретить смену пароля». Keycloak 26 не умеет запрещать смену пароля отдельному пользователю
    /// (Account Console меняет его через application-initiated action без проверки прав), поэтому признак — данные для
    /// продуктовых UI и дальнейших решений, а не ограничение самого Keycloak.
    /// </summary>
    public const string PasswordChangeDisabledAttribute = "passwordChangeDisabled";

    /// <summary>Установлен ли признак «запретить смену пароля» (атрибут <see cref="PasswordChangeDisabledAttribute"/> = «true»).</summary>
    [JsonIgnore]
    public bool PasswordChangeDisabled =>
        Attributes is not null && Attributes.TryGetValue(PasswordChangeDisabledAttribute, out var values)
        && values.Any(v => string.Equals(v.Trim(), "true", StringComparison.OrdinalIgnoreCase));
}

/// <summary>GroupRepresentation (портал работает с группами верхнего уровня `<org>-*`).</summary>
public sealed class KcGroup
{
    public string? Id { get; set; }
    public string? Name { get; set; }
}

/// <summary>RoleRepresentation (realm-роли user/admin/auditor).</summary>
public sealed class KcRole
{
    public string? Id { get; set; }
    public string? Name { get; set; }
}

/// <summary>OrganizationRepresentation Keycloak Organizations (KC 26+).</summary>
public sealed class KcOrganization
{
    public string? Id { get; set; }
    public string? Alias { get; set; }
    public string? Name { get; set; }
    public bool Enabled { get; set; } = true;
    public Dictionary<string, List<string>>? Attributes { get; set; }

    /// <summary>availableServices организации — задаёт суперадмин (PRD FR 6.6); каждый сервис отдельным значением атрибута.</summary>
    [JsonIgnore]
    public IReadOnlyList<string> AvailableServices =>
        Attributes is not null && Attributes.TryGetValue("availableServices", out var values)
            ? values.Where(v => !string.IsNullOrWhiteSpace(v)).ToList()
            : [];
}
