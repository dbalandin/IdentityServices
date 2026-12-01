using System.Text.RegularExpressions;

namespace Portal.Models;

/// <summary>
/// Правило имени группы, создаваемой администратором организации (аудит безопасности 01.12.2026, M7):
/// 1–100 символов — буквы (латиница и кириллица), цифры, «.», «_», «-»; без пробелов, «/», кавычек, скобок, &lt;, &gt;, &amp;.
/// Имя группы выводится в UI (списки /Groups, /Users, /Users/{id}, диалог удаления) — правило на входе страхует
/// от XSS при любом способе вывода (дополнительно данные в шаблонах передаются через data-атрибуты, а не через JS).
/// Существующие группы с «неправильными» именами по-прежнему отображаются и редактируются — правило действует
/// только для новых имён (личные группы формирует портал из email и этим правилом не проверяет).
/// </summary>
public static partial class GroupName
{
    public const int MaxLength = 100;

    /// <summary>Правило словами — для сообщений об ошибках.</summary>
    public const string Rule = "буквы (латиница/кириллица), цифры, «.», «_», «-»; без пробелов и служебных символов";

    [GeneratedRegex(@"^[\p{L}\p{N}._\-]{1,100}$")]
    private static partial Regex Pattern();

    public static bool IsValid(string? name) => name is not null && Pattern().IsMatch(name);
}
