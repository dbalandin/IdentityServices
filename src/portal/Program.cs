using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using IdentityService;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using NLog;
using Portal;
using Portal.Configuration;
using Portal.KeycloakAdmin;
using WebAppServicesExtensions;

// ─────────────────────────────────────────────────────────────────────────────
// portal — ASP.NET Core (.NET 10) портал администратора IdentityService (task-07):
//   • OIDC-логин администраторов (confidential-клиент `portal`, task-02);
//   • API /api/* — Bearer-JWT (токены realm rulink; UI ходит с cookie);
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

// ── ошибки API: Portal* → 403/404/400 (ProblemDetails-подобный JSON) ─────────

app.Use(async (ctx, next) =>
{
    try
    {
        await next(ctx);
    }
    catch (PortalForbiddenException ex) { await ApiErrorExtensions.WriteApiError(ctx, 403, ex.Message); }
    catch (PortalNotFoundException ex) { await ApiErrorExtensions.WriteApiError(ctx, 404, ex.Message); }
    catch (PortalValidationException ex) { await ApiErrorExtensions.WriteApiError(ctx, 400, ex.Message, ex.Details); }
    catch (KeycloakAdminException ex)
    {
        ctx.RequestServices.GetRequiredService<ILogger<Program>>()
            .LogError(ex, "Keycloak Admin REST недоступен/ошибка");
        await ApiErrorExtensions.WriteApiError(ctx, 502, "identity backend error");
    }
});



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

app.MapGet("/api/me", async (ClaimsPrincipal user, PortalAdminService svc, CancellationToken ct) => Results.Ok(new
{
    name = user.Identity?.Name,
    email = user.FindFirst("email")?.Value,
    organization = user.Organization(),
    roles = user.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList(),
    groups = user.Groups(),
    isSuperAdmin = PortalAdminService.IsSuperAdmin(user),
    // роли — константы портала; сервисы — из Keycloak, только те, что пользователь и так видит в UI (аудит L10):
    // суперадмин — реестр всех известных имён, админ организации — availableServices своей организации, остальным — пусто
    catalog = new
    {
        roles = ServiceCatalog.Roles,
        services = await CatalogServicesAsync(user, svc, ct),
    },
}))
.WithSummary("Кто я: клеймы, фиксированные роли, сервисы из Keycloak (реестр — суперадмину, свои — админу организации)")
.RequireAuthorization();

app.MapGet("/api/catalog", async (PortalAdminService svc, CancellationToken ct) => Results.Ok(new
{
    roles = ServiceCatalog.Roles,
    services = (await svc.ListKnownServicesAsync(ct)).Select(s => s.Name).ToList(),
}))
.WithSummary("Роли — фиксированные константы портала (создавать нельзя); сервисы — реестр Keycloak: " +
              "объединение availableServices всех организаций (новое имя вводит суперадмин в /Organizations). " +
              "Админ организации / суперадмин (аудит 01.12.2026 L10)")
.RequireAuthorization("OrgAdminOrSuperAdmin");

app.MapGet("/api/services", async (ClaimsPrincipal user, PortalAdminService svc, CancellationToken ct) =>
    Results.Ok(await svc.ListOrgAvailableServicesAsync(user, ct)))
.WithSummary("availableServices СВОЕЙ организации из Keycloak: [{name, title}] — что можно назначать пользователям")
.RequireAuthorization("OrgAdmin");

app.MapGet("/api/users", async (ClaimsPrincipal user, PortalAdminService svc,
    string? search, int? first, int? max, CancellationToken ct) =>
    Results.Ok(await svc.ListUsersAsync(user, search, first ?? 0, max ?? 100, ct)))
.WithSummary("Пользователи СВОЕЙ организации")
.RequireAuthorization("OrgAdmin");

app.MapGet("/api/users/{id}", async (ClaimsPrincipal user, PortalAdminService svc,
    string id, CancellationToken ct) => Results.Ok(await svc.GetUserAsync(user, id, ct)))
.WithSummary("Пользователь своей организации (+роли/группы); чужая организация → 403")
.RequireAuthorization("OrgAdmin");

app.MapPost("/api/users", async (ClaimsPrincipal user, PortalAdminService svc,
    CreateUserRequest req, CancellationToken ct) =>
{
    var id = await svc.CreateUserAsync(user, req, ct);
    return Results.Created($"/api/users/{id}", new { id });
})
.WithSummary("Создать пользователя в своей организации (email, роль, группы, services ⊆ availableServices)")
.RequireAuthorization("OrgAdmin");

app.MapPut("/api/users/{id}", async (ClaimsPrincipal user, PortalAdminService svc,
    string id, UpdateUserRequest req, CancellationToken ct) =>
{
    await svc.UpdateUserAsync(user, id, req, ct);
    return Results.NoContent();
})
.WithSummary("Обновить пользователя своей организации (имя, роль, группы, services)")
.RequireAuthorization("OrgAdmin");

