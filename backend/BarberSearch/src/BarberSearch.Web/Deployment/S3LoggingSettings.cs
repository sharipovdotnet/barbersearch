namespace BarberSearch.Web.Deployment;

/// <summary>
/// Настройки записи журнала в S3 из секции <c>Logging:S3</c>.
/// </summary>
/// <remarks>
/// <para>
/// Журнал пишется приложением напрямую в S3-совместимое хранилище (отдельный бакет) батчами
/// NDJSON, сжатыми gzip; ретенция задаётся S3 lifecycle, а не кодом. Ключи доступа и секрет
/// приходят только из окружения (user secrets / переменные <c>Logging__S3__*</c>): в
/// <c>appsettings*.json</c> их нет, и в тексты исключений они не попадают — только имена ключей.
/// </para>
/// <para>
/// В <c>Production</c> выключать S3 нельзя: Docker logging driver у api — <c>none</c>, и без
/// S3-приёмника журнал не сохранился бы нигде, поэтому <see cref="FromConfiguration"/> роняет
/// старт с объяснением. В <c>Development</c> и <c>Testing</c> выключенный S3 — нормальное
/// состояние (консоль и, при необходимости, файл остаются).
/// </para>
/// <para>
/// Пределы подобраны так, чтобы всплеск ошибок не съел память процесса и не создал объект
/// больше разрешённого: очередь ограничена <see cref="MaxQueueSize"/>, один батч —
/// <see cref="MaxBatchBytes"/>, а <see cref="ShutdownFlushTimeoutSeconds"/> ограничивает
/// ожидание остатка при остановке хоста.
/// </para>
/// </remarks>
public sealed record S3LoggingSettings
{
    /// <summary>
    /// Имя секции конфигурации.
    /// </summary>
    public const string SectionName = "Logging:S3";

    /// <summary>
    /// Префикс ключей в бакете по умолчанию.
    /// </summary>
    public const string DEFAULT_PREFIX = "logs/backend";

    private const int MIN_FLUSH_INTERVAL_SECONDS = 1;
    private const int MAX_FLUSH_INTERVAL_SECONDS = 3600;
    private const int DEFAULT_FLUSH_INTERVAL_SECONDS = 300;
    private const int MIN_MAX_BATCH_BYTES = 1024;
    private const int MAX_MAX_BATCH_BYTES = 104857600;
    private const int DEFAULT_MAX_BATCH_BYTES = 5242880;
    private const int MIN_MAX_QUEUE_SIZE = 10;
    private const int MAX_MAX_QUEUE_SIZE = 1000000;
    private const int DEFAULT_MAX_QUEUE_SIZE = 10000;
    private const int MIN_MAX_ATTEMPTS = 1;
    private const int MAX_MAX_ATTEMPTS = 10;
    private const int DEFAULT_MAX_ATTEMPTS = 3;
    private const int MIN_RETRY_DELAY_MILLISECONDS = 1;
    private const int MAX_RETRY_DELAY_MILLISECONDS = 60000;
    private const int DEFAULT_RETRY_DELAY_MILLISECONDS = 1000;
    private const int MIN_SHUTDOWN_FLUSH_TIMEOUT_SECONDS = 1;
    private const int MAX_SHUTDOWN_FLUSH_TIMEOUT_SECONDS = 60;
    private const int DEFAULT_SHUTDOWN_FLUSH_TIMEOUT_SECONDS = 10;

    /// <summary>
    /// Включает запись журнала в S3. Консоль и файл настраиваются отдельно.
    /// </summary>
    public bool Enabled { get; init; }

    /// <summary>
    /// Адрес S3 API, например <c>http://minio:9000</c> или <c>https://s3.example.com</c>.
    /// </summary>
    /// <remarks>
    /// Обязательное поле при <see cref="Enabled"/>. Это эндпоинт API, а не веб-консоль MinIO
    /// (та живёт на 9001). Значение в текст ошибки не попадает.
    /// </remarks>
    public string ServiceUrl { get; init; } = string.Empty;

    /// <summary>
    /// Имя отдельного бакета журналов: обязательное поле при <see cref="Enabled"/>.
    /// </summary>
    public string Bucket { get; init; } = string.Empty;

    /// <summary>
    /// Регион подписи запросов: обязательное поле при <see cref="Enabled"/>.
    /// </summary>
    /// <remarks>
    /// MinIO принимает любое непустое значение, AWS S3 — регион бакета.
    /// </remarks>
    public string Region { get; init; } = string.Empty;

