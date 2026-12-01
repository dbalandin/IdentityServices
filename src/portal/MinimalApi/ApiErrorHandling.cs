using System.Text.Json;
using Portal.KeycloakAdmin;
using Portal.Models;

namespace Portal.MinimalApi;

/// <summary>
/// Ошибки API → HTTP (Program.cs: <c>app.UseApiErrorHandling()</c> до статических файлов и endpoint routing):
/// <list type="bullet">
/// <item><see cref="PortalForbiddenException"/> → 403 (нарушение org-изоляции);</item>
/// <item><see cref="PortalNotFoundException"/> → 404;</item>
/// <item><see cref="PortalValidationException"/> → 400 (+ <c>details[]</c>);</item>
/// <item><see cref="KeycloakAdminException"/> → 502 <c>identity backend error</c> + ERROR в логе (внутренние детали — только в лог).</item>
/// </list>
/// Тело ответа — ProblemDetails-подобный JSON <c>{error, details[]}</c> (<see cref="ApiErrorExtensions.WriteApiError"/>).
/// </summary>
public static class ApiErrorHandling
{
    public static IApplicationBuilder UseApiErrorHandling(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        return app.Use(async (ctx, next) =>
        {
            try
            {
                await next(ctx);
            }
            catch (PortalForbiddenException ex) { await ApiErrorExtensions.WriteApiError(ctx, 403, ex.Message); }
            catch (PortalNotFoundException ex) { await ApiErrorExtensions.WriteApiError(ctx, 404, ex.Message); }
            catch (PortalValidationException ex) { await ApiErrorExtensions.WriteApiError(ctx, 400, ex.Message, ex.Details); }
            catch (KeycloakAdminException ex)
            {
                // категория лога — как прежде (Program): правила nlog.config по именам не различают, но лог не меняем
                ctx.RequestServices.GetRequiredService<ILogger<Program>>()
                    .LogError(ex, "Keycloak Admin REST недоступен/ошибка");
                await ApiErrorExtensions.WriteApiError(ctx, 502, "identity backend error");
            }
        });
    }
}

/// <summary>Запись ошибки API в ответ (JSON {error, details[]}); если ответ уже начат — ничего не делает.</summary>
internal static class ApiErrorExtensions
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task WriteApiError(HttpContext ctx, int status, string message,
        IReadOnlyList<string>? details = null)
    {
        if (ctx.Response.HasStarted) return;
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json";
        await ctx.Response.WriteAsync(JsonSerializer.Serialize(new
        {
            error = message,
            details = details ?? [],
        }, Json));
    }
}
