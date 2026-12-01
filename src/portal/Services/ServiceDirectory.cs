using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Portal.Services;

/// <summary>Запись справочника сервисов (Data/services.yml): название, URL и описание сервиса по его имени.</summary>
public sealed record ServiceDirectoryEntry(string Name, string? Title, string? Url, string? Description)
{
    /// <summary>Надпись для UI: <c>title</c> из справочника; если его нет — само имя (значение атрибута availableServices).</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(Title) ? Name : Title.Trim();
}

/// <summary>
/// Справочник сервисов для отображения (task-12) — файл <c>Data/services.yml</c> вида
/// <code>
/// services:
///   - cadastralservice:
///       title: Получение кадастровых данных
///       url: https://cadastral.rulink.io
///       description: …
/// </code>
/// Ключ элемента — имя сервиса, то есть значение атрибута организации <c>availableServices</c> в Keycloak.
/// Keycloak остаётся мастер-системой того, КАКИЕ сервисы доступны организации; справочник даёт только
/// человеческие названия (title), при отсутствии названия UI показывает само значение атрибута.
/// Читается один раз при старте; отсутствие файла или ошибка разбора портал не ломают — названия просто
/// не отображаются, причина — в лог и <see cref="LoadError"/>. Файл обязан попадать в bin/publish (Portal.csproj).
/// </summary>
public sealed class ServiceDirectory
{
    public const string FileName = "services.yml";
    public const string RelativePath = "Data/" + FileName;

    private static readonly IDeserializer Yaml = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .Build();

    private readonly Dictionary<string, ServiceDirectoryEntry> _entries = new(StringComparer.Ordinal);

    /// <summary>Справочник из файла рядом с приложением: <c>{ContentRootPath}/Data/services.yml</c>.</summary>
    public ServiceDirectory(IWebHostEnvironment env, ILogger<ServiceDirectory> logger)
        : this(Path.Combine(env.ContentRootPath, "Data", FileName), logger)
    {
    }

    /// <summary>Справочник из произвольного файла (тесты).</summary>
    public ServiceDirectory(string filePath, ILogger logger)
    {
        FilePath = filePath;
        try
        {
            if (!File.Exists(filePath))
            {
                LoadError = $"файл справочника сервисов не найден: {filePath}";
                logger.LogWarning("ServiceDirectory: {Error}", LoadError);
                return;
            }

            // File.ReadAllText распознаёт BOM (файл сохранён как UTF-8 с BOM) и убирает его из текста
            var file = Yaml.Deserialize<ServiceDirectoryFile>(File.ReadAllText(filePath)) ?? new ServiceDirectoryFile();
            foreach (var item in file.Services)
            {
                foreach (var (name, info) in item)
                {
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    if (_entries.ContainsKey(name))
                    {
                        logger.LogWarning("ServiceDirectory: дубль сервиса {Name} в {Path} — используется первая запись", name, filePath);
                        continue;
                    }
                    _entries[name] = new ServiceDirectoryEntry(name, info?.Title, info?.Url, info?.Description);
                }
            }
        }
        catch (Exception ex) when (ex is YamlException or IOException or UnauthorizedAccessException)
        {
            _entries.Clear();
            LoadError = $"не удалось прочитать справочник сервисов {filePath}: {ex.Message}";
            logger.LogError(ex, "ServiceDirectory: {Error}", LoadError);
        }
    }

    public string FilePath { get; }

    /// <summary>Сервисы справочника по имени (в порядке следования в файле).</summary>
    public IReadOnlyDictionary<string, ServiceDirectoryEntry> Entries => _entries;

    /// <summary>Причина, по которой справочник не загружен (файл отсутствует, ошибка разбора); null — всё в порядке.</summary>
    public string? LoadError { get; private set; }

    public ServiceDirectoryEntry? Find(string? name)
        => name is not null && _entries.TryGetValue(name, out var entry) ? entry : null;

    /// <summary>Надпись сервиса: title из справочника, иначе — само имя (значение атрибута).</summary>
    public string DisplayNameOf(string name) => Find(name)?.DisplayName ?? name;
}

/// <summary>Корень Data/services.yml.</summary>
public sealed class ServiceDirectoryFile
{
    public List<Dictionary<string, ServiceDirectoryInfo?>> Services { get; set; } = [];
}

/// <summary>Поля сервиса в Data/services.yml (title / url / description).</summary>
public sealed class ServiceDirectoryInfo
{
    public string? Title { get; set; }
    public string? Url { get; set; }
    public string? Description { get; set; }
}
