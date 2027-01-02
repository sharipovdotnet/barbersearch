using System.Globalization;
using Asp.Versioning.ApiExplorer;
using BarberSearch.Application.Notifications;
using BarberSearch.Application.QuickSignIn;
using BarberSearch.Application.TelegramNotifications;
using BarberSearch.Infrastructure.Email;
using BarberSearch.Infrastructure.Geocoding;
using BarberSearch.Infrastructure.Push;
using BarberSearch.Infrastructure.Telegram;
using BarberSearch.Web;
using BarberSearch.Web.Auth;
using BarberSearch.Web.Common;
using BarberSearch.Web.Deployment;
using BarberSearch.Web.Emails;
using BarberSearch.Web.Notifications;
using BarberSearch.Web.Push;
using BarberSearch.Web.Support;
using BarberSearch.Web.Sync;
using BarberSearch.Web.Telegram;
using BarberSearch.Web.Versioning;
using BarberSearch.Infrastructure.Storage;
using Serilog;

// Bootstrap-логгер пишет в консоль, пока хост не собран: упавшая проверка конфигурации ниже
// должна оставить след в выводе, а не только в стеке исключения. При включённом S3 он также
// получает S3-sink (см. ниже), а хост переконфигурирует его (UseSerilog) с полным набором
// sink'ов; finally закрывает и сбрасывает журнал при остановке.
Log.Logger = new LoggerConfiguration()
    .WriteTo.Console(formatProvider: CultureInfo.InvariantCulture)
    .CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    // В тестовом хосте Serilog не регистрируется: WebApplicationFactory очищает провайдеры
    // логирования, и прогон не должен писать ни файлы, ни объекты в S3
    // (см. tests/BarberSearch.IntegrationTests/TestApp.cs).
    var useSerilog = !builder.Environment.IsEnvironment("Testing");

    // Настройки S3 читаются до StartupSettings.Load: в Production Docker logging driver у api
    // равен none, поэтому фатальная ошибка проверки конфигурации должна попасть в S3, а не
    // только в stdout контейнера. Bootstrap-логгер получает S3-sink, пока хост не собран.
    S3LoggingSettings? s3Settings = null;

    if (useSerilog)
    {
        s3Settings = S3LoggingSettings.FromConfiguration(builder.Configuration, builder.Environment);

        if (s3Settings.Enabled)
        {
            Log.Logger = new LoggerConfiguration()
                .WriteTo.Console(formatProvider: CultureInfo.InvariantCulture)
                .WriteTo.Sink(new S3LogSink(s3Settings, new S3LogObjectStore(s3Settings)))
                .CreateBootstrapLogger();
        }
    }

    // Конфигурация читается и проверяется один раз, до регистрации сервисов: отсутствие ключа
    // подписи, пути key ring или доверенного прокси должно ронять старт, а не первый запрос.
    var startup = StartupSettings.Load(builder.Configuration, builder.Environment);

    // Serilog — единственный логгер приложения: консоль, файл и, при Enabled=true, S3. Уровни
    // берутся из Logging:LogLevel (R-13), путь и ротация файла — из Logging:File, параметры
    // S3 — из Logging:S3; каталог файла проверяется здесь же, до старта хоста.
    if (useSerilog)
    {
        builder.UseAppSerilog(
            FileLoggingSettings.FromConfiguration(builder.Configuration, builder.Environment),
            s3Settings);
    }

    // Композиционный корень: PostgreSQL и репозитории подключаются через DependencyInjection слоя Web.
    builder.Services.AddProgramDependencies(startup.PostgresConnectionString);

    // Хранилище изображений (Local или S3 — выбирается Storage:Provider). Настройки
    // разрешаются, а локальный каталог создаётся и проверяется на запись прямо здесь:
    // недоступное хранилище должно ронять старт, а не первую загрузку. Регистрация обязательна
    // и для тестового хоста — обработчики Application зависят от IPhotoStorage.
    builder.Services.AddPhotoStorage(builder.Configuration, builder.Environment);

    // Настройки напоминаний читаются один раз и живут синглтоном: Application не знает
    // ни про IConfiguration, ни про IOptions. Пустые секции дают значения по умолчанию
    // (воркер выключен, Telegram не настроен), поэтому отсутствие ключей не роняет старт.
    builder.Services.AddSingleton(
        builder.Configuration.GetSection(RemindersOptions.SECTION).Get<RemindersOptions>()
        ?? new RemindersOptions());
    builder.Services.AddSingleton(
        builder.Configuration.GetSection(AppOptions.SECTION).Get<AppOptions>()
        ?? new AppOptions());

    // Перец к 4-значному коду входа: значение уже проверено StartupSettings (длина не короче
    // PIN_PEPPER_MIN_LENGTH), поэтому здесь только регистрация. Приложение без перца
    // не стартует, а сам перец не попадает ни в лог, ни в ответы.
    builder.Services.AddSingleton<IPinPepper>(new PinPepper(startup.PinPepper));

    // Почта: пустая секция — нормальное состояние (письма не уходят, регистрация работает).
    // Адрес App:PublicUrl проверяется в обработчике запроса письма, а не здесь.
    builder.Services.AddEmailSender(
        builder.Configuration.GetSection(EmailOptions.SECTION).Get<EmailOptions>()
        ?? new EmailOptions());

    // Outbox писем: настройки уже проверены StartupSettings (диапазоны BatchSize, IntervalSeconds,
    // MaxAttempts, RetentionDays). Выключенный воркер не роняет старт и не теряет письма —
    // обработчики пишут строки всегда, когда почта настроена.
    builder.Services.AddSingleton(startup.EmailOutbox);

    // Воркер outbox. Конкретный тип — синглтон, а хост получает его же через фабрику:
    // интеграционный тест вызывает RunTickAsync у того же экземпляра, не создавая второй
    // фоновый сервис (тот же приём, что у ReminderDispatchService).
    builder.Services.AddSingleton<EmailDispatchService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<EmailDispatchService>());

    // Telegram — единственный внешний HTTP-канал напоминаний; отдельного NuGet-пакета нет.
    // Пустая секция — нормальное состояние: канал выключен, воркер работает без него.
    builder.Services.AddTelegramSender(
        builder.Configuration.GetSection(TelegramOptions.SECTION).Get<TelegramOptions>()
        ?? new TelegramOptions());

    // Воркер polling Telegram. При UpdateMode=webhook (по умолчанию) или без настроенного
    // бота это no-op: хост завершает его задачу без сети и предупреждений.
    builder.Services.AddSingleton<TelegramPollingService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<TelegramPollingService>());

    // Воркер напоминаний. Конкретный тип — синглтон, а хост получает его же через фабрику:
    // интеграционный тест вызывает RunTickAsync у того же экземпляра, не создавая второй
    // фоновый сервис (тот же приём, что у RefreshTokenCleanupService).
    builder.Services.AddSingleton<ReminderDispatchService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<ReminderDispatchService>());

    // Push клиенту: FCM HTTP v1 без отдельного NuGet-пакета (подпись JWT и POST — в
    // Infrastructure.Push). Настройки уже проверены StartupSettings по диапазонам; секреты
    // не проверяются: пустой ключ — режим разработки или выключенный канал, а не падение старта.
    // DevMode — единственное, что приходит не из конфигурации: только Development получает
    // право «залогировать текст и пометить Skipped», в бою без ключей строки ждут Pending.
    builder.Services.AddPushSender(startup.Push with
    {
        DevMode = builder.Environment.IsDevelopment()
    });

    // Подсказки адреса: провайдер выключен по умолчанию. Выключенная фича не роняет старт —
    // ключа нет, эндпоинты сразу отвечают 409 addressSuggestions.unavailable, а внешний
    // провайдер не вызывается ни разу (проверка сидит в обработчике, а не в адаптере).
    // Ключ провайдера остаётся на сервере: клиент ходит через бэкенд, поэтому в ответы
    // и в браузер/мобильное приложение он не попадает.
    builder.Services.AddAddressSuggestions(startup.AddressSuggestions);

    // Воркер push. Тот же приём с синглтоном: интеграционный тест вызывает RunTickAsync
    // у того же экземпляра, а не создаёт второй фоновый сервис.
    builder.Services.AddSingleton<PushDispatchService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<PushDispatchService>());

    // Telegram-уведомления клиенту и мастеру: флаг, интервал, пачка, попытки и ретенция уже
    // проверены StartupSettings. Секреты бота сюда не входят: настроенность канала приходит
    // через ITelegramBot, пустой бот — штатное выключенное состояние, а не падение старта.
    builder.Services.AddSingleton(startup.TelegramNotifications);

    // Воркер Telegram. Тот же приём с синглтоном: интеграционный тест вызывает RunTickAsync
    // у того же экземпляра, а не создаёт второй фоновый сервис.
    builder.Services.AddSingleton<TelegramDispatchService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<TelegramDispatchService>());

    // Ключи Data Protection лежат на постоянном томе и общие для всех инстансов.
    builder.Services.AddPersistentDataProtection(startup.DataProtection);

    // Аутентификация: cookie для браузера и bearer для остальных клиентов, плюс политики авторизации.
    builder.Services
        .AddAppAuthentication(startup.Auth, builder.Environment)
        .AddAppAuthorization();

    // R-50: фоновая уборка истёкших refresh-токенов. DELETE идемпотентен, поэтому несколько
    // инстансов могут убирать одновременно; интервал проверен StartupSettings (1..1440 минут).
    builder.Services.AddSingleton(new RefreshTokenCleanupOptions(
        TimeSpan.FromMinutes(startup.RefreshTokenCleanupIntervalMinutes)));

    // Конкретный тип — синглтон, а хост получает его же через фабрику: так интеграционный тест
    // вызывает CleanupOnceAsync у того же экземпляра, а не создаёт второй фоновой сервис.
    builder.Services.AddSingleton<RefreshTokenCleanupService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<RefreshTokenCleanupService>());

    // Уборка одноразовых токенов подтверждения email: сразу на старте и далее раз в час.
    // Ретенция (30 дней) и TTL живут в Application (EmailVerificationLifetime).
    builder.Services.AddSingleton<EmailVerificationTokenCleanupService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<EmailVerificationTokenCleanupService>());

    // Тот же порядок для токенов сброса пароля: та же ретенция 30 дней, другой TTL.
    builder.Services.AddSingleton<PasswordResetTokenCleanupService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<PasswordResetTokenCleanupService>());

    // Уборка токенов смены адреса email: та же ретенция 30 дней, что у подтверждения email.
    builder.Services.AddSingleton<EmailChangeTokenCleanupService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<EmailChangeTokenCleanupService>());

    // Поддержка: настройки уже проверены StartupSettings (RetentionDays 1..3650,
    // CleanupIntervalMinutes 1..1440, TelegramChatId — 0/пусто выключает пинг). Настройки
    // регистрируются синглтоном: их читают notifier и воркер очистки.
    builder.Services.AddSingleton(startup.Support);
