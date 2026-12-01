using System.Globalization;
using IdentityService;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using NLog;
using Portal.Configuration;
using Portal.KeycloakAdmin;
using Portal.MinimalApi;
using Portal.Models;
using Portal.Services;
using WebAppServicesExtensions;

// ─────────────────────────────────────────────────────────────────────────────
// portal — ASP.NET Core (.NET 10) портал администратора IdentityService (task-07):
//   • OIDC-логин администраторов (confidential-клиент `portal`, task-02);
//   • API /api/* — Bearer-JWT (токены realm rulink; UI ходит с cookie); маршруты — классы в MinimalApi/
//     (PortalApiEndpoints.MapPortalApi: по ресурсу Me/Catalog/Users/Groups/Organizations; ошибки API — ApiErrorHandling);
//   • Admin REST — от сервис-аккаунта клиента portal (client_credentials);
//   • org-изоляция и валидации — PortalAdminService (единственное место инвариантов);
//   • роли зафиксированы константами ServiceCatalog — создания нет; каталога сервисов в портале нет:
//     availableServices организаций и реестр известных имён — Keycloak (PortalAdminService).
// Аутентификация — библиотека IdentityService (AddRulinkIdentityService, MapRulinkAccount,
// KeycloakClaims, RealmRolesTransformer): собственных схем и хелперов в портале нет.
// Секреты: только из окружения (PORTAL_CLIENT_SECRET), в репо/конфиге их нет.
// ─────────────────────────────────────────────────────────────────────────────

var builder = WebApplication.CreateBuilder(args);

// Basic configuration
builder.AddCustomConfiguration(Configuration.AppSettingsFilePath);
builder.Services.AddCustomLogServices(Configuration.NlogConfigPath);
builder.Services.AddCustomDataProtection(builder.Configuration);
// Add ForwardedHeaders for proxy support
builder.Services.AddForwardHeaders();

var identity = IdentityConfiguration.FromConfiguration(builder.Configuration);

// Секрет confidential-клиента portal — только из окружения: IDENTITY__CLIENTSECRET, а если он не задан —
// PORTAL_CLIENT_SECRET (та же переменная .env, которой init-скрипт создаёт клиента, см. .envexample).
// Нужен и для OIDC-логина, и для client_credentials сервис-аккаунта (AdminTokenProvider).
identity.ClientSecret ??= Environment.GetEnvironmentVariable("PORTAL_CLIENT_SECRET")?.Trim();
if (string.IsNullOrWhiteSpace(identity.ClientSecret))
    throw new InvalidOperationException(
        "Identity:ClientSecret не задан: укажите PORTAL_CLIENT_SECRET (или IDENTITY__CLIENTSECRET) в окружении (из .env, см. .envexample)");

builder.Services.AddRulinkIdentityService(identity);

// Настройки вне аутентификации (Admin REST): секция Portal — Realm, KeycloakBaseUrl
var portal = builder.Configuration.GetSection("Portal").Get<PortalOptions>() ?? new PortalOptions();
// секрет сервис-клиента Admin REST (если задан Portal:AdminClientId) — только из окружения:
// IDENTITY__ADMINCLIENTSECRET-аналог PORTAL__ADMINCLIENTSECRET, фолбэк PORTAL_ADMIN_CLIENT_SECRET
portal.AdminClientSecret ??= Environment.GetEnvironmentVariable("PORTAL_ADMIN_CLIENT_SECRET")?.Trim();
if (!string.IsNullOrWhiteSpace(portal.AdminClientId) && string.IsNullOrWhiteSpace(portal.AdminClientSecret))
    throw new InvalidOperationException(
        "Portal:AdminClientId задан, но секрет не задан: укажите PORTAL__ADMINCLIENTSECRET (или PORTAL_ADMIN_CLIENT_SECRET) в окружении");
builder.Services.AddSingleton(portal);

// ── авторизация: политики портала ─────────────────────────────────────────────
// OrgAdmin  — роль admin + клейм organization: управляет СВОЕЙ организацией;
// SuperAdmin — роль superadmin (fail-closed, аудит 01.12.2026 H2): создаёт realm-bootstrap/консоль Keycloak,
//             порталом не назначается; токены сервис-аккаунтов (client_credentials) суперадминами не считаются.
//             Прежнее правило «аутентифицированный вне организаций» пропускало любого пользователя без клейма
//             organization (в т.ч. service-account-*) — теперь отсутствие клейма прав не даёт.

builder.Services.AddAuthorization(o =>
{
    o.AddPolicy("OrgAdmin", p => p.RequireAuthenticatedUser()
        .RequireAssertion(ctx => PortalAdminService.IsOrgAdmin(ctx.User)));
    o.AddPolicy("SuperAdmin", p => p.RequireAuthenticatedUser()
        .RequireAssertion(ctx => PortalAdminService.IsSuperAdmin(ctx.User)));
    o.AddPolicy("OrgAdminOrSuperAdmin", p => p.RequireAuthenticatedUser().RequireAssertion(ctx =>
        PortalAdminService.IsSuperAdmin(ctx.User) || PortalAdminService.IsOrgAdmin(ctx.User)));
});

