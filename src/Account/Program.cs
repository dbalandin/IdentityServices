using Account.Services;
using IdentityService;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using NLog;
using WebAppServicesExtensions;

var builder = WebApplication.CreateBuilder(args);
builder.AddCustomConfiguration("/opt/resources/appsettings.json");
const string externalLog = "/opt/resources/nlog.config";
builder.Services.AddCustomLogServices(File.Exists(externalLog) ? externalLog : Path.Combine(AppContext.BaseDirectory, "nlog.config"));
builder.Services.AddCustomDataProtection(builder.Configuration);
builder.Services.AddForwardHeaders(builder.Configuration);

var identity = IdentityConfiguration.FromConfiguration(builder.Configuration);
identity.ClientSecret = Environment.GetEnvironmentVariable("IDENTITY__CLIENTSECRET")
    ?? Environment.GetEnvironmentVariable("ACCOUNT_CLIENT_SECRET");
if (string.IsNullOrWhiteSpace(identity.ClientSecret))
    throw new InvalidOperationException("Задайте ACCOUNT_CLIENT_SECRET для клиента личного кабинета.");
identity.Mode = IdentityAuthMode.Cookie;
identity.SaveTokens = true;
builder.Services.AddRulinkIdentityService(identity);
builder.Services.PostConfigure<CookieAuthenticationOptions>(CookieAuthenticationDefaults.AuthenticationScheme, options =>
{
    options.SlidingExpiration = false;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.Cookie.SameSite = SameSiteMode.Lax;
});
builder.Services.PostConfigure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options =>
{
    options.Events.OnRedirectToIdentityProvider = context =>
    {
        if (context.Properties.GetString("account-action") is { } action)
            context.ProtocolMessage.SetParameter("kc_action", action);
        return Task.CompletedTask;
    };
    options.Events.OnTicketReceived = context =>
    {
        var ticket = context.Properties!;
        // Account API принимает пользовательский access token. Сессия завершается вместе с ним.
        var expires = DateTimeOffset.Parse(ticket.GetTokenValue("expires_at")!, System.Globalization.CultureInfo.InvariantCulture);
        var cookieLimit = DateTimeOffset.UtcNow + identity.CookieLifetime;
        ticket.ExpiresUtc = expires < cookieLimit ? expires : cookieLimit;
        ticket.StoreTokens(ticket.GetTokens().Where(t => t.Name == "access_token").ToArray());
        ticket.Items.Remove("account-action");
        return Task.CompletedTask;
    };
    options.Events.OnRemoteFailure = context =>
    {
        context.HandleResponse();
        context.Response.Redirect(context.Request.PathBase + "/Error");
        return Task.CompletedTask;
    };
});
builder.Services.AddHttpClient<AccountClient>(client =>
{
    client.BaseAddress = new Uri(identity.Authority.TrimEnd('/') + "/account/");
    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    client.Timeout = TimeSpan.FromSeconds(15);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
builder.Services.AddRazorPages(options => options.Conventions.AuthorizeFolder("/"));

var app = builder.Build();
LogManager.GetCurrentClassLogger().Info("Личный кабинет запущен");
app.UseForwardedHeaders();
app.UseExceptionHandler("/Error");
app.UseGeneralMiddlewares();
app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.MapRazorPages();
app.MapRulinkAccount();
app.Run();

public partial class Program;
