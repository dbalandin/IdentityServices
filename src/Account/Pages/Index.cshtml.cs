using System.ComponentModel.DataAnnotations;
using System.Net;
using Account.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace Account.Pages;

[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class IndexModel(AccountClient accounts) : PageModel
{
    public AccountProfile Profile { get; private set; } = null!;
    [BindProperty, Required(ErrorMessage = "Введите имя."), StringLength(255)] public string? FirstName { get; set; }
    [BindProperty, Required(ErrorMessage = "Введите фамилию."), StringLength(255)] public string? LastName { get; set; }
    [BindProperty, StringLength(255)] public string? MiddleName { get; set; }
    [BindProperty, StringLength(64), Phone(ErrorMessage = "Проверьте номер телефона.")] public string? Phone { get; set; }

    private string token = "";
    private async Task LoadAsync()
    {
        token = await HttpContext.GetTokenAsync("access_token") ?? throw new InvalidOperationException("Сессия без access token.");
        Profile = await accounts.ReadAsync(token, HttpContext.RequestAborted);
    }

    public async Task OnGetAsync()
    {
        await LoadAsync();
        FirstName = Profile.FirstName;
        LastName = Profile.LastName;
        MiddleName = Profile.Attribute("middleName");
        Phone = Profile.Attribute("phoneNumber");
    }

    public async Task<IActionResult> OnPostProfileAsync()
    {
        await LoadAsync();
        if (Profile.HasPhone && string.IsNullOrWhiteSpace(Phone))
            ModelState.AddModelError(nameof(Phone), "Введите номер телефона.");
        if (!Profile.HasPhone && Phone is not null)
            return BadRequest();
        if (!ModelState.IsValid) return Page();

        Profile.FirstName = FirstName!.Trim();
        Profile.LastName = LastName!.Trim();
        if (string.IsNullOrWhiteSpace(MiddleName)) Profile.Attributes.Remove("middleName");
        else Profile.Attributes["middleName"] = [MiddleName.Trim()];
        if (Profile.HasPhone) Profile.Attributes["phoneNumber"] = [Phone!.Trim()];

        try
        {
            await accounts.SaveAsync(token, Profile, HttpContext.RequestAborted);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict)
        {
            ModelState.AddModelError("", "Keycloak отклонил изменения. Проверьте поля профиля.");
            return Page();
        }
        TempData["Saved"] = true;
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostPasswordAsync()
    {
        await LoadAsync();
        return Profile.PasswordLocked ? Forbid() : StartAction("UPDATE_PASSWORD");
    }

    public async Task<IActionResult> OnPostVerifyEmailAsync()
    {
        await LoadAsync();
        return Profile.EmailVerified || string.IsNullOrWhiteSpace(Profile.Email) ? RedirectToPage() : StartAction("VERIFY_EMAIL");
    }

    public IActionResult OnPostEmail() => StartAction("UPDATE_EMAIL");

    private ChallengeResult StartAction(string action)
    {
        var properties = new AuthenticationProperties { RedirectUri = Url.Page("/Index") };
        properties.SetString("account-action", action);
        return Challenge(properties, OpenIdConnectDefaults.AuthenticationScheme);
    }
}
