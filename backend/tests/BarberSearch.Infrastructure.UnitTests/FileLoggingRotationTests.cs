using System.Text;
using System.Text.RegularExpressions;
using BarberSearch.Web.Deployment;
using Microsoft.Extensions.Configuration;
using Serilog;
using Xunit;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// Проверяет настоящий файловый sink, собранный через
/// <see cref="SerilogExtensions.ConfigureLogger"/>: суточный шаблон имён и ротацию по размеру.
/// </summary>
/// <remarks>
/// Настройки <see cref="FileLoggingSettings"/> создаются напрямую, а не читаются из файла
/// настроек: тест проверяет поведение Serilog.Sinks.File, а разбор конфигурации покрывает
/// <see cref="FileLoggingSettingsTests"/>. Каталог журнала — временный, в дерево репозитория
/// тест не пишет.
/// </remarks>
public class FileLoggingRotationTests : IDisposable
{
    private const int EVENT_COUNT = 24;
    private const int PAYLOAD_LENGTH = 64 * 1024;
    private const long MEGABYTE = 1024L * 1024L;
    private const string FILE_NAME_PATTERN = @"^barbersearch-\d{8}(?:_\d{3})?\.log$";
    private const string DAILY_FILE_NAME_PATTERN = @"^barbersearch-\d{8}\.log$";
    private const string FIRST_SIZE_ROLLED_FILE_NAME_PATTERN = @"^barbersearch-\d{8}_001\.log$";

    private readonly string _logDirectory =
        Path.Combine(Path.GetTempPath(), $"bs-rollover-{Guid.NewGuid():N}");

    [Fact]
    public void ConfigureLogger_FileSinkRollsBySizeKeepingDailyNamesAndLimit()
    {
        var settings = new FileLoggingSettings
        {
            Enabled = true,
            Path = Path.Combine(_logDirectory, "barbersearch-.log"),
            RollingInterval = RollingInterval.Day,
            RetainedFileCountLimit = 10,
            FileSizeLimitMegabytes = 1,
            Shared = false
        };

        // ConfigureLogger читает уровни из Logging:LogLevel и всегда добавляет Console:
        // задаём только Default, чтобы шумные категории не отфильтровали Information-события.
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Logging:LogLevel:Default"] = "Information"
            })
            .Build();

        var loggerConfiguration = new LoggerConfiguration();
        SerilogExtensions.ConfigureLogger(loggerConfiguration, configuration, settings);

        // Блок using закрывает файлы до проверок: иначе в длине файла может не хватать
        // буферизованных байт. Глобальный Log.Logger не используется.
        using (var logger = loggerConfiguration.CreateLogger())
        {
            var payload = new string('x', PAYLOAD_LENGTH);

            for (var index = 0; index < EVENT_COUNT; index++)
            {
                logger.Information("Rollover event {Index} {Payload}", index, payload);
            }
        }

        var files = Directory.GetFiles(_logDirectory);
        var fileNames = files.Select(file => Path.GetFileName(file)!).ToArray();

        // 24 события по 64 KiB дают больше 1 MiB; без ротации по размеру Serilog оставил бы
        // один файл, поэтому двух файлов достаточно, чтобы доказать срабатывание лимита.
        Assert.True(
            fileNames.Length >= 2,
            "The file sink must roll to a second file after the 1 MiB limit is exceeded.");

        Assert.All(fileNames, fileName => Assert.Matches(FILE_NAME_PATTERN, fileName));

        // Файл без числового суффикса — суточный (barbersearch-YYYYMMDD.log); _001 появляется
        // только при ротации по размеру (при смене суток Serilog открывает файл с новой датой).
        Assert.Contains(fileNames, fileName => Regex.IsMatch(fileName, DAILY_FILE_NAME_PATTERN));
        Assert.Contains(
            fileNames,
            fileName => Regex.IsMatch(fileName, FIRST_SIZE_ROLLED_FILE_NAME_PATTERN));

        // Serilog проверяет лимит перед записью и дописывает последнее событие целиком, даже
        // если файл из-за него превышает 1 MiB (последнее событие в пределах лимита пишется
        // полностью). Поэтому верхняя граница — 1 MiB + самое длинное событие файла, а не
        // строгое «<= 1 MiB».
        var maxEventBytes = files.Select(GetMaxEventBytes).DefaultIfEmpty(0).Max();
        var maxFileBytes = MEGABYTE + maxEventBytes;

        foreach (var file in files)
        {
            var fileName = Path.GetFileName(file);
            var length = new FileInfo(file).Length;

            Assert.True(
                length <= maxFileBytes,
                $"File '{fileName}' is {length} bytes, exceeding 1 MiB plus one event ({maxFileBytes} bytes).");
        }

        // Все 24 события дошли до файлов — ни одно не потеряно при переходе на _001.
        Assert.Equal(EVENT_COUNT, files.Sum(file => File.ReadLines(file).Count()));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_logDirectory))
        {
            Directory.Delete(_logDirectory, recursive: true);
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Возвращает размер самого длинного события файла в байтах — вместе с переводом строки,
    /// который <see cref="File.ReadLines(string)"/> отбрасывает.
    /// </summary>
    private static long GetMaxEventBytes(string filePath)
    {
        var max = 0L;

        foreach (var line in File.ReadLines(filePath))
        {
            max = Math.Max(max, Encoding.UTF8.GetByteCount(line) + Environment.NewLine.Length);
        }

        return max;
    }
}
