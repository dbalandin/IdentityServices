using System.Security.Claims;
using Portal.Services;

namespace Portal.MinimalApi;

/// <summary>
/// Организации и их availableServices (суперадмин — роль <c>superadmin</c>, fail-closed): <c>GET /api/organizations</c>,
/// <c>POST /api/organizations</c>, <c>PUT /api/organizations/{alias}</c>. Политика <c>SuperAdmin</c>; коллизия alias'ов,
/// формат имён сервисов — в <c>PortalAdminService</c> (400). Формы <c>/Organizations</c> используют те же методы сервиса.
/// </summary>
public static class OrganizationsEndpoints
{
    public static IEndpointConventionBuilder MapOrganizationsEndpoints(this IEndpointRouteBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("/organizations", async (ClaimsPrincipal user, PortalAdminService svc, CancellationToken ct) =>
                Results.Ok(await svc.ListOrganizationsAsync(user, ct)))
            .WithSummary("[суперадмин] Список организаций с availableServices")
            .RequireAuthorization("SuperAdmin");

        api.MapPost("/organizations", async (ClaimsPrincipal user, PortalAdminService svc,
                CreateOrgRequest req, CancellationToken ct) =>
            {
                var org = await svc.CreateOrganizationAsync(user, req.Alias, req.Name, req.Services, ct);
                return Results.Created($"/api/organizations/{org.Alias}", org);
            })
            .WithSummary("[суперадмин] Создать организацию (availableServices — имена-идентификаторы: известные Keycloak или новые)")
            .RequireAuthorization("SuperAdmin");

        return api.MapPut("/organizations/{alias}", async (ClaimsPrincipal user, PortalAdminService svc,
                string alias, UpdateOrgRequest req, CancellationToken ct) =>
                Results.Ok(await svc.UpdateOrganizationAsync(user, alias, req.Name, req.Services, ct)))
            .WithSummary("[суперадмин] Изменить availableServices организации")
            .RequireAuthorization("SuperAdmin");
    }
}

/// <summary>Создание организации (тело <c>POST /api/organizations</c>, суперадмин).</summary>
public sealed record CreateOrgRequest(string Alias, string Name, IReadOnlyList<string> Services);

/// <summary>Обновление организации (тело <c>PUT /api/organizations/{alias}</c>, суперадмин).</summary>
public sealed record UpdateOrgRequest(string? Name, IReadOnlyList<string> Services);
