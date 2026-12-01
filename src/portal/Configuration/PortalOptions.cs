namespace Portal.Configuration;

/// <summary>
/// Настройки портала вне аутентификации (секция Portal в appsettings / env Portal__*):
/// подключение к Keycloak Admin REST API от сервис-аккаунта, периодическая проверка сессии.
/// Параметры аутентификации (Authority, ClientId, ClientSecret) — секция Identity библиотеки
/// IdentityService (<c>IdentityConfiguration</c>): для OIDC-логина используется клиент portal.
/// Секреты в файле конфигурации не хранятся — только env.
/// </summary>
public sealed class PortalOptions
{
    /// <summary>Realm Keycloak (по умолчанию rulink) — путь Admin REST и token endpoint для client_credentials.</summary>
    public string Realm { get; set; } = "rulink";

    /// <summary>Базовый URL Keycloak для Admin REST API и client_credentials (dev: http://127.0.0.1:10020).</summary>
    public string KeycloakBaseUrl { get; set; } = "http://127.0.0.1:10020";

    /// <summary>
    /// Клиент сервис-аккаунта для Admin REST (аудит безопасности 01.12.2026, M5). Отдельный клиент с правами
    /// только на users/groups/organizations — чтобы секрет OIDC-логина не давал manage-users и наоборот.
    /// Пусто — используется клиент OIDC-логина (<c>Identity:ClientId</c>/<c>Identity:ClientSecret</c>), как раньше.
    /// </summary>
    public string? AdminClientId { get; set; }

    /// <summary>Секрет <see cref="AdminClientId"/> — только из env (<c>PORTAL__ADMINCLIENTSECRET</c> / <c>PORTAL_ADMIN_CLIENT_SECRET</c>).</summary>
    public string? AdminClientSecret { get; set; }

    /// <summary>
    /// Минимальный интервал между проверками cookie-сессии по Keycloak (аудит 01.12.2026, M4): существует ли
    /// пользователь, <c>enabled</c>, членство в организации и роли не изменились; иначе сессия завершается.
    /// Значение по умолчанию — 10 минут; <see cref="Timeout.InfiniteTimeSpan"/> — проверка выключена
    /// (сессия живёт до истечения <c>Identity:CookieLifetime</c>).
    /// </summary>
    public TimeSpan SessionCheckInterval { get; set; } = TimeSpan.FromMinutes(10);
}
