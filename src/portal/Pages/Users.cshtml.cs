using IdentityService;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Portal.Models;
using Portal.Services;

namespace Portal.Pages;

[Authorize(Policy = "OrgAdmin")]
public class UsersModel : PageModel
{
    private readonly PortalAdminService _svc;
    private readonly ILogger<UsersModel> _logger;

    public UsersModel(PortalAdminService svc, ILogger<UsersModel> logger)
    {
        _svc = svc;
        _logger = logger;
    }

    public IReadOnlyList<PortalUserView> Users { get; private set; } = [];
    public IReadOnlyList<PortalGroupView> Groups { get; private set; } = [];

    /// <summary>
    /// availableServices организации — из атрибута организации в Keycloak (task-12): имя — значение атрибута,
    /// надпись — title из Data/services.yml (нет записи — само имя). Чекбоксы «Сервисы» формы создания.
    /// </summary>
    public IReadOnlyList<PortalServiceView> OrgServices { get; private set; } = [];

    /// <summary>Не удалось прочитать availableServices из Keycloak — форма создания показывает пустой список сервисов (с пояснением).</summary>
    public string? OrgServicesLoadError { get; private set; }

    public string? Organization => User.Organization();

    [BindProperty] public string Email { get; set; } = "";
    [BindProperty] public string? FirstName { get; set; }
    [BindProperty] public string? LastName { get; set; }
    [BindProperty] public string Role { get; set; } = "user";
    [BindProperty] public string[] SelectedGroups { get; set; } = [];
    [BindProperty] public string[] SelectedServices { get; set; } = [];
    [BindProperty] public string? Password { get; set; }

    /// <summary>«Изменить при входе» (по умолчанию): пароль временный — при первом входе Keycloak потребует сменить его (UPDATE_PASSWORD).</summary>
    [BindProperty] public bool ChangeAtNextLogin { get; set; } = true;

    /// <summary>
    /// «Запретить смену пароля» (по умолчанию нет): сохраняется в атрибуте пользователя <c>passwordChangeDisabled</c>.
    /// Сам Keycloak 26 смену пароля отдельному пользователю не запрещает. Вместе с «Изменить при входе» не выбирается
    /// (в UI второй чекбокс блокируется, сервер проверяет то же самое).
    /// </summary>
    [BindProperty] public bool PasswordChangeDisabled { get; set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        try
        {
            Users = await _svc.ListUsersAsync(User, ct: ct);
            Groups = await _svc.ListGroupsAsync(User, ct);
            OrgServices = await GetOrgServicesAsync(ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "список пользователей");
            TempData["Err"] = "не удалось загрузить список: " + ex.Message;
        }
    }

    public async Task<IActionResult> OnPostCreateAsync(CancellationToken ct)
    {
        try
        {
            var req = new CreateUserRequest(
                Email, FirstName, LastName, Role,
                SelectedGroups, SelectedServices, Password, ChangeAtNextLogin, PasswordChangeDisabled);
            var id = await _svc.CreateUserAsync(User, req, ct);
            TempData["Ok"] = CreatedMessage(id, req);
        }
        catch (PortalValidationException ex)
        {
            var details = ex.Details.Count > 0 ? "\n" + string.Join("\n", ex.Details) : "";
            TempData["Err"] = ex.Message + details;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "создание пользователя");
            TempData["Err"] = "не удалось создать: " + ex.Message;
        }
        return RedirectToPage();
    }

    /// <summary>
    /// Зелёная плашка после создания: что назначено (в т.ч. личная группа <c>&lt;org&gt;-&lt;username&gt;_&lt;domain&gt;</c> — она у каждого
    /// нового пользователя) и что делать дальше (пароль не задан — задать на странице пользователя).
    /// </summary>
    private string CreatedMessage(string id, CreateUserRequest req)
    {
        var role = string.IsNullOrWhiteSpace(req.Role) ? "user" : req.Role.Trim();
        var email = (req.Email ?? "").Trim().ToLowerInvariant();
        var groups = new List<string> { PortalAdminService.PersonalGroupName(Organization ?? "", email) + " (личная)" };
        groups.AddRange(req.Groups);
        var text = $"Пользователь {email} создан (id {id}). " +
                   $"Роль: {role}; группы: {string.Join(", ", groups)}; сервисы: {OrDash(req.Services)}.";
        if (req.Password is not { Length: > 0 })
            return text + " Пароль не задан — задайте его на странице пользователя (кнопка «редактировать»).";
        if (req.TemporaryPassword)
            return text + " Установлен временный пароль — при первом входе пользователь сменит его сам.";
        return text + " Пароль установлен."
            + (req.PasswordChangeDisabled
                ? " Признак «запретить смену пароля» сохранён (сам Keycloak смену пароля не запрещает)."
                : "");
    }

    private static string OrDash(IReadOnlyList<string> items)
        => items.Count == 0 ? "—" : string.Join(", ", items);

    /// <summary>Название сервиса для таблицы: title из Data/services.yml, нет записи — само имя.</summary>
    public string ServiceTitle(string name) => _svc.ServiceTitle(name);

    private async Task<IReadOnlyList<PortalServiceView>> GetOrgServicesAsync(CancellationToken ct)
    {
        try
        {
            OrgServicesLoadError = null;
            return await _svc.ListOrgAvailableServicesAsync(User, ct);
        }
        catch (Exception ex)
        {
            // чекбоксы сервисов берутся из Keycloak (мастер-данные): без них создание возможно, но сервисы не назначить
            _logger.LogError(ex, "availableServices организации");
            OrgServicesLoadError = "не удалось прочитать availableServices организации из Keycloak: " + ex.Message;
            return [];
        }
    }
}
