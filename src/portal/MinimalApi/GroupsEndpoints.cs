using System.Security.Claims;
using Portal.Models;
using Portal.Services;

namespace Portal.MinimalApi;

/// <summary>
/// Группы своей организации: <c>GET /api/groups</c>, <c>POST /api/groups</c>, <c>DELETE /api/groups/{id}</c>.
/// Политика <c>OrgAdmin</c>; префикс <c>&lt;org&gt;-</c> и правило имени (<see cref="GroupName"/>) — в <c>PortalAdminService</c>.
/// </summary>
public static class GroupsEndpoints
{
    public static IEndpointConventionBuilder MapGroupsEndpoints(this IEndpointRouteBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("/groups", async (ClaimsPrincipal user, PortalAdminService svc, CancellationToken ct) =>
                Results.Ok(await svc.ListGroupsAsync(user, ct)))
            .WithSummary("Группы СВОЕЙ организации (префикс <org>-)")
            .RequireAuthorization("OrgAdmin");

        api.MapPost("/groups", async (ClaimsPrincipal user, PortalAdminService svc,
                GroupRequest req, CancellationToken ct) =>
            {
                var group = await svc.CreateGroupAsync(user, req.Name, ct);
                return Results.Created($"/api/groups/{group.Id}", group);
            })
            .WithSummary("Создать группу своей организации (префикс добавляется автоматически)")
            .RequireAuthorization("OrgAdmin");

        return api.MapDelete("/groups/{id}", async (ClaimsPrincipal user, PortalAdminService svc,
                string id, CancellationToken ct) =>
            {
                await svc.DeleteGroupAsync(user, id, ct);
                return Results.NoContent();
            })
            .WithSummary("Удалить группу своей организации")
            .RequireAuthorization("OrgAdmin");
    }
}

/// <summary>Создание группы (тело <c>POST /api/groups</c>; имя без префикса организации).</summary>
public sealed record GroupRequest(string Name);
