namespace Portal;

/// <summary>
/// Настройки портала вне аутентификации (секция Portal в appsettings / env Portal__*):
/// подключение к Keycloak Admin REST API от сервис-аккаунта клиента portal.
/// Параметры аутентификации (Authority, ClientId, ClientSecret) — секция Identity библиотеки
/// IdentityService (<c>IdentityConfiguration</c>): клиент portal один и тот же для OIDC-логина
/// и для client_credentials (AdminTokenProvider). Секрет в файле конфигурации не хранится — только env.
/// </summary>
public sealed class PortalOptions
{
    /// <summary>Realm Keycloak (по умолчанию rulink) — путь Admin REST и token endpoint для client_credentials.</summary>
    public string Realm { get; set; } = "rulink";

    /// <summary>Базовый URL Keycloak для Admin REST API и client_credentials (dev: http://127.0.0.1:10020).</summary>
    public string KeycloakBaseUrl { get; set; } = "http://127.0.0.1:10020";
}