    /// <summary>
    /// Ключ доступа: обязательное поле, значение в тексты ошибок не попадает.
    /// </summary>
    public string AccessKey { get; init; } = string.Empty;

    /// <summary>
    /// Секретный ключ: обязательное поле, значение в тексты ошибок не попадает.
    /// </summary>
    public string SecretKey { get; init; } = string.Empty;

    /// <summary>
    /// Стиль адресации бакета в пути (<c>ForcePathStyle</c>); по умолчанию <c>true</c> — для MinIO.
    /// </summary>
    public bool ForcePathStyle { get; init; } = true;

    /// <summary>
    /// Префикс ключей объектов в бакете; после разбора — без ведущего и замыкающего слэша.
    /// </summary>
    /// <remarks>
    /// Пустое значение после нормализации заменяется на <see cref="DEFAULT_PREFIX"/>.
    /// </remarks>
    public string Prefix { get; init; } = DEFAULT_PREFIX;

    /// <summary>
    /// Как часто отправлять неполный батч, секунды, <c>1..3600</c>.
    /// </summary>
    public int FlushIntervalSeconds { get; init; } = DEFAULT_FLUSH_INTERVAL_SECONDS;

    /// <summary>
    /// Предельный размер несжатого батча NDJSON в байтах, <c>1024..104857600</c>.
    /// </summary>
    public int MaxBatchBytes { get; init; } = DEFAULT_MAX_BATCH_BYTES;

    /// <summary>
    /// Предел очереди событий в памяти, <c>10..1000000</c>.
    /// </summary>
    /// <remarks>
    /// При переполнении новые события отбрасываются, чтобы логирование не блокировало
    /// обработку запросов и не росло в памяти без предела.
    /// </remarks>
    public int MaxQueueSize { get; init; } = DEFAULT_MAX_QUEUE_SIZE;

    /// <summary>
    /// Число попыток загрузки одного батча, <c>1..10</c>.
    /// </summary>
    public int MaxAttempts { get; init; } = DEFAULT_MAX_ATTEMPTS;

    /// <summary>
    /// Базовая задержка перед повтором загрузки, миллисекунды, <c>1..60000</c>.
    /// </summary>
    /// <remarks>
    /// Повторы идут с экспоненциальной задержкой: <c>RetryDelayMilliseconds</c>,
    /// затем вдвое больше, но не более 60 секунд.
    /// </remarks>
    public int RetryDelayMilliseconds { get; init; } = DEFAULT_RETRY_DELAY_MILLISECONDS;

    /// <summary>
    /// Сколько секунд ждать отправки остатка при остановке хоста, <c>1..60</c>.
    /// </summary>
    public int ShutdownFlushTimeoutSeconds { get; init; } = DEFAULT_SHUTDOWN_FLUSH_TIMEOUT_SECONDS;

