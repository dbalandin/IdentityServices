using System.Security.Claims;
using IdentityService;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Portal.Models;
using Portal.Services;

namespace Portal.Pages;

/// <summary>
/// Обзорная страница <c>/</c>: кто вошёл, что доступно, справочник ролей и сервисов. Роли — фиксированные константы
/// портала (<see cref="ServiceCatalog"/>), сервисы — только из Keycloak: availableServices своей организации
/// (атрибут организации), у суперадмина — реестр всех известных Keycloak имён; локального списка сервисов нет.
/// </summary>
[Authorize]
public class IndexModel : PageModel
{
    private readonly PortalAdminService _svc;
    private readonly ILogger<IndexModel> _logger;

    public IndexModel(PortalAdminService svc, ILogger<IndexModel> logger)
    {
        _svc = svc;
        _logger = logger;
    }

    public string? Email => User.Identity?.Name;
    public string? Organization => User.Organization();
    public IReadOnlyList<string> Roles => User.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList();
    public IReadOnlyList<string> Groups => User.Groups();
    public bool IsSuperAdmin => PortalAdminService.IsSuperAdmin(User);
    public bool IsOrgAdmin => Organization is not null && User.IsInRole("admin");

    /// <summary>Сервисы из Keycloak с надписями: availableServices своей организации, у суперадмина — реестр всех известных имён.</summary>
    public IReadOnlyList<PortalServiceView> Services { get; private set; } = [];

    /// <summary>Не удалось прочитать сервисы из Keycloak — на странице пояснение вместо списка.</summary>
    public string? ServicesLoadError { get; private set; }

    public string ServicesHeading => IsSuperAdmin
        ? "Сервисы (реестр Keycloak — availableServices всех организаций)"
        : "Сервисы организации (availableServices из Keycloak)";

    public async Task OnGetAsync(CancellationToken ct)
    {
        try
        {
            Services = IsSuperAdmin
                ? await _svc.ListKnownServicesAsync(ct)
                : await _svc.ListOrgAvailableServicesAsync(User, ct);
            ServicesLoadError = null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "сервисы (availableServices) для обзорной страницы");
            ServicesLoadError = "не удалось прочитать сервисы из Keycloak: " + ex.Message;
        }
    }

    /// <summary>Надпись сервиса: title из Data/services.yml, рядом имя в скобках, если отличается.</summary>
    public static string ServiceLabel(PortalServiceView s)
        => s.Title == s.Name ? s.Name : $"{s.Title} ({s.Name})";
}
