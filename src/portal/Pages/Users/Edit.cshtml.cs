using System.Security.Claims;
using IdentityService;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Portal.Models;
using Portal.Services;

namespace Portal.Pages.Users;

/// <summary>
/// Страница пользователя <c>/Users/{id}</c> (кнопка «редактировать» в списке /Users): просмотр и изменение
/// настроек пользователя СВОЕЙ организации — имя/фамилия, активность, роль, группы, сервисы (назначения
/// заменяются целиком), а также смена/сброс пароля. Инварианты — в PortalAdminService (тот же код, что и у API
/// PUT /api/users/{id}): чужая организация → 403, services ⊆ availableServices → 400, роли фиксированы.
/// Username/email не меняется: по контракту jwt-claims.md §3 это login = email.
/// </summary>
[Authorize(Policy = "OrgAdmin")]
public class EditModel : PageModel
{
    private readonly PortalAdminService _svc;
    private readonly ILogger<EditModel> _logger;

    public EditModel(PortalAdminService svc, ILogger<EditModel> logger)
    {
        _svc = svc;
        _logger = logger;
    }

    public string Id { get; private set; } = "";
    public string Organization => User.Organization() ?? "";

    /// <summary>Учётная запись (username = email) — только для отображения.</summary>
    public string? Username { get; private set; }

    /// <summary>Realm-роли пользователя как есть (в т.ч. технические) — только для отображения.</summary>
    public IReadOnlyList<string> Roles { get; private set; } = [];

    /// <summary>
    /// Строка чекбокса сервиса: имя (значение атрибута availableServices, им назначается пользователь), надпись
    /// (title из Data/services.yml, нет записи — имя) и входит ли сервис в availableServices организации
    /// (иначе чекбокс disabled — при сохранении сервис будет снят).
    /// </summary>
    public sealed record ServiceOption(string Name, string Title, bool Available);

    /// <summary>Группы организации администратора (префикс <c>{org}-</c>), доступные для назначения.</summary>
    public IReadOnlyList<PortalGroupView> Groups { get; private set; } = [];

    /// <summary>availableServices организации из Keycloak (имя + надпись, task-12); сервисы вне этого набора в форме отключены (инвариант 3).</summary>
    public IReadOnlyList<PortalServiceView> OrgServices { get; private set; } = [];

    /// <summary>Чекбоксы сервисов: availableServices организации (в порядке атрибута) + назначенные пользователю сервисы вне этого набора (чтобы было видно, что они будут сняты); отмечены назначенные пользователю.</summary>
    public IReadOnlyList<ServiceOption> ServiceOptions { get; private set; } = [];

    /// <summary>Ошибка загрузки/сохранения (вне организации, не найден, Keycloak недоступен) — форма скрыта.</summary>
    public string? LoadError { get; private set; }

    /// <summary>Админ правит собственную учётную запись: снятие роли admin или деактивация закроет ему доступ к порталу.</summary>
    public bool IsSelf { get; private set; }

    [BindProperty] public string? FirstName { get; set; }
    [BindProperty] public string? LastName { get; set; }
    [BindProperty] public bool Enabled { get; set; } = true;
    [BindProperty] public string Role { get; set; } = "user";
    [BindProperty] public string[] SelectedGroups { get; set; } = [];
    [BindProperty] public string[] SelectedServices { get; set; } = [];

    [BindProperty] public string? NewPassword { get; set; }
    [BindProperty] public bool TemporaryPassword { get; set; } = true;

    public async Task<IActionResult> OnGetAsync(string? id, CancellationToken ct)
    {
        if (!TrySetId(id)) return NotFound();
        try
        {
            var user = await _svc.GetUserAsync(User, Id, ct);
            Username = user.Username;
            Roles = user.Roles ?? [];
            FirstName = user.FirstName;
            LastName = user.LastName;
            Enabled = user.Enabled;
            Role = PrimaryRole(Roles);
            SelectedGroups = (user.Groups ?? []).ToArray();
            SelectedServices = user.Services.ToArray();
            await LoadLookupsAsync(user.Services, ct);
            IsSelf = IsCurrentUser(Id);
        }
        catch (Exception ex)
        {
            ShowError(ex, "загрузить пользователя");
        }
        return Page();
    }

