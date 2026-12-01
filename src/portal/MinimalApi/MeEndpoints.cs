using System.Security.Claims;
using IdentityService;
using Portal.Models;
using Portal.Services;

namespace Portal.MinimalApi;

/// <summary><c>GET /api/me</c> — кто я: клеймы, фиксированные роли, сервисы из Keycloak.</summary>
public static class MeEndpoints
{
    /// <remarks>
    /// Роли — константы портала; сервисы — из Keycloak, только те, что пользователь и так видит в UI (аудит 01.12.2026 L10):
    /// суперадмин — реестр всех известных имён, админ организации — availableServices своей организации, остальным — пусто.
    /// Доступен любому аутентифицированному (UI использует <c>catalog</c> на обзорной странице).
    /// </remarks>
    public static IEndpointConventionBuilder MapMeEndpoints(this IEndpointRouteBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        return api.MapGet("/me", async (ClaimsPrincipal user, PortalAdminService svc, CancellationToken ct) => Results.Ok(new
        {
            name = user.Identity?.Name,
            email = user.FindFirst("email")?.Value,
            organization = user.Organization(),
            roles = user.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList(),
            groups = user.Groups(),
            isSuperAdmin = PortalAdminService.IsSuperAdmin(user),
            catalog = new
            {
                roles = ServiceCatalog.Roles,
                services = await CatalogServicesAsync(user, svc, ct),
            },
        }))
        .WithSummary("Кто я: клеймы, фиксированные роли, сервисы из Keycloak (реестр — суперадмину, свои — админу организации)")
        .RequireAuthorization();
    }

    /// <summary>Сервисы для каталога в выдаче API (аудит 01.12.2026 L10): суперадмин — реестр Keycloak, админ организации —
    /// availableServices своей организации, остальные аутентифицированные — пустой список.</summary>
    private static async Task<List<string>> CatalogServicesAsync(ClaimsPrincipal user, PortalAdminService svc, CancellationToken ct)
        => PortalAdminService.IsSuperAdmin(user)
            ? (await svc.ListKnownServicesAsync(ct)).Select(s => s.Name).ToList()
            : PortalAdminService.IsOrgAdmin(user)
                ? (await svc.ListOrgAvailableServicesAsync(user, ct)).Select(s => s.Name).ToList()
                : [];
}
