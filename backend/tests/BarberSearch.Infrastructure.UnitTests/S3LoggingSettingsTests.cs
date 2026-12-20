using BarberSearch.Web.Deployment;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// Проверяет разбор секции <c>Logging:S3</c>: значения по умолчанию, нормализацию префикса,
/// запрет выключенного S3 в Production, обязательные ключи, адрес и диапазоны чисел.
/// </summary>
/// <remarks>
/// Конфигурация собирается в памяти, файлы и S3 не нужны. Значения ключей доступа в тексты
/// исключений не попадают: ошибки называют только имена ключей конфигурации.
/// </remarks>
public class S3LoggingSettingsTests
{
    private const string ACCESS_KEY = "access-key-sentinel-7f3a";
    private const string SECRET_KEY = "secret-key-sentinel-9c1d";
    private const string SERVICE_URL = "http://minio:9000";

    [Fact]
    public void Constants_MatchDocumentedContract()
    {
        Assert.Equal("Logging:S3", S3LoggingSettings.SectionName);
        Assert.Equal("logs/backend", S3LoggingSettings.DEFAULT_PREFIX);
    }

    [Fact]
    public void MissingSection_UsesDocumentedDefaults()
    {
        var settings = S3LoggingSettings.FromConfiguration(
            BuildConfiguration(new Dictionary<string, string?>()),
            CreateEnvironment());

        Assert.False(settings.Enabled);
        Assert.Equal(string.Empty, settings.ServiceUrl);
        Assert.Equal(string.Empty, settings.Bucket);
        Assert.Equal(string.Empty, settings.Region);
        Assert.Equal(string.Empty, settings.AccessKey);
        Assert.Equal(string.Empty, settings.SecretKey);
        Assert.True(settings.ForcePathStyle);
        Assert.Equal("logs/backend", settings.Prefix);
        Assert.Equal(300, settings.FlushIntervalSeconds);
        Assert.Equal(5242880, settings.MaxBatchBytes);
        Assert.Equal(10000, settings.MaxQueueSize);
        Assert.Equal(3, settings.MaxAttempts);
        Assert.Equal(1000, settings.RetryDelayMilliseconds);
        Assert.Equal(10, settings.ShutdownFlushTimeoutSeconds);
    }

