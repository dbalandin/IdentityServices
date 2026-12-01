using System.Text.RegularExpressions;

using Portal.Services;

namespace Portal.Models;

/// <summary>
/// Правило имени сервиса — значения атрибута организации <c>availableServices</c> и имен в пользовательском
/// атрибуте <c>services</c> (клейм <c>services</c>, контракт jwt-claims.md §3).
///
/// Реестр имён ведёт Keycloak — локального каталога сервисов в портале нет, поэтому портал проверяет только формат:
/// имя — идентификатор из латинских букв, цифр, «.», «_», «-» длиной 1–64, первый символ — буква или цифра.
/// Пробелы и прочие разделители недопустимы: атрибут <c>services</c> и клейм — строка имён через пробел.
/// Правило применяется к тому, что портал записывает в Keycloak (availableServices организации), и к реестру
/// известных имён (<see cref="PortalAdminService.ListKnownServicesAsync"/>): значение атрибута, ему не отвечающее
/// (например JSON «первой редакции» task-12), остаётся в наборе своей организации, но в реестр не попадает.
/// </summary>
public static partial class ServiceName
{
    public const int MaxLength = 64;

    /// <summary>Правило словами — для сообщений об ошибках и подсказок в UI.</summary>
    public const string Rule = "1–64 символа: латинские буквы, цифры, «.», «_», «-»; первый символ — буква или цифра";

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$")]
    private static partial Regex Pattern();

    public static bool IsValid(string? name) => name is not null && Pattern().IsMatch(name);
}
