using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Account.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Xunit;

namespace Account.Tests;

public sealed class SelfServiceTests : IDisposable
{
    private readonly string? previousSecret = Environment.GetEnvironmentVariable("ACCOUNT_CLIENT_SECRET");
    private readonly AccountApi api = new();
    private readonly WebApplicationFactory<Program> factory;
    private readonly HttpClient browser;

    public SelfServiceTests()
    {
        Environment.SetEnvironmentVariable("ACCOUNT_CLIENT_SECRET", "test-only");
        factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.UseSetting("OTechService:PersistentKey", Path.GetTempPath() + "/rulink-account-tests-keys");
            host.ConfigureServices(services =>
            {
                services.AddHttpClient<AccountClient>().ConfigurePrimaryHttpMessageHandler(() => api);
                services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, o =>
                    o.ConfigurationManager = new Microsoft.IdentityModel.Protocols.StaticConfigurationManager<OpenIdConnectConfiguration>(
                        new OpenIdConnectConfiguration { AuthorizationEndpoint = "https://idp.test/authorize" }));
            });
        });
        browser = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
    }

    private void SignIn(string? services = null)
    {
        var scheme = CookieAuthenticationDefaults.AuthenticationScheme;
        var options = factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get(scheme);
        List<Claim> claims = [new("sub", "current-user"), new("groups", "team-one"), new("realm_access", """{"roles":["auditor"]}""")];
        if (services is not null) claims.Add(new Claim("services", services));
        var properties = new AuthenticationProperties();
        properties.StoreTokens([new AuthenticationToken { Name = "access_token", Value = "user-access" }]);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, scheme)), properties, scheme);
        browser.DefaultRequestHeaders.Add("Cookie", options.Cookie.Name + "=" + options.TicketDataFormat.Protect(ticket));
    }

    private async Task<HttpResponseMessage> Submit(string handler, Dictionary<string, string>? fields = null)
    {
        var html = await browser.GetStringAsync("/");
        fields ??= [];
        fields["__RequestVerificationToken"] = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        return await browser.PostAsync("/?handler=" + handler, new FormUrlEncodedContent(fields));
    }

    [Fact]
    public async Task AnonymousUserIsChallenged()
    {
        using var response = await browser.GetAsync("/");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("idp.test", response.Headers.Location?.Host);
    }

    [Fact]
    public async Task ProfilePreservesOtherAttributesAndShowsMembership()
    {
        SignIn("cadastralservice custom-service");
        var html = await browser.GetStringAsync("/");
        Assert.DoesNotContain("data-valmsg-summary", html);
        Assert.Contains("<li>cadastralservice</li>", html);
        Assert.Contains("<li>custom-service</li>", html);
        Assert.DoesNotContain("<li>cryptoservice</li>", html);
        Assert.Contains("team-one", html);
        Assert.Contains("auditor", html);
        Assert.Contains("name=\"Phone\"", html);
        Assert.DoesNotContain("name=\"MiddleName\"", html);
        Assert.Contains("handler=VerifyEmail", html);
        using var saved = await Submit("Profile", new() { ["FirstName"] = "One", ["LastName"] = "Two", ["MiddleName"] = "Three", ["Phone"] = "+15551234567", ["sub"] = "other" });
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var profile = api.Saved!;
        Assert.Equal("One", profile.FirstName);
        Assert.Equal("Two", profile.LastName);
        Assert.Equal("Existing", profile.Attribute("middleName"));
        Assert.Equal("+15551234567", profile.Attribute("phoneNumber"));
        Assert.Equal("original", profile.Attribute("other"));
    }

    [Fact]
    public async Task EnforcesPhonePasswordEmailAndCsrfConstraints()
    {
        SignIn();
        api.Restricted = true;
        var html = await browser.GetStringAsync("/");
        Assert.Contains("Нет назначенных сервисов.", WebUtility.HtmlDecode(html));
        Assert.DoesNotContain("name=\"Phone\"", html);
        Assert.DoesNotContain("handler=Password", html);
        Assert.DoesNotContain("handler=VerifyEmail", html);
        using var phone = await Submit("Profile", new() { ["FirstName"] = "A", ["LastName"] = "B", ["Phone"] = "123456" });
        Assert.Equal(HttpStatusCode.BadRequest, phone.StatusCode);
        Assert.Null(api.Saved);
        using var password = await Submit("Password");
        Assert.Equal(HttpStatusCode.Forbidden, password.StatusCode);
        using var verify = await Submit("VerifyEmail");
        Assert.Equal("/", verify.Headers.Location?.OriginalString);
        using var noCsrf = await browser.PostAsync("/?handler=Email", new FormUrlEncodedContent([]));
        Assert.Equal(HttpStatusCode.BadRequest, noCsrf.StatusCode);
    }

    [Theory]
    [InlineData("Password", "UPDATE_PASSWORD")]
    [InlineData("Email", "UPDATE_EMAIL")]
    [InlineData("VerifyEmail", "VERIFY_EMAIL")]
    public async Task StartsRequestedKeycloakAction(string handler, string action)
    {
        SignIn();
        using var response = await Submit(handler);
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("kc_action=" + action, response.Headers.Location?.Query);
        Assert.Contains("code_challenge=", response.Headers.Location?.Query);
    }

    public void Dispose()
    {
        browser.Dispose();
        factory.Dispose();
        Environment.SetEnvironmentVariable("ACCOUNT_CLIENT_SECRET", previousSecret);
    }

    private sealed class AccountApi : HttpMessageHandler
    {
        public bool Restricted { get; set; }
        public AccountProfile? Saved { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            Assert.EndsWith("/realms/rulink/account/", request.RequestUri!.AbsolutePath);
            Assert.Equal("Bearer user-access", request.Headers.Authorization?.ToString());
            if (request.Method == HttpMethod.Post)
            {
                Saved = await request.Content!.ReadFromJsonAsync<AccountProfile>(cancellation);
                return new(HttpStatusCode.NoContent);
            }
            var attributes = new Dictionary<string, string[]> { ["other"] = ["original"], ["middleName"] = ["Existing"] };
            if (Restricted) attributes["passwordChangeDisabled"] = ["true"];
            else attributes["phoneNumber"] = ["+15550000000"];
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { firstName = "A", lastName = "B", email = "test@example.invalid", emailVerified = Restricted, attributes }) };
        }
    }
}