    /// <summary>
    /// Читает секцию и проверяет настройки.
    /// </summary>
    /// <remarks>
    /// <para>
    /// При <see cref="Enabled"/> = <c>false</c> поля S3 не проверяются, но в <c>Production</c>
    /// такое состояние запрещено: журнал должен куда-то попадать. При включённой записи
    /// проверяются обязательные поля, абсолютный http(s)-адрес и диапазоны чисел; префикс
    /// нормализуется.
    /// </para>
    /// <para>
    /// Сообщения об ошибках содержат только имена ключей конфигурации, не значения секретов.
    /// </para>
    /// </remarks>
    /// <param name="configuration">Конфигурация приложения.</param>
    /// <param name="environment">Окружение: в <c>Production</c> выключенный S3 недопустим.</param>
    /// <returns>Настройки с нормализованными значениями.</returns>
    /// <exception cref="InvalidOperationException">
    /// В <c>Production</c> запись в S3 выключена, не задан обязательный ключ, адрес не является
    /// абсолютным http(s)-адресом или числовой параметр вне диапазона.
    /// </exception>
    public static S3LoggingSettings FromConfiguration(
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        var settings = configuration.GetSection(SectionName).Get<S3LoggingSettings>()
            ?? new S3LoggingSettings();

        if (!settings.Enabled)
        {
            if (environment.IsProduction())
            {
                throw new InvalidOperationException(
                    """
                    Logging:S3 is disabled in Production, but the API container uses the Docker
                    logging driver 'none': without the S3 sink the logs would be lost. Enable S3
                    logging and set its connection settings through the environment:
                      Logging__S3__Enabled=true
                      Logging__S3__ServiceUrl=...
                      Logging__S3__Bucket=...
                      Logging__S3__Region=...
                      Logging__S3__AccessKey=...
                      Logging__S3__SecretKey=...
                    Optional keys: Logging__S3__Prefix, Logging__S3__ForcePathStyle,
                    Logging__S3__FlushIntervalSeconds, Logging__S3__MaxBatchBytes,
                    Logging__S3__MaxQueueSize, Logging__S3__MaxAttempts,
                    Logging__S3__RetryDelayMilliseconds, Logging__S3__ShutdownFlushTimeoutSeconds.
                    """);
            }

            return settings;
        }

        var normalized = settings with
        {
            ServiceUrl = settings.ServiceUrl?.Trim() ?? string.Empty,
            Bucket = settings.Bucket?.Trim() ?? string.Empty,
            Region = settings.Region?.Trim() ?? string.Empty,
            AccessKey = settings.AccessKey?.Trim() ?? string.Empty,
            SecretKey = settings.SecretKey?.Trim() ?? string.Empty,
            Prefix = NormalizePrefix(settings.Prefix)
        };

        var missing = new List<string>(5);

        if (string.IsNullOrEmpty(normalized.ServiceUrl))
        {
            missing.Add($"{SectionName}:ServiceUrl");
        }

        if (string.IsNullOrEmpty(normalized.Bucket))
        {
            missing.Add($"{SectionName}:Bucket");
        }

        if (string.IsNullOrEmpty(normalized.Region))
        {
            missing.Add($"{SectionName}:Region");
        }

        if (string.IsNullOrEmpty(normalized.AccessKey))
        {
            missing.Add($"{SectionName}:AccessKey");
        }

        if (string.IsNullOrEmpty(normalized.SecretKey))
        {
            missing.Add($"{SectionName}:SecretKey");
        }

        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                $"Logging:S3 requires the following keys when {SectionName}:Enabled=true: "
                + $"{string.Join(", ", missing)}. Set them through the environment "
                + "(Logging__S3__ServiceUrl, Logging__S3__Bucket, Logging__S3__Region, "
                + "Logging__S3__AccessKey, Logging__S3__SecretKey) or user secrets; "
                + "the values are never printed.");
        }

        if (!Uri.TryCreate(normalized.ServiceUrl, UriKind.Absolute, out var serviceUri)
            || (serviceUri.Scheme != Uri.UriSchemeHttp && serviceUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException(
                $"{SectionName}:ServiceUrl is not a valid absolute http(s) URL. Set it to the S3 "
                + "API endpoint, e.g. http://minio:9000 or https://s3.example.com; the configured "
                + "value is not printed.");
        }

        ValidateRange(
            normalized.FlushIntervalSeconds,
            MIN_FLUSH_INTERVAL_SECONDS,
            MAX_FLUSH_INTERVAL_SECONDS,
            "FlushIntervalSeconds");
        ValidateRange(
            normalized.MaxBatchBytes,
            MIN_MAX_BATCH_BYTES,
            MAX_MAX_BATCH_BYTES,
            "MaxBatchBytes");
        ValidateRange(
            normalized.MaxQueueSize,
            MIN_MAX_QUEUE_SIZE,
            MAX_MAX_QUEUE_SIZE,
            "MaxQueueSize");
        ValidateRange(
            normalized.MaxAttempts,
            MIN_MAX_ATTEMPTS,
            MAX_MAX_ATTEMPTS,
            "MaxAttempts");
        ValidateRange(
            normalized.RetryDelayMilliseconds,
            MIN_RETRY_DELAY_MILLISECONDS,
            MAX_RETRY_DELAY_MILLISECONDS,
            "RetryDelayMilliseconds");
        ValidateRange(
            normalized.ShutdownFlushTimeoutSeconds,
            MIN_SHUTDOWN_FLUSH_TIMEOUT_SECONDS,
            MAX_SHUTDOWN_FLUSH_TIMEOUT_SECONDS,
            "ShutdownFlushTimeoutSeconds");

        return normalized;
    }

    private static void ValidateRange(int value, int min, int max, string key)
    {
        if (value < min || value > max)
        {
            throw new InvalidOperationException(
                $"{SectionName}:{key} must be between {min} and {max}.");
        }
    }

    /// <summary>
    /// Убирает пробелы и ведущий/замыкающий слэш; пустой префикс заменяется на значение
    /// по умолчанию.
    /// </summary>
    private static string NormalizePrefix(string? value)
    {
        var normalized = value?.Trim().Trim('/') ?? string.Empty;

        return string.IsNullOrEmpty(normalized) ? DEFAULT_PREFIX : normalized;
    }
}
