using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Portal.Services;

namespace Portal.Tests;

/// <summary>
/// Справочник названий сервисов <c>Data/services.yml</c> (task-12): разбор YAML (файл в репозитории — UTF-8 с BOM,
/// CRLF, список <c>- имя: {title, url, description}</c>), fallback на само имя, устойчивость к отсутствию/ошибке файла.
/// Последний тест читает настоящий файл через DI тест-хоста (ContentRoot = каталог проекта портала).
/// </summary>
public sealed class ServiceDirectoryTests : IClassFixture<PortalFactory>
{
    private readonly PortalFactory _factory;

    public ServiceDirectoryTests(PortalFactory factory) => _factory = factory;

    private static string TempFile(string text)
    {
        var path = Path.Combine(Path.GetTempPath(), $"services-{Guid.NewGuid():N}.yml");
        File.WriteAllText(path, text, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true)); // как в репо: BOM
        return path;
    }

    // как src/portal/Data/services.yml (CRLF), имена title/url/description в нижнем регистре
    private const string Sample =
        "services:\r\n" +
        "  - cadastralservice:\r\n" +
        "      title: Получение кадастровых данных\r\n" +
        "      url: https://cadastral.rulink.io\r\n" +
        "      description: Персональный помощник по вопросам недвижимости.\r\n" +
        "  - cadastraldms:\r\n" +
        "      title: Выписки из ЕГРН\r\n" +
        "      url: https://cadastraldms.rulink.io\r\n" +
        "      description:\r\n" +
        "  - crypto:\r\n" +
        "      title: Работа с ЭЦП\r\n" +
        "      url: https://crypto-demo.rulink.io\r\n" +
        "      description: ---\r\n";

    [Fact]
    public void Parses_Titles_Urls_And_Descriptions()
    {
        var path = TempFile(Sample);
        try
        {
            var directory = new ServiceDirectory(path, NullLogger<ServiceDirectory>.Instance);

            Assert.Null(directory.LoadError);
            Assert.Equal(["cadastraldms", "cadastralservice", "crypto"], directory.Entries.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList());
            var cadastral = directory.Find("cadastralservice")!;
            Assert.Equal("Получение кадастровых данных", cadastral.Title);
            Assert.Equal("https://cadastral.rulink.io", cadastral.Url);
            Assert.Equal("Персональный помощник по вопросам недвижимости.", cadastral.Description);
            Assert.Equal("Выписки из ЕГРН", directory.DisplayNameOf("cadastraldms"));
            Assert.Null(directory.Find("cadastraldms")!.Description);              // пустое значение — null
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Unknown_Service_Displays_Its_Name()
    {
        // значения атрибута availableServices без записи в справочнике показываются как есть
        var path = TempFile(Sample);
        try
        {
            var directory = new ServiceDirectory(path, NullLogger<ServiceDirectory>.Instance);

            Assert.Equal("cryptoservice", directory.DisplayNameOf("cryptoservice"));
            Assert.Null(directory.Find("cryptoservice"));
            Assert.Equal("Работа с ЭЦП", directory.DisplayNameOf("crypto"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Blank_Title_Falls_Back_To_Name()
    {
        var path = TempFile("services:\n  - someservice:\n      title:   \n      url: https://x\n");
        try
        {
            var directory = new ServiceDirectory(path, NullLogger<ServiceDirectory>.Instance);

            Assert.Null(directory.LoadError);
            Assert.Equal("someservice", directory.DisplayNameOf("someservice"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Duplicate_Name_First_Entry_Wins()
    {
        var path = TempFile("services:\n  - svc:\n      title: Первая\n  - svc:\n      title: Вторая\n");
        try
        {
            var directory = new ServiceDirectory(path, NullLogger<ServiceDirectory>.Instance);

            Assert.Null(directory.LoadError);
            Assert.Single(directory.Entries);
            Assert.Equal("Первая", directory.DisplayNameOf("svc"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Missing_File_Is_Reported_And_Does_Not_Throw()
    {
        var path = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.yml");
        var directory = new ServiceDirectory(path, NullLogger<ServiceDirectory>.Instance);

        Assert.NotNull(directory.LoadError);
        Assert.Contains("не найден", directory.LoadError);
        Assert.Empty(directory.Entries);
        Assert.Equal("cryptoservice", directory.DisplayNameOf("cryptoservice"));    // UI показывает значение атрибута
    }

    [Fact]
    public void Invalid_Yaml_Is_Reported_And_Does_Not_Throw()
    {
        var path = TempFile("services:\n  - broken: [unclosed\n  - {");
        try
        {
            var directory = new ServiceDirectory(path, NullLogger<ServiceDirectory>.Instance);

            Assert.NotNull(directory.LoadError);
            Assert.Contains("не удалось прочитать", directory.LoadError);
            Assert.Empty(directory.Entries);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Default_Directory_Is_Loaded_From_Repo_File()
    {
        // ContentRoot тест-хоста — каталог проекта портала: Data/services.yml читается тем же путём, что и в dotnet run / контейнере
        using var scope = _factory.Services.CreateScope();
        var directory = scope.ServiceProvider.GetRequiredService<ServiceDirectory>();

        Assert.Null(directory.LoadError);
        Assert.EndsWith(Path.Combine("Data", "services.yml"), directory.FilePath);
        // содержимое файла ведёт владелец — проверяем структуру, а не конкретные тексты
        Assert.NotEmpty(directory.Entries);
        Assert.All(directory.Entries.Values, e => Assert.False(string.IsNullOrWhiteSpace(e.DisplayName)));
        Assert.False(string.IsNullOrWhiteSpace(directory.Find("cadastralservice")?.Title));
        Assert.NotEqual("cadastralservice", directory.DisplayNameOf("cadastralservice"));
    }
}