// ── cookie-сессия (аудит 01.12.2026 M4): только HTTPS, Lax; раз в Portal:SessionCheckInterval сверяем пользователя
// с Keycloak (SessionValidator: enabled, членство в организации, роли) — иначе сессия завершается
builder.Services.AddScoped<SessionValidator>();
builder.Services.PostConfigure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme, o =>
{
    o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    o.Cookie.SameSite = SameSiteMode.Lax;
    var interval = portal.SessionCheckInterval;
    o.Events.OnValidatePrincipal = async ctx =>
    {
        if (interval == Timeout.InfiniteTimeSpan) return;
        var stored = ctx.Properties.GetString(SessionValidator.LastCheckedKey);
        var last = stored is not null
            && DateTimeOffset.TryParse(stored, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)
            ? at
            : (DateTimeOffset?)null;
        if (last is not null && DateTimeOffset.UtcNow - last < interval) return;

        var validator = ctx.HttpContext.RequestServices.GetRequiredService<SessionValidator>();
        if (!await validator.IsActiveAsync(ctx.Principal!, ctx.HttpContext.RequestAborted))
        {
            ctx.RejectPrincipal();
            // и удалить «протухшую» cookie (с чанками), как это делает cookie-обработчик при Challenge
            ctx.Options.CookieManager.DeleteCookie(ctx.HttpContext, ctx.Options.Cookie.Name, ctx.Options.Cookie.Build(ctx.HttpContext));
            return;
        }
        ctx.Properties.SetString(SessionValidator.LastCheckedKey, DateTimeOffset.UtcNow.ToString("O"));
        ctx.ShouldRenew = true; // перезаписать cookie с новой меткой времени
    };
});

// ── OIDC: ошибки удалённого входа (подделанный/устаревший callback /signin-oidc) — 400 с пояснением вместо 500
// и ERROR в логе (аудит 01.12.2026 L8); внутренние детали ошибки — только в лог
builder.Services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, o =>
{
    o.Events.OnRemoteFailure = ctx =>
    {
        var logger = ctx.HttpContext.RequestServices.GetRequiredService<ILogger<Program>>();
        logger.LogWarning("OIDC remote failure: {Message}", ctx.Failure?.Message);
        ctx.HandleResponse();
        ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
        ctx.Response.ContentType = "text/html; charset=utf-8";
        return ctx.Response.WriteAsync(
            "<!DOCTYPE html><html lang=\"ru\"><head><meta charset=\"utf-8\"><title>Вход не завершён — RuLink Admin Portal</title>" +
            "<style>body{font-family:system-ui,sans-serif;max-width:640px;margin:3rem auto;padding:0 1rem;color:#111}" +
            "a{color:#2563eb}</style></head><body><h1>Вход не завершён</h1>" +
            "<p>Ответ поставщика удостоверения некорректен или устарел (например, страница входа открыта повторно).</p>" +
            "<p><a href=\"/\">Начать заново</a></p></body></html>");
    };
});

// Admin REST: один именованный HttpClient (BaseAddress из Portal:KeycloakBaseUrl);
// токен сервис-аккаунта кэширует AdminTokenProvider
builder.Services.AddHttpClient("keycloak-admin", (sp, http) =>
{
    var opt = sp.GetRequiredService<PortalOptions>();
    http.BaseAddress = new Uri(opt.KeycloakBaseUrl);
    http.Timeout = TimeSpan.FromSeconds(30);
});
builder.Services.AddSingleton<AdminTokenProvider>();
builder.Services.AddSingleton<KeycloakAdminClient>();
// справочник названий сервисов (Data/services.yml -> name/title/url/description, task-12): читается один раз при старте
builder.Services.AddSingleton<ServiceDirectory>();
builder.Services.AddScoped<PortalAdminService>();

builder.Services.AddRazorPages();

var app = builder.Build();
LogHolder.Logger.Info("------ Application started ------");
LogHolder.Logger.Info("Version: " + Configuration.Version);
LogHolder.Logger.Info("Message: " + Configuration.Message);

app.UseForwardedHeaders();
app.UseGeneralMiddlewares();

// ── ошибки API: Portal* → 403/404/400 (ProblemDetails-подобный JSON), Keycloak Admin REST → 502 — MinimalApi/ApiErrorHandling ──

app.UseApiErrorHandling();



// статические файлы (wwwroot: css/js портала — аудит 01.12.2026 M7: без инлайн-скриптов и стилей, чтобы работала CSP)
app.UseStaticFiles();

if (!app.Environment.IsDevelopment())
    app.UseExceptionHandler("/Error");

app.UseAuthentication();
app.UseAuthorization();

app.MapRazorPages();

// POST /Account/Logout (Identity:LogoutPath): удаление cookie + завершение сессии в Keycloak
// (end_session_endpoint), возврат на «/» — входит в redirect URIs клиента portal. Только POST с antiforgery-токеном
// (аудит 01.12.2026 L2): выйти по ссылке/картинке с чужого сайта нельзя.
app.MapRulinkAccount();

// ── API ──────────────────────────────────────────────────────────────────────
// маршруты /api/* — MinimalApi/ (по ресурсу), регистрация одним вызовом; ошибки — UseApiErrorHandling выше
app.MapPortalApi();

app.Run();

/// <summary>Для xUnit (WebApplicationFactory).</summary>
public partial class Program;

static class LogHolder
{
    public static readonly Logger Logger = LogManager.GetCurrentClassLogger();
}