app.MapDelete("/api/users/{id}", async (ClaimsPrincipal user, PortalAdminService svc,
    string id, CancellationToken ct) =>
{
    await svc.DeleteUserAsync(user, id, ct);
    return Results.NoContent();
})
.WithSummary("Удалить пользователя своей организации")
.RequireAuthorization("OrgAdmin");

app.MapPost("/api/users/{id}/password", async (ClaimsPrincipal user, PortalAdminService svc,
    string id, PasswordRequest req, CancellationToken ct) =>
{
    await svc.SetPasswordAsync(user, id, req.Password, req.Temporary, ct);
    return Results.NoContent();
})
.WithSummary("Смена/сброс пароля; temporary=true → одноразовый пароль + UPDATE_PASSWORD при входе")
.RequireAuthorization("OrgAdmin");

app.MapGet("/api/groups", async (ClaimsPrincipal user, PortalAdminService svc, CancellationToken ct) =>
    Results.Ok(await svc.ListGroupsAsync(user, ct)))
.WithSummary("Группы СВОЕЙ организации (префикс <org>-)")
.RequireAuthorization("OrgAdmin");

app.MapPost("/api/groups", async (ClaimsPrincipal user, PortalAdminService svc,
    GroupRequest req, CancellationToken ct) =>
{
    var group = await svc.CreateGroupAsync(user, req.Name, ct);
    return Results.Created($"/api/groups/{group.Id}", group);
})
.WithSummary("Создать группу своей организации (префикс добавляется автоматически)")
.RequireAuthorization("OrgAdmin");

app.MapDelete("/api/groups/{id}", async (ClaimsPrincipal user, PortalAdminService svc,
    string id, CancellationToken ct) =>
{
    await svc.DeleteGroupAsync(user, id, ct);
    return Results.NoContent();
})
.WithSummary("Удалить группу своей организации")
.RequireAuthorization("OrgAdmin");

app.MapGet("/api/organizations", async (ClaimsPrincipal user, PortalAdminService svc, CancellationToken ct) =>
    Results.Ok(await svc.ListOrganizationsAsync(user, ct)))
.WithSummary("[суперадмин] Список организаций с availableServices")
.RequireAuthorization("SuperAdmin");

app.MapPost("/api/organizations", async (ClaimsPrincipal user, PortalAdminService svc,
    CreateOrgRequest req, CancellationToken ct) =>
{
    var org = await svc.CreateOrganizationAsync(user, req.Alias, req.Name, req.Services, ct);
    return Results.Created($"/api/organizations/{org.Alias}", org);
})
.WithSummary("[суперадмин] Создать организацию (availableServices — имена-идентификаторы: известные Keycloak или новые)")
.RequireAuthorization("SuperAdmin");

app.MapPut("/api/organizations/{alias}", async (ClaimsPrincipal user, PortalAdminService svc,
    string alias, UpdateOrgRequest req, CancellationToken ct) =>
    Results.Ok(await svc.UpdateOrganizationAsync(user, alias, req.Name, req.Services, ct)))
.WithSummary("[суперадмин] Изменить availableServices организации")
.RequireAuthorization("SuperAdmin");

app.Run();

// ── записи запросов API (body-модели) ────────────────────────────────────────

/// <summary>Сервисы для каталога в выдаче API (аудит 01.12.2026 L10): суперадмин — реестр Keycloak, админ организации —
/// availableServices своей организации, остальные аутентифицированные — пустой список.</summary>
static async Task<List<string>> CatalogServicesAsync(ClaimsPrincipal user, PortalAdminService svc, CancellationToken ct)
    => PortalAdminService.IsSuperAdmin(user)
        ? (await svc.ListKnownServicesAsync(ct)).Select(s => s.Name).ToList()
        : PortalAdminService.IsOrgAdmin(user)
            ? (await svc.ListOrgAvailableServicesAsync(user, ct)).Select(s => s.Name).ToList()
            : [];

/// <summary>Смена/сброс пароля.</summary>
public sealed record PasswordRequest(string Password, bool Temporary);

/// <summary>Создание группы (имя без префикса организации).</summary>
public sealed record GroupRequest(string Name);

/// <summary>Создание организации (суперадмин).</summary>
public sealed record CreateOrgRequest(string Alias, string Name, IReadOnlyList<string> Services);

/// <summary>Обновление организации (суперадмин).</summary>
public sealed record UpdateOrgRequest(string? Name, IReadOnlyList<string> Services);

/// <summary>Для xUnit (WebApplicationFactory).</summary>
public partial class Program;

// ── хелпер ошибок API ────────────────────────────────────────────────────────

internal static class ApiErrorExtensions
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task WriteApiError(HttpContext ctx, int status, string message,
        IReadOnlyList<string>? details = null)
    {
        if (ctx.Response.HasStarted) return;
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json";
        await ctx.Response.WriteAsync(JsonSerializer.Serialize(new
        {
            error = message,
            details = details ?? [],
        }, Json));
    }
}


static class LogHolder
{
    public static readonly Logger Logger = LogManager.GetCurrentClassLogger();
}