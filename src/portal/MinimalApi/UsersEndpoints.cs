using System.Security.Claims;
using Portal.Models;
using Portal.Services;

namespace Portal.MinimalApi;

/// <summary>
/// Пользователи своей организации: <c>GET /api/users</c>, <c>GET/PUT/DELETE /api/users/{id}</c>,
/// <c>POST /api/users</c>, <c>POST /api/users/{id}/password</c>. Политика <c>OrgAdmin</c> (роль admin + клейм
/// organization); org-изоляция и валидации — <c>PortalAdminService</c> (чужая организация → 403).
/// Запросы создания/обновления — <c>CreateUserRequest</c>/<c>UpdateUserRequest</c> (общие с UI, см. Models/PortalModels.cs).
/// </summary>
public static class UsersEndpoints
{
    public static IEndpointConventionBuilder MapUsersEndpoints(this IEndpointRouteBuilder api)
    {
        ArgumentNullException.ThrowIfNull(api);

        api.MapGet("/users", async (ClaimsPrincipal user, PortalAdminService svc,
                string? search, int? first, int? max, CancellationToken ct) =>
            Results.Ok(await svc.ListUsersAsync(user, search, first ?? 0, max ?? 100, ct)))
        .WithSummary("Пользователи СВОЕЙ организации")
        .RequireAuthorization("OrgAdmin");

        api.MapGet("/users/{id}", async (ClaimsPrincipal user, PortalAdminService svc,
                string id, CancellationToken ct) => Results.Ok(await svc.GetUserAsync(user, id, ct)))
        .WithSummary("Пользователь своей организации (+роли/группы); чужая организация → 403")
        .RequireAuthorization("OrgAdmin");

        api.MapPost("/users", async (ClaimsPrincipal user, PortalAdminService svc,
                CreateUserRequest req, CancellationToken ct) =>
            {
                var id = await svc.CreateUserAsync(user, req, ct);
                return Results.Created($"/api/users/{id}", new { id });
            })
        .WithSummary("Создать пользователя в своей организации (email, роль, группы, services ⊆ availableServices)")
        .RequireAuthorization("OrgAdmin");

        api.MapPut("/users/{id}", async (ClaimsPrincipal user, PortalAdminService svc,
                string id, UpdateUserRequest req, CancellationToken ct) =>
            {
                await svc.UpdateUserAsync(user, id, req, ct);
                return Results.NoContent();
            })
        .WithSummary("Обновить пользователя своей организации (имя, роль, группы, services)")
        .RequireAuthorization("OrgAdmin");

        api.MapDelete("/users/{id}", async (ClaimsPrincipal user, PortalAdminService svc,
                string id, CancellationToken ct) =>
            {
                await svc.DeleteUserAsync(user, id, ct);
                return Results.NoContent();
            })
        .WithSummary("Удалить пользователя своей организации")
        .RequireAuthorization("OrgAdmin");

        return api.MapPost("/users/{id}/password", async (ClaimsPrincipal user, PortalAdminService svc,
                string id, PasswordRequest req, CancellationToken ct) =>
            {
                await svc.SetPasswordAsync(user, id, req.Password, req.Temporary, ct);
                return Results.NoContent();
            })
        .WithSummary("Смена/сброс пароля; temporary=true → одноразовый пароль + UPDATE_PASSWORD при входе")
        .RequireAuthorization("OrgAdmin");
    }
}

/// <summary>Смена/сброс пароля (тело <c>POST /api/users/{id}/password</c>).</summary>
public sealed record PasswordRequest(string Password, bool Temporary);
