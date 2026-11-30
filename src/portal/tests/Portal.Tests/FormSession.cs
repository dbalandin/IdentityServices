using System.Net;
using System.Text.RegularExpressions;
using Xunit;

namespace Portal.Tests;

/// <summary>
/// «Сквозной браузер» для UI-тестов Razor Pages: cookie-сессия (настоящий OIDC-вход через мок IdP —
/// <see cref="SignInAsync"/>), antiforgery-cookie и поле <c>__RequestVerificationToken</c> от последнего GET,
/// TempData-cookie после redirect — то есть ровно то, с чем браузер отправляет формы портала.
/// Cookie передаются явно (<see cref="PortalFactory"/> их не хранит): Set-Cookie ответов подмешиваются
/// к заголовку по имени, удалённые игнорируются.
/// </summary>
internal sealed class FormSession(string cookie, HttpClient client)
{
    private static readonly Regex CsrfToken =
        new(@"name=""__RequestVerificationToken""[^>]*value=""([^""]+)""", RegexOptions.Compiled);

    private static readonly Regex InputTag = new(@"<input\b[^>]*>", RegexOptions.Compiled);

    /// <summary>Тег &lt;input&gt; с заданными name и value (порядок атрибутов не важен) или null — для проверок чекбоксов.</summary>
    public static string? Input(string html, string field, string value)
        => InputTag.Matches(html).Select(m => m.Value)
            .FirstOrDefault(t => t.Contains($@"name=""{field}""") && t.Contains($@"value=""{value}"""));

    private readonly Dictionary<string, string> _cookies = Parse(cookie);

    /// <summary>Код последнего ответа.</summary>
    public HttpStatusCode Status { get; private set; }

    /// <summary>Location последнего ответа (пусто, если не redirect).</summary>
    public string Location { get; private set; } = "";

    private string? Csrf { get; set; }

    private string Cookie => string.Join("; ", _cookies.Values);

    /// <summary>
    /// Настоящий OIDC-вход (authorization code + PKCE через мок-Keycloak) → сессия. <paramref name="sub"/> —
    /// id пользователя в фейке (страница /Users/{id} сверяет его с клеймом sub для предупреждения IsSelf).
    /// </summary>
    public static async Task<FormSession> SignInAsync(PortalFactory factory, string email, string? organization,
        string[] roles, string[] groups, string sub, string path = "/Index")
    {
        var cookie = await factory.SignInWithAuthorizationCodeAsync(
            nonce => (factory.Authority.IssueToken(MockOidcAuthority.IdTokenClaims(email, nonce, sub, groups),
                        audience: MockOidcAuthority.PortalClientId),
                      factory.Authority.IssueToken(TestTokens.Build(email, organization, roles, groups, sub: sub))),
            path: path);
        return new FormSession(cookie, factory.CreateClientNoRedirect());
    }

    public async Task<string> GetAsync(string path)
    {
        using var resp = await client.SendAsync(
            PortalFactory.WithCookie(new HttpRequestMessage(HttpMethod.Get, path), Cookie));
        return await ReadAsync(resp);
    }

    /// <summary>POST формы с antiforgery-токеном от последнего GET (несколько значений одного поля — как у чекбоксов).</summary>
    public Task<string> PostAsync(string path, string handler, params (string Name, string Value)[] fields)
    {
        var form = fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value)).ToList();
        form.Add(new("__RequestVerificationToken", Csrf ?? ""));
        return PostAsync(path, handler, form);
    }

    public Task<string> PostWithoutTokenAsync(string path, string handler, params (string Name, string Value)[] fields)
        => PostAsync(path, handler, fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value)).ToList());

    private async Task<string> PostAsync(string path, string handler, List<KeyValuePair<string, string>> form)
    {
        using var req = PortalFactory.WithCookie(
            new HttpRequestMessage(HttpMethod.Post, $"{path}?handler={handler}")
            {
                Content = new FormUrlEncodedContent(form),
            }, Cookie);
        using var resp = await client.SendAsync(req);
        return await ReadAsync(resp);
    }

    private async Task<string> ReadAsync(HttpResponseMessage resp)
    {
        Status = resp.StatusCode;
        Location = resp.Headers.Location?.ToString() ?? "";
        foreach (var c in PortalFactory.CookieHeader(resp).Split("; ", StringSplitOptions.RemoveEmptyEntries))
        {
            var i = c.IndexOf('=');
            _cookies[c[..i]] = c;
        }
        var html = WebUtility.HtmlDecode(await resp.Content.ReadAsStringAsync());
        var m = CsrfToken.Match(html);
        if (m.Success) Csrf = m.Groups[1].Value;
        return html;
    }

    private static Dictionary<string, string> Parse(string cookieHeader)
        => cookieHeader.Split("; ", StringSplitOptions.RemoveEmptyEntries)
            .ToDictionary(c => c[..c.IndexOf('=')], c => c);
}
