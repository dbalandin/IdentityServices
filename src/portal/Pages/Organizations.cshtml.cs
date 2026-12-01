using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Portal.Models;
using Portal.Services;

namespace Portal.Pages;

/// <summary>
/// <c>/Organizations</c> (суперадмин): организации и их availableServices, создание организации, изменение набора
/// сервисов организации. Сервисы — только из Keycloak, локального каталога в портале нет:
///   • таблица — атрибут <c>availableServices</c> каждой организации;
///   • чекбоксы форм — реестр имён, уже известных Keycloak (объединение availableServices организаций,
///     <see cref="PortalAdminService.ListKnownServicesAsync"/>);
///   • новое имя суперадмин вводит в поле «Новые сервисы» (PRD FR 6: scope организации задаёт суперадминистратор).
/// Изменение набора — в два шага без скриптов: выбрать организацию (GET <c>?alias=</c>) → форма с отмеченным
/// текущим набором; набор заменяется целиком, поэтому текущий набор должен быть виден до сохранения.
/// </summary>
[Authorize(Policy = "SuperAdmin")]
public class OrganizationsModel : PageModel
{
    private readonly PortalAdminService _svc;
    private readonly ILogger<OrganizationsModel> _logger;

    public OrganizationsModel(PortalAdminService svc, ILogger<OrganizationsModel> logger)
    {
        _svc = svc;
        _logger = logger;
    }

    public IReadOnlyList<PortalOrgView> Orgs { get; private set; } = [];

    /// <summary>Реестр сервисов, известных Keycloak (имя + надпись), — чекбоксы формы создания.</summary>
    public IReadOnlyList<PortalServiceView> KnownServices { get; private set; } = [];

    /// <summary>Организация, выбранная для изменения (шаг 1: GET <c>?alias=</c>); null — форма изменения скрыта.</summary>
    public PortalOrgView? SelectedOrg { get; private set; }

    /// <summary>Чекбоксы формы изменения: реестр известных имён ∪ текущий набор организации (отмечен).</summary>
    public IReadOnlyList<ServiceOption> UpdateOptions { get; private set; } = [];

    /// <summary>Строка чекбокса сервиса формы изменения.</summary>
    public sealed record ServiceOption(string Name, string Title, bool Checked);

    [BindProperty] public string Alias { get; set; } = "";
    [BindProperty] public string Name { get; set; } = "";
    [BindProperty] public string[] CreateServices { get; set; } = [];
    /// <summary>Новые имена сервисов через запятую/точку с запятой/пробел — добавляются к отмеченным чекбоксам.</summary>
    [BindProperty] public string? CreateNewServices { get; set; }
    [BindProperty] public string UpdateAlias { get; set; } = "";
    [BindProperty] public string[] UpdateServices { get; set; } = [];
    [BindProperty] public string? UpdateNewServices { get; set; }

    public async Task OnGetAsync(string? alias, CancellationToken ct)
    {
        try
        {
            Orgs = await _svc.ListOrganizationsAsync(User, ct);
            KnownServices = await _svc.ListKnownServicesAsync(ct);
            SelectedOrg = Orgs.FirstOrDefault(o => string.Equals(o.Alias, alias, StringComparison.OrdinalIgnoreCase));
            UpdateAlias = SelectedOrg?.Alias ?? "";
            UpdateOptions = SelectedOrg is null ? [] : OptionsFor(SelectedOrg);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "список организаций");
            TempData["Err"] = "не удалось загрузить список: " + ex.Message;
        }
    }

    public async Task<IActionResult> OnPostCreateAsync(CancellationToken ct)
    {
        try
        {
            var services = CreateServices.Concat(SplitNames(CreateNewServices)).ToList();
            var org = await _svc.CreateOrganizationAsync(User, Alias, Name, services, ct);
            TempData["Ok"] = $"Организация {org.Alias} создана (availableServices: {OrDash(org.AvailableServices)}).";
        }
        catch (PortalValidationException ex)
        {
            TempData["Err"] = ex.Message + Details(ex);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "создание организации");
            TempData["Err"] = "не удалось создать: " + ex.Message;
        }
        return RedirectToPage();
    }

    /// <summary>После сохранения организация остаётся выбранной (PRG на <c>?alias=</c>) — видно новый набор.</summary>
    public async Task<IActionResult> OnPostUpdateAsync(CancellationToken ct)
    {
        try
        {
            var services = UpdateServices.Concat(SplitNames(UpdateNewServices)).ToList();
            var org = await _svc.UpdateOrganizationAsync(User, UpdateAlias, null, services, ct);
            TempData["Ok"] = $"Организация {org.Alias}: availableServices обновлены — {OrDash(org.AvailableServices)}.";
            UpdateAlias = org.Alias;
        }
        catch (PortalValidationException ex)
        {
            TempData["Err"] = ex.Message + Details(ex);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "обновление организации {Alias}", UpdateAlias);
            TempData["Err"] = "не удалось обновить: " + ex.Message;
        }
        return string.IsNullOrWhiteSpace(UpdateAlias)
            ? RedirectToPage()
            : RedirectToPage(new { alias = UpdateAlias });
    }

    /// <summary>Надпись сервиса в таблице: title из Data/services.yml, нет записи — само имя.</summary>
    public string ServiceTitle(string name) => _svc.ServiceTitle(name);

    // ── приватное ──────────────────────────────────────────────────────────────

    /// <summary>Реестр известных имён (в порядке реестра) + сервисы организации, которых в реестре нет (например «мусор» в атрибуте — чтобы его было видно и можно было снять).</summary>
    private IReadOnlyList<ServiceOption> OptionsFor(PortalOrgView org)
    {
        var current = org.AvailableServices.ToHashSet(StringComparer.Ordinal);
        var options = KnownServices
            .Select(s => new ServiceOption(s.Name, s.Title, current.Contains(s.Name)))
            .ToList();
        foreach (var s in org.AvailableServices.Where(s => KnownServices.All(k => k.Name != s)))
            options.Add(new ServiceOption(s, _svc.ServiceTitle(s), Checked: true));
        return options;
    }

    private static string Details(PortalValidationException ex)
        => ex.Details.Count > 0 ? "\n" + string.Join("\n", ex.Details) : "";

    private static string OrDash(IReadOnlyList<string> items)
        => items.Count == 0 ? "—" : string.Join(", ", items);

    /// <summary>Поле «Новые сервисы»: имена через запятую, точку с запятой или пробел (переносы строк тоже).</summary>
    private static IEnumerable<string> SplitNames(string? text)
        => (text ?? "").Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
}
