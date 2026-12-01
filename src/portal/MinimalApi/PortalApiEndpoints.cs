namespace Portal.MinimalApi;

/// <summary>
/// API портала <c>/api/*</c> (task-07) — единая точка регистрации маршрутов: <c>Program.cs</c> только вызывает
/// <see cref="MapPortalApi"/>, сами маршруты разложены по ресурсам (классы в этой папке):
/// <list type="bullet">
/// <item><see cref="MeEndpoints"/> — <c>GET /api/me</c>;</item>
/// <item><see cref="CatalogEndpoints"/> — <c>GET /api/catalog</c> (роли + реестр сервисов), <c>GET /api/services</c> (availableServices своей организации);</item>
/// <item><see cref="UsersEndpoints"/> — <c>/api/users[/{id}]</c>, <c>POST /api/users/{id}/password</c>;</item>
/// <item><see cref="GroupsEndpoints"/> — <c>/api/groups[/{id}]</c>;</item>
/// <item><see cref="OrganizationsEndpoints"/> — <c>/api/organizations[/{alias}]</c> (суперадмин).</item>
/// </list>
/// Аутентификация — Bearer-JWT (библиотека IdentityService, <c>Identity:Audience=portal</c>), авторизация — политики
/// <c>OrgAdmin</c>/<c>SuperAdmin</c>/<c>OrgAdminOrSuperAdmin</c> (Program.cs); инварианты и org-изоляция — только
/// <c>PortalAdminService</c>, обработчики лишь адаптируют HTTP. Ошибки <c>Portal*Exception</c> → 400/403/404, сбой
/// Admin REST → 502 — <see cref="ApiErrorHandling.UseApiErrorHandling(Microsoft.AspNetCore.Builder.IApplicationBuilder)"/>.
/// </summary>
public static class PortalApiEndpoints
{
    /// <summary>Префикс всех API-маршрутов (совпадает с <c>Identity:ApiPathPrefixes</c> библиотеки — JWT вместо cookie).</summary>
    public const string Prefix = "/api";

    /// <summary>Регистрирует все маршруты <c>/api/*</c> (группа <see cref="Prefix"/>); возвращает группу для дополнительных метаданных.</summary>
    public static RouteGroupBuilder MapPortalApi(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var api = endpoints.MapGroup(Prefix);
        api.MapMeEndpoints();
        api.MapCatalogEndpoints();
        api.MapUsersEndpoints();
        api.MapGroupsEndpoints();
        api.MapOrganizationsEndpoints();
        return api;
    }
}