    /// <summary>«Сохранить»: профиль + роль + группы + сервисы одним запросом; ошибки валидации — в форме, введённые значения сохраняются.</summary>
    public async Task<IActionResult> OnPostSaveAsync(string? id, CancellationToken ct)
    {
        if (!TrySetId(id)) return NotFound();
        if (!ModelState.IsValid)
        {
            await ReloadForRedisplayAsync(ct);
            return Page();
        }
        try
        {
            var req = new UpdateUserRequest(FirstName, LastName, Enabled, Role, SelectedGroups, SelectedServices);
            await _svc.UpdateUserAsync(User, Id, req, ct);
            TempData["Ok"] = "Изменения пользователя сохранены (имя, активность, роль, группы, сервисы).";
            return RedirectToPage(new { id = Id });
        }
        catch (PortalValidationException ex)
        {
            foreach (var d in ex.Details) ModelState.AddModelError(string.Empty, d);
            if (ex.Details.Count == 0) ModelState.AddModelError(string.Empty, ex.Message);
        }
        catch (Exception ex)
        {
            ShowError(ex, "сохранить пользователя");
        }

        // поле с ошибкой остаётся заполненным; заголовок и справочники (группы/сервисы организации) — заново
        if (LoadError is null) await ReloadForRedisplayAsync(ct);
        return Page();
    }

    /// <summary>«Установить пароль»: отдельная форма; temporary=true → required action UPDATE_PASSWORD (PRD FR 6).</summary>
    public async Task<IActionResult> OnPostPasswordAsync(string? id, CancellationToken ct)
    {
        if (!TrySetId(id)) return NotFound();
        try
        {
            await _svc.SetPasswordAsync(User, Id, NewPassword ?? "", TemporaryPassword, ct);
            TempData["Ok"] = TemporaryPassword
                ? "Временный пароль установлен — при первом входе пользователь должен будет сменить его."
                : "Пароль пользователя установлен.";
        }
        catch (PortalValidationException ex)
        {
            var details = ex.Details.Count > 0 ? "\n" + string.Join("\n", ex.Details) : "";
            TempData["Err"] = ex.Message + details;
        }
        catch (Exception ex) when (ex is PortalForbiddenException or PortalNotFoundException)
        {
            TempData["Err"] = ex.Message;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "установка пароля пользователя {UserId}", Id);
            TempData["Err"] = "не удалось установить пароль: " + ex.Message;
        }
        return RedirectToPage(new { id = Id });
    }

    // ── приватное ──────────────────────────────────────────────────────────────

    private bool TrySetId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return false;
        Id = id;
        return true;
    }

    /// <summary>Справочники формы: группы и availableServices организации (Keycloak) + чекбоксы сервисов по назначенным пользователю.</summary>
    private async Task LoadLookupsAsync(IReadOnlyList<string> userServices, CancellationToken ct)
    {
        Groups = await _svc.ListGroupsAsync(User, ct);
        OrgServices = await _svc.ListOrgAvailableServicesAsync(User, ct);
        ServiceOptions = ServiceOptionsFor(OrgServices, userServices);
    }

    private async Task ReloadForRedisplayAsync(CancellationToken ct)
    {
        try
        {
            var user = await _svc.GetUserAsync(User, Id, ct);
            Username = user.Username;
            Roles = user.Roles ?? [];
            await LoadLookupsAsync(user.Services, ct);
        }
        catch (Exception ex)
        {
            ShowError(ex, "загрузить пользователя");
        }
    }

    /// <summary>Ошибки доступа к пользователю — в баннер с кодом 403/404 (как у API); прочее — в лог и баннер.</summary>
    private void ShowError(Exception ex, string action)
    {
        switch (ex)
        {
            case PortalForbiddenException e:
                LoadError = e.Message;
                Response.StatusCode = StatusCodes.Status403Forbidden;
                break;
            case PortalNotFoundException e:
                LoadError = e.Message;
                Response.StatusCode = StatusCodes.Status404NotFound;
                break;
            default:
                _logger.LogError(ex, "не удалось {Action} {UserId}", action, Id);
                LoadError = $"не удалось {action}: " + ex.Message;
                break;
        }
    }

    private bool IsCurrentUser(string userId)
        => User.FindFirstValue("sub") == userId || User.FindFirstValue(ClaimTypes.NameIdentifier) == userId;

    /// <summary>availableServices организации (available=true) + назначенные пользователю сервисы вне набора (available=false, без дублей).</summary>
    private IReadOnlyList<ServiceOption> ServiceOptionsFor(IReadOnlyList<PortalServiceView> orgServices,
        IReadOnlyList<string> userServices)
    {
        var options = orgServices.Select(s => new ServiceOption(s.Name, s.Title, Available: true)).ToList();
        foreach (var s in userServices.Where(s => orgServices.All(o => o.Name != s)))
            options.Add(new ServiceOption(s, _svc.ServiceTitle(s), Available: false));
        return options;
    }

    /// <summary>Прикладная роль для формы: admin → auditor → user (технические роли realm не учитываются; при сохранении роли заменяются на user + выбранную).</summary>
    private static string PrimaryRole(IReadOnlyList<string> roles)
        => roles.Contains("admin") ? "admin" : roles.Contains("auditor") ? "auditor" : "user";
}