    [Fact]
    public void EnabledWithRequiredKeysOnly_UsesDocumentedOptionalDefaults()
    {
        var settings = S3LoggingSettings.FromConfiguration(
            BuildEnabledConfiguration(),
            CreateEnvironment());

        Assert.True(settings.Enabled);
        Assert.True(settings.ForcePathStyle);
        Assert.Equal("logs/backend", settings.Prefix);
        Assert.Equal(300, settings.FlushIntervalSeconds);
        Assert.Equal(5242880, settings.MaxBatchBytes);
        Assert.Equal(10000, settings.MaxQueueSize);
        Assert.Equal(3, settings.MaxAttempts);
        Assert.Equal(1000, settings.RetryDelayMilliseconds);
        Assert.Equal(10, settings.ShutdownFlushTimeoutSeconds);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    public void DisabledOutsideProduction_DoesNotValidateS3Fields(string environmentName)
    {
        var configuration = BuildConfiguration(new Dictionary<string, string?>
        {
            ["Logging:S3:Enabled"] = "false",
            ["Logging:S3:ServiceUrl"] = "ftp://invalid-endpoint",
            ["Logging:S3:FlushIntervalSeconds"] = "0",
            ["Logging:S3:MaxAttempts"] = "999",
            ["Logging:S3:Prefix"] = "  /custom/  "
        });

        var settings = S3LoggingSettings.FromConfiguration(
            configuration,
            CreateEnvironment(environmentName));

        Assert.False(settings.Enabled);
        Assert.Equal("ftp://invalid-endpoint", settings.ServiceUrl);
        Assert.Equal(0, settings.FlushIntervalSeconds);
        Assert.Equal(999, settings.MaxAttempts);
    }

    [Fact]
    public void DisabledInProduction_IsRejectedWithEnvironmentKeyNames_AndWithoutSecretValues()
    {
        var configuration = BuildConfiguration(new Dictionary<string, string?>
        {
            ["Logging:S3:Enabled"] = "false",
            ["Logging:S3:ServiceUrl"] = SERVICE_URL,
            ["Logging:S3:Bucket"] = "barbersearch-logs",
            ["Logging:S3:Region"] = "us-east-1",
            ["Logging:S3:AccessKey"] = ACCESS_KEY,
            ["Logging:S3:SecretKey"] = SECRET_KEY
        });

        var exception = Assert.Throws<InvalidOperationException>(() =>
            S3LoggingSettings.FromConfiguration(
                configuration,
                CreateEnvironment("Production")));

        Assert.Contains("Logging__S3__Enabled", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Logging__S3__ServiceUrl", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Logging__S3__SecretKey", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(ACCESS_KEY, exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(SECRET_KEY, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EnabledInProduction_WithValidSettings_IsAccepted()
    {
        var settings = S3LoggingSettings.FromConfiguration(
            BuildEnabledConfiguration(),
            CreateEnvironment("Production"));

        Assert.True(settings.Enabled);
        Assert.Equal(SERVICE_URL, settings.ServiceUrl);
        Assert.Equal("barbersearch-logs", settings.Bucket);
    }

    [Theory]
    [InlineData("ServiceUrl")]
    [InlineData("Bucket")]
    [InlineData("Region")]
    [InlineData("AccessKey")]
    [InlineData("SecretKey")]
    public void Enabled_MissingRequiredKey_IsRejectedWithKeyName_AndWithoutSecrets(string missingKey)
    {
        var configuration = EnabledSettings();
        configuration.Remove($"Logging:S3:{missingKey}");

        var exception = Assert.Throws<InvalidOperationException>(() =>
            S3LoggingSettings.FromConfiguration(
                BuildConfiguration(configuration),
                CreateEnvironment()));

        Assert.Contains($"Logging:S3:{missingKey}", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(ACCESS_KEY, exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(SECRET_KEY, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Enabled_WithoutConnectionKeys_ListsEveryRequiredKey()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            S3LoggingSettings.FromConfiguration(
                BuildEnabledConfiguration(
                    ("Logging:S3:ServiceUrl", ""),
                    ("Logging:S3:Bucket", ""),
                    ("Logging:S3:Region", ""),
                    ("Logging:S3:AccessKey", ""),
                    ("Logging:S3:SecretKey", "")),
                CreateEnvironment()));

        Assert.Contains("Logging:S3:ServiceUrl", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Logging:S3:Bucket", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Logging:S3:Region", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Logging:S3:AccessKey", exception.Message, StringComparison.Ordinal);
        Assert.Contains("Logging:S3:SecretKey", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(ACCESS_KEY, exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(SECRET_KEY, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("/relative/path")]
    [InlineData("minio:9000")]
    [InlineData("ftp://minio:9000")]
    [InlineData("not a url")]
    public void Enabled_InvalidServiceUrl_IsRejected_WithoutSecrets(string serviceUrl)
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            S3LoggingSettings.FromConfiguration(
                BuildEnabledConfiguration(("Logging:S3:ServiceUrl", serviceUrl)),
                CreateEnvironment()));

        Assert.Contains("Logging:S3:ServiceUrl", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(ACCESS_KEY, exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(SECRET_KEY, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("  logs/backend  ", "logs/backend")]
    [InlineData("/logs/backend/", "logs/backend")]
    [InlineData("///team/logs///", "team/logs")]
    [InlineData("custom", "custom")]
    [InlineData("", "logs/backend")]
    [InlineData("   ", "logs/backend")]
    [InlineData("///", "logs/backend")]
    public void Prefix_IsTrimmed_AndEmptyFallsBackToDefault(string configuredPrefix, string expectedPrefix)
    {
        var settings = S3LoggingSettings.FromConfiguration(
            BuildEnabledConfiguration(("Logging:S3:Prefix", configuredPrefix)),
            CreateEnvironment());

        Assert.Equal(expectedPrefix, settings.Prefix);
    }

    [Theory]
    [InlineData("FlushIntervalSeconds", "0")]
    [InlineData("FlushIntervalSeconds", "3601")]
    [InlineData("MaxBatchBytes", "0")]
    [InlineData("MaxBatchBytes", "1023")]
    [InlineData("MaxBatchBytes", "104857601")]
    [InlineData("MaxQueueSize", "0")]
    [InlineData("MaxQueueSize", "9")]
    [InlineData("MaxQueueSize", "1000001")]
    [InlineData("MaxAttempts", "0")]
    [InlineData("MaxAttempts", "11")]
    [InlineData("RetryDelayMilliseconds", "0")]
    [InlineData("RetryDelayMilliseconds", "60001")]
    [InlineData("ShutdownFlushTimeoutSeconds", "0")]
    [InlineData("ShutdownFlushTimeoutSeconds", "61")]
    public void OutOfRangeNumeric_IsRejectedWithKeyName(string key, string value)
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            S3LoggingSettings.FromConfiguration(
                BuildEnabledConfiguration(($"Logging:S3:{key}", value)),
                CreateEnvironment()));

        Assert.Contains($"Logging:S3:{key}", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("FlushIntervalSeconds", "1", 1)]
    [InlineData("FlushIntervalSeconds", "3600", 3600)]
    [InlineData("MaxBatchBytes", "1024", 1024)]
    [InlineData("MaxBatchBytes", "104857600", 104857600)]
    [InlineData("MaxQueueSize", "10", 10)]
    [InlineData("MaxQueueSize", "1000000", 1000000)]
    [InlineData("MaxAttempts", "1", 1)]
    [InlineData("MaxAttempts", "10", 10)]
    [InlineData("RetryDelayMilliseconds", "1", 1)]
    [InlineData("RetryDelayMilliseconds", "60000", 60000)]
    [InlineData("ShutdownFlushTimeoutSeconds", "1", 1)]
    [InlineData("ShutdownFlushTimeoutSeconds", "60", 60)]
    public void BoundaryNumeric_IsAccepted(string key, string value, int expected)
    {
        var settings = S3LoggingSettings.FromConfiguration(
            BuildEnabledConfiguration(($"Logging:S3:{key}", value)),
            CreateEnvironment());

        Assert.Equal(expected, GetNumericValue(settings, key));
    }

    [Theory]
    [InlineData("Logging:S3:Bucket", "")]
    [InlineData("Logging:S3:ServiceUrl", "ftp://minio:9000")]
    [InlineData("Logging:S3:MaxAttempts", "0")]
    public void Enabled_ValidationError_DoesNotContainAccessKeyOrSecretKey(string key, string value)
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            S3LoggingSettings.FromConfiguration(
                BuildEnabledConfiguration((key, value)),
                CreateEnvironment()));

        Assert.DoesNotContain(ACCESS_KEY, exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(SECRET_KEY, exception.Message, StringComparison.Ordinal);
    }

    private static int GetNumericValue(S3LoggingSettings settings, string key) => key switch
    {
        nameof(S3LoggingSettings.FlushIntervalSeconds) => settings.FlushIntervalSeconds,
        nameof(S3LoggingSettings.MaxBatchBytes) => settings.MaxBatchBytes,
        nameof(S3LoggingSettings.MaxQueueSize) => settings.MaxQueueSize,
        nameof(S3LoggingSettings.MaxAttempts) => settings.MaxAttempts,
        nameof(S3LoggingSettings.RetryDelayMilliseconds) => settings.RetryDelayMilliseconds,
        nameof(S3LoggingSettings.ShutdownFlushTimeoutSeconds) => settings.ShutdownFlushTimeoutSeconds,
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, "Unknown numeric setting.")
    };

    private static Dictionary<string, string?> EnabledSettings() => new(StringComparer.Ordinal)
    {
        ["Logging:S3:Enabled"] = "true",
        ["Logging:S3:ServiceUrl"] = SERVICE_URL,
        ["Logging:S3:Bucket"] = "barbersearch-logs",
        ["Logging:S3:Region"] = "us-east-1",
        ["Logging:S3:AccessKey"] = ACCESS_KEY,
        ["Logging:S3:SecretKey"] = SECRET_KEY
    };

    private static IConfiguration BuildEnabledConfiguration(params (string Key, string Value)[] overrides)
    {
        var settings = EnabledSettings();

        foreach (var (key, value) in overrides)
        {
            settings[key] = value;
        }

        return BuildConfiguration(settings);
    }

    private static IConfiguration BuildConfiguration(Dictionary<string, string?> settings) =>
        new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

    private static TestHostEnvironment CreateEnvironment(string environmentName = "Development") =>
        new TestHostEnvironment { EnvironmentName = environmentName };

    /// <summary>
    /// Минимальное окружение хоста: настройкам S3 нужно только имя окружения.
    /// </summary>
    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";

        public string ApplicationName { get; set; } = "BarberSearch.Web";

        public string ContentRootPath { get; set; } = string.Empty;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
