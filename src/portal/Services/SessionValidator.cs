using System.Security.Claims;
using IdentityService;
using Portal.Configuration;
using Portal.KeycloakAdmin;
using Portal.Models;

namespace Portal.Services;

/// <summary>
/// Актуальность cookie-сессии по Keycloak (аудит безопасности 01.12.2026, M4). Сессия портала самодостаточная —
/// principal с клеймами лежит в cookie и живёт <c>Identity:CookieLifetime</c>; без проверки блокировка/удаление
/// пользователя, исключение из организации или снятие роли admin действовали бы только после истечения cookie.
/// Проверка (раз в <see cref="PortalOptions.SessionCheckInterval"/>): пользователь существует и <c>enabled</c>,
/// состоит в организации из клейма <c>organization</c>, прикладные роли (<see cref="ServiceCatalog.SessionRoles"/>) не менялись.
/// Не прошёл — сессия завершается (пользователь входит заново и получает свежие клеймы).
/// Недоступность Admin REST — не причина рвать сессию: предупреждение в лог, сессия сохраняется до следующей проверки.
/// </summary>
public sealed class SessionValidator(KeycloakAdminClient kc, ILogger<SessionValidator> logger)
{
    /// <summary>Ключ в AuthenticationProperties cookie-сессии — время последней успешной проверки (ISO 8601, UTC).</summary>
    public const string LastCheckedKey = "portal.sessionCheckedAt";

    public async Task<bool> IsActiveAsync(ClaimsPrincipal principal, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(principal);

        var sub = principal.FindFirst("sub")?.Value;
        if (string.IsNullOrEmpty(sub))
        {
            logger.LogWarning("сессия без клейма sub — завершается");
            return false;
        }

        try
        {
            var user = await kc.GetUserAsync(sub, ct); // PortalNotFoundException → пользователь удалён
            if (!user.Enabled)
            {
                logger.LogInformation("сессия пользователя {UserId} завершена: пользователь отключён в Keycloak", sub);
                return false;
            }

            // членство в организации из клейма: исключили из организации / организацию удалили → сессия неактуальна
            var orgAlias = principal.Organization();
            if (orgAlias is not null)
            {
                var org = await kc.GetOrganizationByAliasAsync(orgAlias, ct);
                if (org?.Id is null || !await kc.IsOrgMemberAsync(org.Id, sub, ct))
                {
                    logger.LogInformation("сессия пользователя {UserId} завершена: больше не член организации {Org}", sub, orgAlias);
                    return false;
                }
            }

            // прикладные роли: сняли admin/superadmin или добавили роль — клеймы в cookie устарели, нужен новый вход
            var sessionRoles = ServiceCatalog.SessionRoles.Where(r => HasRealmRole(principal, r)).ToHashSet(StringComparer.Ordinal);
            var currentRoles = (await kc.GetUserRealmRolesAsync(sub, ct))
                .Select(r => r.Name).OfType<string>()
                .Where(ServiceCatalog.SessionRoles.Contains)
                .ToHashSet(StringComparer.Ordinal);
            if (!sessionRoles.SetEquals(currentRoles))
            {
                logger.LogInformation("сессия пользователя {UserId} завершена: роли изменились ({Before} → {After})",
                    sub, string.Join(",", sessionRoles.Order()), string.Join(",", currentRoles.Order()));
                return false;
            }

            return true;
        }
        catch (PortalNotFoundException)
        {
            logger.LogInformation("сессия пользователя {UserId} завершена: пользователь не найден в Keycloak", sub);
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Keycloak/Admin REST недоступен или ответил неожиданно — сессию не рвём (доступность), проверим в следующий раз
            logger.LogWarning(ex, "проверка сессии пользователя {UserId} не выполнена (Keycloak недоступен?) — сессия сохранена", sub);
            return true;
        }
    }

    private static bool HasRealmRole(ClaimsPrincipal principal, string role)
        => principal.IsInRole(role) || KeycloakClaims.RealmRoles(principal).Contains(role, StringComparer.Ordinal);
}
