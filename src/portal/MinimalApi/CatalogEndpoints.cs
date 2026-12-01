using System.Security.Claims;
using Portal.Models;
using Portal.Services;

namespace Portal.MinimalApi;

/// <summary>
/// Справочники API: <c>GET /api/catalog</c> (роли + реестр сервисов Keycloak) и <c>GET /api/services</c>
/// (availableServices своей организации). Роли — фиксированные константы портала (<see cref="ServiceCatalog"/>),
/// локального каталога сервисов нет: имена портал читает из Keycloak (<c>PortalAdminService</c>).
/// </summary>
public static class CatalogEndpoints
{
    public static IEndpointConventionBuilder MapCatalogEndpoints(this IEndpointRouteBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("/catalog", async (PortalAdminService svc, CancellationToken ct) => Results.Ok(new
        {
            roles = ServiceCatalog.Roles,
            services = (await svc.ListKnownServicesAsync(ct)).Select(s => s.Name).ToList(),
        }))
        .WithSummary("Роли — фиксированные константы портала (создавать нельзя); сервисы — реестр Keycloak: " +
                     "объединение availableServices всех организаций (новое имя вводит суперадмин в /Organizations). " +
                     "Админ организации / суперадмин (аудит 01.12.2026 L10)")
        .RequireAuthorization("OrgAdminOrSuperAdmin");

        return api.MapGet("/services", async (ClaimsPrincipal user, PortalAdminService svc, CancellationToken ct) =>
                Results.Ok(await svc.ListOrgAvailableServicesAsync(user, ct)))
            .WithSummary("availableServices СВОЕЙ организации из Keycloak: [{name, title}] — что можно назначать пользователям")
            .RequireAuthorization("OrgAdmin");
    }
}