// Delta-синхронизация: эпоха уже проверена StartupSettings; синглтон читают обработчики.
builder.Services.AddSingleton(startup.Sync);

    // Очистка tombstone по ретенции: первый прогон сразу на старте, затем по таймеру.
    // Конкретный тип — синглтон, а хост получает его же через фабрику: интеграционный тест
    // вызывает CleanupOnceAsync у того же экземпляра, не создавая второй фоновый сервис.
    builder.Services.AddSingleton<SyncTombstoneCleanupService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<SyncTombstoneCleanupService>());

    // Фоновая очистка закрытых обращений: первый прогон сразу на старте, далее по интервалу.
    // Конкретный тип — синглтон, а хост получает его же через фабрику: интеграционный тест
    // вызывает CleanupOnceAsync у того же экземпляра, не создавая второй фоновый сервис.
    builder.Services.AddSingleton<SupportRequestCleanupService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<SupportRequestCleanupService>());

    // При остановке хоста Kestrel перестаёт принимать новые соединения и ждёт in-flight запросы
    // не дольше этого таймаута. Оркестратор должен давать pod'у не меньше времени.
    builder.Services.Configure<HostOptions>(options =>
        options.ShutdownTimeout = TimeSpan.FromSeconds(startup.ShutdownTimeoutSeconds));

    // /health/live не трогает БД, /health/ready проверяет PostgreSQL.
    builder.Services.AddAppHealthChecks(startup.HealthDatabaseTimeoutSeconds);

    // JSON/текст сжимаются встроенными провайдерами; изображения и уже сжатые форматы
    // в списке MIME отсутствуют.
    builder.Services.AddResponseCompression(ResponseCompressionSettings.Configure);

    // 30 секунд на бизнес-запрос: зависший запрос не должен держать поток до клиентского таймаута.
    builder.Services.AddRequestTimeouts(RequestTimeoutSettings.Configure);

    // Перечисления в JSON — строками: Grade, Language, PaymentMethod и UserRole читаются из тела
    // по имени, а не по числу, и так же попадают в схему OpenAPI. Целые числа отклоняются (R-23).
    // Antiforgery — фильтром на все контроллеры: следующая cookie-мутация не должна остаться
    // без защиты из-за забытого атрибута. Исключения помечены [SkipCookieAntiforgery].
    builder.Services.AddControllers(options =>
            options.Filters.Add<CookieMutationAntiforgeryFilter>())
        .AddJsonOptions(options => JsonSettings.Configure(options.JsonSerializerOptions));

    // Версионирование API: сегмент URL /api/v{version}/... — единственное место, где задан способ
    // передачи версии. Регистрация идёт после AddControllers: конвенции версионирования
    // применяются к уже известным контроллерам.
    builder.Services.AddAppApiVersioning();

    // Ответы об ошибках в формате ProblemDetails: контроллеры отдают их сами (см. Web/Common),
    // а этот сервис отвечает за необработанные исключения и за 401/403 middleware аутентификации.
    builder.Services.AddProblemDetails();

    // Перебор паролей не должен быть бесплатным: 10 попыток в минуту на адрес. Отдельно
    // ограничена запись — 30 запросов в минуту на пользователя (sub), а без него на адрес:
    // спам POST api/bookings и api/reviews не должен занимать слоты настоящим клиентам.
    // Квоту записи можно поднять конфигурацией — стенд сквозных тестов делает это
    // (frontend-e2e задаёт RateLimiting__WritePermitLimit), прод-значение по умолчанию
    // остаётся 30.
    // Ответ 429 — ProblemDetails с Retry-After и кодом rateLimit.exceeded.
    var writePermitLimit = RateLimitSettings.WritePermitLimit;

    if (int.TryParse(
        builder.Configuration[RateLimitSettings.WritePermitLimitConfigurationKey],
        out var configuredWritePermitLimit))
    {
        writePermitLimit = configuredWritePermitLimit;
    }

    if (writePermitLimit <= 0)
    {
        throw new InvalidOperationException(
            $"{RateLimitSettings.WritePermitLimitConfigurationKey} must be a positive integer.");
    }

    builder.Services.AddRateLimiter(options => RateLimitSettings.Configure(options, writePermitLimit));

    // CORS нужен только если браузерный клиент живёт на другом источнике. Список проверен
    // StartupSettings: wildcard запрещён, потому что политика разрешает credentials.
    if (startup.Cors.Enabled)
    {
        builder.Services.AddCors(options => options.AddPolicy(CorsSettings.PolicyName, policy => policy
            .WithOrigins(startup.Cors.AllowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials()));
    }

    var app = builder.Build();

    // Forwarded headers — первыми: от них зависят scheme, RemoteIpAddress и HTTPS-redirect.
    // Middleware не регистрируется, если прокси не настроен, поэтому заголовки от произвольного
    // клиента не принимаются.
    if (startup.ForwardedHeaders.Enabled)
    {
        app.UseForwardedHeaders(startup.ForwardedHeaders.ToOptions());
    }

    // Сжатие — сразу после forwarded headers и до обработчика исключений: оно должно обернуть
    // весь ответ, включая ProblemDetails и статические файлы Swagger UI.
    app.UseResponseCompression();

    // Журнал запросов — тоже до обработчика исключений: UseExceptionHandler повторно выполняет
    // конвейер, и middleware ниже него записал бы один запрос дважды.
    if (useSerilog)
    {
        app.UseAppRequestLogging();
    }

    // Configure the HTTP request pipeline.
    app.UseExceptionHandler();

    // Легаси-пути без сегмента версии (/api/bookings) переписываются на /api/v1/bookings,
    // пока клиенты не перейдут на явную версию. Стоит после журнала запросов: в лог попадает
    // URL, который клиент вызвал на самом деле, поэтому объём легаси-трафика измерим.
    app.UseLegacyApiRouteCompatibility();

    // Неподдерживаемая версия (/api/v2/...) отвергается 400 здесь, до маршрутизации
    // и до авторизации: иначе fallback-политика ответила бы 401, как на любой неизвестный путь.
    app.UseUnsupportedApiVersionGuard();

    // UseRouting вызывается явно, а не автоматически: автоподстановка ставит маршрутизацию
    // в самое начало конвейера, и переписанный путь до неё не дошёл бы — легаси-запросы
    // получали бы 401 от fallback-политики вместо своего обработчика.
    app.UseRouting();

    // Общий таймаут покрывает весь бизнес-путь: аутентификацию, rate limiter и контроллеры.
    // Health-эндпоинты выведены из него собственной политикой (см. MapAppHealthChecks).
    app.UseRequestTimeouts();

    if (!app.Environment.IsDevelopment())
    {
        app.UseHsts();
    }

    if (app.Environment.IsDevelopment())
    {
        // Fallback-политика закрывает всё, что не помечено явно, поэтому документ и UI
        // открываются анонимно — иначе Swagger не загрузится.
        // WithDocumentPerVersion: отдавать по /openapi/{version}.json документ своей версии,
        // а не единственный общий.
        app.MapOpenApi().WithDocumentPerVersion().AllowAnonymous();

        // Swagger UI: по документу на версию, свежая версия — первой (её UI и открывает).
        var apiDocumentNames = app.Services
            .GetRequiredService<IApiVersionDescriptionProvider>()
            .ApiVersionDescriptions
            .Select(description => description.GroupName);

        app.UseSwaggerUI(options =>
        {
            foreach (var documentName in apiDocumentNames.Reverse())
            {
                options.SwaggerEndpoint(
                    $"/openapi/{documentName}.json",
                    $"BarberSearch API {documentName}");
            }
        });
    }

    app.UseHttpsRedirection();

    if (startup.Cors.Enabled)
    {
        app.UseCors(CorsSettings.PolicyName);
    }

    app.UseAuthentication();
    app.UseAuthorization();

    // Лимитер — строго после аутентификации (R-53): ключ партиции записи — claim sub
    // (RateLimitSettings.WritePartitionKey), поэтому до UseAuthentication его нет. Перенос выше
    // auth сэкономил бы аутентификацию отбрасываемых запросов, но превратил бы лимит 30/мин
    // в общий на IP и сломал бы квоту на пользователя (R-22). Порядок зафиксирован
    // интеграционным тестом RateLimitOrderTests.
    app.UseRateLimiter();

    app.MapControllers();
    app.MapAppHealthChecks();

    app.Run();
}
catch (Exception exception)
{
    Log.Fatal(exception, "Application terminated unexpectedly");
    throw;
}
finally
{
    Log.CloseAndFlush();
}

/// <summary>
/// Тестовый вход: <c>WebApplicationFactory&lt;Program&gt;</c> поднимает этот же хост в памяти.
/// </summary>
public partial class Program
{
}
