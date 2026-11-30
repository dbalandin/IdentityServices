using System.Security.Claims;
using System.Text.Json;
using IdentityService;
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
builder.Services.AddSingleton(portal);

// ── авторизация: политики портала ─────────────────────────────────────────────
// OrgAdmin  — роль admin + клейм organization: управляет СВОЕЙ организацией;
// SuperAdmin — аутентифицированный пользователь ВНЕ организаций (root, task-02).

builder.Services.AddAuthorization(o =>
{
    o.AddPolicy("OrgAdmin", p => p.RequireAuthenticatedUser().RequireAssertion(ctx =>
        ctx.User.IsInRole("admin") && ctx.User.HasClaim(c => c.Type == KeycloakClaims.OrganizationClaim)));
    o.AddPolicy("SuperAdmin", p => p.RequireAuthenticatedUser().RequireAssertion(ctx =>
        !ctx.User.HasClaim(c => c.Type == KeycloakClaims.OrganizationClaim)));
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



if (!app.Environment.IsDevelopment())
    app.UseExceptionHandler("/Error");

app.UseAuthentication();
app.UseAuthorization();

app.MapRazorPages();

// GET/POST /Account/Logout (Identity:LogoutPath): удаление cookie + завершение сессии в Keycloak
// (end_session_endpoint), возврат на «/» — входит в redirect URIs клиента portal.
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
    // роли — константы портала; сервисы — из Keycloak (объединение availableServices организаций)
    catalog = new
    {
        roles = ServiceCatalog.Roles,
        services = (await svc.ListKnownServicesAsync(ct)).Select(s => s.Name).ToList(),
    },
}))
.WithSummary("Кто я: клеймы, фиксированные роли, реестр сервисов из Keycloak")
.RequireAuthorization();

app.MapGet("/api/catalog", async (PortalAdminService svc, CancellationToken ct) => Results.Ok(new
{
    roles = ServiceCatalog.Roles,
    services = (await svc.ListKnownServicesAsync(ct)).Select(s => s.Name).ToList(),
}))
.WithSummary("Роли — фиксированные константы портала (создавать нельзя); сервисы — из Keycloak: " +
              "объединение availableServices всех организаций (новое имя вводит суперадмин в /Organizations)")
.RequireAuthorization();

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