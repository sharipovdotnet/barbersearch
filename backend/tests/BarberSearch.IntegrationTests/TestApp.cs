using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Addresses;
using BarberSearch.Application.Notifications;
using BarberSearch.Application.Privacy;
using BarberSearch.Application.Push;
using BarberSearch.Contracts.Auth.Csrf;
using BarberSearch.Contracts.Auth.Login;
using BarberSearch.Contracts.Auth.Register;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.Users;
using BarberSearch.Infrastructure.Postgresql;
using BarberSearch.Web.Auth;
using BarberSearch.Web.Emails;
using BarberSearch.Web.Notifications;
using BarberSearch.Web.Push;
using BarberSearch.Web.Support;
using BarberSearch.Web.Sync;
using BarberSearch.Infrastructure.Storage;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Xunit;

namespace BarberSearch.IntegrationTests;

/// <summary>
/// Тестовый хост API: настоящий конвейер ASP.NET Core в памяти плюс отдельная база данных.
/// </summary>
/// <remarks>
/// Хост создаётся на каждый тест. Это не расточительность, а требование изоляции: rate limiter
/// живёт в памяти инстанса, а <c>TestServer</c> не заполняет <c>RemoteIpAddress</c>, поэтому все
/// запросы попадают в партицию <c>unknown</c> (auth — 10 запросов в минуту). Один общий хост
/// на весь прогон упёрся бы в этот лимит на втором-третьем сценарии.
/// <para>
/// Обязательные настройки (<c>ConnectionStrings:Postgres</c>, <c>Auth:SigningKey</c>,
/// <c>DataProtection:KeysPath</c>) фикстура выставляет переменными окружения до старта хоста:
/// в minimal hosting <c>WebApplication.CreateBuilder</c> читает конфигурацию раньше, чем
/// применяются <c>ConfigureAppConfiguration</c> из <c>WebApplicationFactory</c>, поэтому
/// in-memory источник там уже не виден <c>StartupSettings</c>. Окружение — <c>Testing</c>.
/// Провайдеры логирования очищаются: на Windows хост добавляет EventLog, а запись warning
/// в песочнице падает <c>Win32Exception (5)</c> и превращает первый запрос в <c>500</c>.
/// </para>
/// </remarks>
public sealed class TestApp : IAsyncDisposable
{
    /// <summary>
    /// Пароль тестовых пользователей: удовлетворяет политике (12+ символов, не из словаря).
    /// </summary>
    public const string Password = "Integration!Passw0rd";

    /// <summary>
    /// Ключ подписи JWT для тестового хоста: не короче 32 символов.
    /// </summary>
    public const string SigningKey = "barbersearch-integration-tests-signing-key-2026";

    /// <summary>
    /// JSON-настройки тестового клиента: enum'ы уходят именами, как их ждёт сервер
    /// (<c>JsonStringEnumConverter(allowIntegerValues: false)</c>, R-23).
    /// </summary>
    /// <remarks>
    /// <see cref="JsonSerializerDefaults.Web"/> сам по себе сериализует enum числом, а сервер
    /// числа запрещает. Поэтому запросы с доменными enum'ами (<c>CreateSalonRequest.Kind</c>)
    /// отправляются через <see cref="PostJsonAsync"/>, а не через <c>PostAsJsonAsync</c>.
    /// </remarks>
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>
    /// POST с телом, сериализованным как у настоящего клиента: enum'ы — строками.
    /// </summary>
    public static Task<HttpResponseMessage> PostJsonAsync(
        HttpClient client,
        string url,
        object body)
    {
        ArgumentNullException.ThrowIfNull(client);

        return client.PostAsync(url, JsonContent.Create(body, options: JsonOptions));
    }

    private readonly WebApplicationFactory<Program> _factory;

    private TestApp(
        WebApplicationFactory<Program> factory,
        HttpClient client,
        string storageRootPath)
    {
        _factory = factory;
        Client = client;
        StorageRootPath = storageRootPath;
    }

    /// <summary>
    /// HTTP-клиент хоста. Редиректы не выполняются: статус проверяется как есть.
    /// </summary>
    public HttpClient Client { get; }

    /// <summary>
    /// Уникальный временный корень хранилища фотографий этого тестового хоста.
    /// </summary>
    /// <remarks>
    /// Абсолютный путь передаётся переменной <c>Storage__RootPath</c> до старта хоста, поэтому
    /// тесты никогда не пишут в <c>App_Data</c> репозитория. Каталог удаляется в
    /// <see cref="DisposeAsync"/>; тест может проверить, что файл лёг именно здесь.
    /// </remarks>
    public string StorageRootPath { get; }

    /// <summary>
    /// Сервисы хоста — для сидирования через <c>ApplicationDbContext</c>.
    /// </summary>
    public IServiceProvider Services => _factory.Services;

    /// <summary>
    /// Новый клиент того же тестового хоста без заголовков <see cref="Client"/>.
    /// </summary>
    /// <remarks>
    /// Нужен анонимным запросам (вебхук Telegram) после того, как основной клиент вошёл
    /// под Bearer: заголовок <c>Authorization</c> принадлежит клиенту, а не хосту.
    /// </remarks>
    public HttpClient CreateClient()
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost")
        });
        client.Timeout = TimeSpan.FromSeconds(60);

        return client;
    }

    /// <summary>
    /// Настройки, без которых тестовый хост не получает письма: воркер outbox включён,
    /// но тикает раз в час — письма в тестах доставляет явный
    /// <see cref="RunEmailDispatchAsync"/>, а не фоновый таймер.
    /// </summary>
    /// <remarks>
    /// Тест может переопределить любую настройку через аргумент <c>configuration</c>
    /// (например, выключить воркер, чтобы проверить, что строки остаются в таблице).
    /// </remarks>
    private static readonly Dictionary<string, string?> EmailOutboxDefaults = new(StringComparer.Ordinal)
    {
        ["EmailOutbox__Enabled"] = "true",
        ["EmailOutbox__IntervalSeconds"] = "3600"
    };

    /// <summary>
    /// Перец к 4-значному коду входа: приложение без него не стартует, поэтому тестовый хост
    /// получает его по умолчанию.
    /// </summary>
    /// <remarks>
    /// Значение — тестовое и в репозитории секретом не является. Тест «без перца хост
    /// не стартует» перекрывает его пустой строкой через аргумент <c>configuration</c>.
    /// </remarks>
    private const string PIN_PEPPER = "integration-test-pin-pepper-0123456789";

    /// <summary>
    /// Очищает базу и поднимает новый хост с собственной конфигурацией.
    /// </summary>
    /// <remarks>
    /// <paramref name="configuration"/> задаёт переменные окружения до создания хоста:
    /// minimal hosting читает конфигурацию в <c>WebApplication.CreateBuilder</c>, поэтому
    /// <c>Reminders__Enabled</c> и <c>Telegram__*</c> должны быть видны уже там. Переменные
    /// восстанавливаются сразу после старта — конфигурация к этому моменту снята в память.
    /// <para>
    /// <paramref name="timeProvider"/> и <paramref name="telegramSender"/> заменяют
    /// регистрации Web: тестам нужно двигать «сейчас» и перехватывать сообщения, не
    /// отправляя их в настоящий Telegram. <paramref name="addressSuggestionsProvider"/>
    /// подменяет порт подсказок адреса, чтобы тесты не ходили в DaData и могли видеть
    /// дошедший до провайдера запрос.
    /// </para>
    /// </remarks>
    public static async Task<TestApp> StartAsync(
        PostgresFixture database,
        IReadOnlyDictionary<string, string?>? configuration = null,
        TimeProvider? timeProvider = null,
        ITelegramSender? telegramSender = null,
        IEmailSender? emailSender = null,
        IPushSender? pushSender = null,
        IAddressSuggestionsProvider? addressSuggestionsProvider = null)
    {
        ArgumentNullException.ThrowIfNull(database);

        await database.ResetAsync();

        var previousEnvironment = new Dictionary<string, string?>(StringComparer.Ordinal);

        // Хранилище фотографий изолировано на каждый хост: уникальный абсолютный каталог
        // в %TEMP% вместо относительного App_Data/photos внутри дерева репозитория.
        var storageRootPath = Path.Combine(
            Path.GetTempPath(),
            "barbersearch-integration-photos",
            Guid.NewGuid().ToString("N"));

        // Сначала значения по умолчанию для outbox, затем конфигурация теста: она важнее.
        // Перец кода входа обязателен для старта хоста, поэтому он тоже в значениях по умолчанию.
        var effectiveConfiguration = new Dictionary<string, string?>(EmailOutboxDefaults, StringComparer.Ordinal)
        {
            ["Storage__RootPath"] = storageRootPath,
            ["App__PinPepper"] = PIN_PEPPER
        };

        if (configuration is not null)
        {
            foreach (var (name, value) in configuration)
            {
                effectiveConfiguration[name] = value;
            }
        }

        foreach (var (name, value) in effectiveConfiguration)
        {
            previousEnvironment[name] = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
        }

        try
        {
            var factory = new IntegrationWebApplicationFactory(
                timeProvider,
                telegramSender,
                emailSender,
                pushSender,
                addressSuggestionsProvider);

            var client = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                BaseAddress = new Uri("http://localhost")
            });
            client.Timeout = TimeSpan.FromSeconds(60);

            // R-50: стартовая уборка refresh-токенов идёт параллельно запуску хоста. Ждём её
            // завершения, иначе DELETE может забрать строки, засеянные тестом, раньше, чем тест
            // вызовет CleanupOnceAsync, и проверка счётчика станет флейкой.
            var cleanup = factory.Services.GetRequiredService<RefreshTokenCleanupService>();
            await cleanup.InitialCleanupCompleted.WaitAsync(TimeSpan.FromSeconds(30));

            // Тот же порядок для воркера напоминаний: стартовый тик не должен гоняться
            // с настройками, которые тест сидирует сразу после старта.
            var reminders = factory.Services.GetRequiredService<ReminderDispatchService>();
            await reminders.InitialTickCompleted.WaitAsync(TimeSpan.FromSeconds(30));

            // Тот же порядок для воркера outbox: стартовый тик идёт параллельно запуску хоста.
            var emails = factory.Services.GetRequiredService<EmailDispatchService>();
            await emails.InitialTickCompleted.WaitAsync(TimeSpan.FromSeconds(30));

            // И для push-воркера: стартовый тик не должен гоняться с токенами,
            // которые тест сидирует сразу после старта.
            var push = factory.Services.GetRequiredService<PushDispatchService>();
            await push.InitialTickCompleted.WaitAsync(TimeSpan.FromSeconds(30));

            // Уборка токенов подтверждения email тоже идёт сразу на старте: DELETE не должен
            // гоняться со строками, которые тест сидирует после старта хоста.
            var emailCleanup = factory.Services
                .GetRequiredService<EmailVerificationTokenCleanupService>();
            await emailCleanup.InitialCleanupCompleted.WaitAsync(TimeSpan.FromSeconds(30));

            // Уборка токенов сброса пароля — тот же стартовый прогон и тот же риск гонки.
            var passwordResetCleanup = factory.Services
                .GetRequiredService<PasswordResetTokenCleanupService>();
            await passwordResetCleanup.InitialCleanupCompleted.WaitAsync(TimeSpan.FromSeconds(30));

            // Уборка токенов смены email — тот же стартовый прогон и тот же риск гонки.
            var emailChangeCleanup = factory.Services
                .GetRequiredService<EmailChangeTokenCleanupService>();
            await emailChangeCleanup.InitialCleanupCompleted.WaitAsync(TimeSpan.FromSeconds(30));

            // Уборка закрытых обращений поддержки по ретенции тоже идёт сразу на старте:
            // DELETE не должен гоняться со строками, которые тест сидирует после старта хоста.
            var supportCleanup = factory.Services
                .GetRequiredService<SupportRequestCleanupService>();
            await supportCleanup.InitialCleanupCompleted.WaitAsync(TimeSpan.FromSeconds(30));

            // Очистка tombstone по ретенции тоже идёт сразу на старте: DELETE не должен
            // гоняться со строками, которые тест сидирует после старта хоста.
            var syncTombstoneCleanup = factory.Services
                .GetRequiredService<SyncTombstoneCleanupService>();
            await syncTombstoneCleanup.InitialCleanupCompleted.WaitAsync(TimeSpan.FromSeconds(30));

            // Старт создал каталог хранилища — проверяем, что это временный путь, а не
            // App_Data репозитория: иначе прогон оставлял бы файлы в рабочем дереве.
            AssertStorageIsIsolated(factory, storageRootPath);

            return new TestApp(factory, client, storageRootPath);
        }
        finally
        {
            foreach (var (name, value) in previousEnvironment)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }
    }

    /// <summary>
    /// Настройка тестового хоста: окружение <c>Testing</c> и чистые провайдеры логирования.
    /// </summary>
    private sealed class IntegrationWebApplicationFactory : WebApplicationFactory<Program>
    {
        private readonly TimeProvider? _timeProvider;
        private readonly ITelegramSender? _telegramSender;
        private readonly IEmailSender? _emailSender;
        private readonly IPushSender? _pushSender;
        private readonly IAddressSuggestionsProvider? _addressSuggestionsProvider;

        public IntegrationWebApplicationFactory(
            TimeProvider? timeProvider,
            ITelegramSender? telegramSender,
            IEmailSender? emailSender,
            IPushSender? pushSender,
            IAddressSuggestionsProvider? addressSuggestionsProvider)
        {
            _timeProvider = timeProvider;
            _telegramSender = telegramSender;
            _emailSender = emailSender;
            _pushSender = pushSender;
            _addressSuggestionsProvider = addressSuggestionsProvider;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            ArgumentNullException.ThrowIfNull(builder);

            builder.UseEnvironment("Testing");

            // EventLog на Windows падает в песочнице на первой же warning-записи (AGENT.md §5.2).
            // ClearProviders убирает и его, и консоль: вывод тестов остаётся чистым.
            builder.ConfigureLogging(logging => logging.ClearProviders());

            // ConfigureTestServices выполняется после регистраций приложения, поэтому
            // RemoveAll действительно снимает настоящие TimeProvider и ITelegramSender.
            builder.ConfigureTestServices(services =>
            {
                if (_timeProvider is not null)
                {
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton(_timeProvider);
                }

                if (_telegramSender is not null)
                {
                    services.RemoveAll<ITelegramSender>();
                    services.AddSingleton(_telegramSender);
                }

                if (_emailSender is not null)
                {
                    services.RemoveAll<IEmailSender>();
                    services.AddSingleton(_emailSender);

                    // Готовность почты — тот же экземпляр: иначе обработчики увидели бы
                    // настоящий (ненастроенный) SmtpEmailSender и отвечали бы 409.
                    if (_emailSender is IEmailSenderAvailability availability)
                    {
                        services.RemoveAll<IEmailSenderAvailability>();
                        services.AddSingleton(availability);
                    }
                }

                if (_pushSender is not null)
                {
                    services.RemoveAll<IPushSender>();
                    services.AddSingleton(_pushSender);
                }

                if (_addressSuggestionsProvider is not null)
                {
                    // Подсказки адреса — внешний платный провайдер: тест подставляет порт,
                    // чтобы не ходить в сеть и видеть запрос, дошедший до адаптера.
                    services.RemoveAll<IAddressSuggestionsProvider>();
                    services.AddSingleton(_addressSuggestionsProvider);
                }
            });
        }
    }

    /// <summary>
    /// Проверяет изоляцию хранилища фотографий: каталог создан на старте, а путь не совпадает
    /// с <c>App_Data/photos</c> внутри content root репозитория.
    /// </summary>
    /// <param name="factory">Уже запущенный тестовый хост.</param>
    /// <param name="storageRootPath">Абсолютный путь, переданный в <c>Storage__RootPath</c>.</param>
    private static void AssertStorageIsIsolated(
        WebApplicationFactory<Program> factory,
        string storageRootPath)
    {
        var environment = factory.Services.GetRequiredService<IWebHostEnvironment>();

        var defaultStorageRoot = Path.GetFullPath(
            Path.Combine(environment.ContentRootPath, PhotoStorageOptions.DEFAULT_ROOT_PATH));

        if (PathsEqual(defaultStorageRoot, storageRootPath))
        {
            throw new InvalidOperationException(
                "Integration tests must not use the repository App_Data directory "
                + "for photo storage.");
        }

        // PhotoStorageOptions.FromConfiguration создаёт каталог при старте: отсутствие
        // каталога означало бы, что настройка не дошла до хоста и загрузка упадёт позже.
        if (!Directory.Exists(storageRootPath))
        {
            throw new InvalidOperationException(
                "The photo storage directory was not created at host startup.");
        }
    }

    private static bool PathsEqual(string left, string right)
        => string.Equals(
            Path.GetFullPath(left),
            Path.GetFullPath(right),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Создаёт пользователя через доменную фабрику и сохраняет его.
    /// </summary>
    public async Task<User> CreateUserAsync(
        string email,
        UserRole role = UserRole.Customer,
        string password = Password,
        DateTimeOffset? emailVerificationDeadline = null,
        string? telegramUsername = null)
    {
        // Профиль обязан иметь хотя бы одно имя мессенджера при обновлении; сидируем
        // Telegram-имя по умолчанию, чтобы тесты правки профиля не зависели от него.
        telegramUsername ??= "tg_" + Guid.NewGuid().ToString("N")[..12];

        var hasher = new PasswordHasher<User>();
        var created = User.Create(
            email,
            hasher.HashPassword(null!, password),
            "Integration",
            "Test",
            role,
            emailVerificationDeadline: emailVerificationDeadline,
            telegramUsername: telegramUsername);

        if (created.IsFailure)
        {
            throw new InvalidOperationException(
                $"Cannot seed user '{email}': {string.Join("; ", created.Error.Errors.Select(error => error.Code))}");
        }

        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.Users.Add(created.Value);
        await db.SaveChangesAsync();

        return created.Value;
    }

    /// <summary>
    /// Регистрирует пользователя через публичный эндпоинт.
    /// </summary>
    /// <remarks>
    /// Согласие передаётся действующей редакцией Политики: без него публичная регистрация
    /// отвечает <c>400 auth.register.consentRequired</c>. Сам контракт согласия проверяет
    /// <c>RegistrationConsentTests</c>, где литерал редакции зафиксирован отдельно.
    /// </remarks>
    public async Task<Guid> RegisterAsync(string email, string password = Password)
    {
        using var response = await Client.PostAsJsonAsync(
            "api/auth/register",
            new RegisterRequest(email, password, "Integration", "Test", PrivacyPolicy.Version));

        Assert.Equal(System.Net.HttpStatusCode.Created, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<CreatedResourceResponse>();
        Assert.NotNull(body);

        return body.Id;
    }

    /// <summary>
    /// Входит через <c>POST api/auth/login</c> и возвращает bearer-токен и refresh-токен.
    /// </summary>
    public async Task<TokenResponse> LoginAsync(string email, string password = Password)
    {
        using var response = await Client.PostAsJsonAsync(
            "api/auth/login",
            new LoginRequest(email, password));

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<TokenResponse>();
        Assert.NotNull(body);

        return body;
    }

    /// <summary>
    /// Вход и заголовок <c>Authorization: Bearer …</c> на этом же клиенте.
    /// </summary>
    public async Task AuthenticateAsync(string email, string password = Password)
    {
        var tokens = await LoginAsync(email, password);
        Client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", tokens.AccessToken);
    }

    /// <summary>
    /// Браузерная сессия: отдельный клиент с cookie-контейнером и свежим antiforgery-токеном.
    /// </summary>
    /// <remarks>
    /// Базовый адрес — <c>https://localhost</c>: в <c>Testing</c> все cookie <c>Secure</c>, и
    /// контейнер не отправил бы их обратно по http. TLS <c>TestServer</c> не терминирует —
    /// схема нужна только для <c>Request.IsHttps</c> и решений cookie-контейнера.
    /// <para>
    /// Токен берётся повторно **после** входа: antiforgery-токен привязан к личности, и
    /// анонимный токен на первой мутации дал бы <c>400 auth.csrf.invalid</c>.
    /// </para>
    /// </remarks>
    public async Task<CookieSession> SignInWithCookieAsync(
        string email,
        bool rememberMe = false,
        string password = Password)
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost")
        });
        client.Timeout = TimeSpan.FromSeconds(60);

        var loginToken = await GetCsrfTokenAsync(client);

        using (var loginRequest = new HttpRequestMessage(HttpMethod.Post, "api/auth/login/cookie")
        {
            Content = JsonContent.Create(new LoginRequest(email, password, rememberMe))
        })
        {
            loginRequest.Headers.Add(AuthConstants.CSRF_HEADER_NAME, loginToken);

            using var loginResponse = await client.SendAsync(loginRequest);

            if (loginResponse.StatusCode != HttpStatusCode.NoContent)
            {
                var detail = await loginResponse.Content.ReadAsStringAsync();
                client.Dispose();

                throw new InvalidOperationException(
                    $"Cookie sign-in for '{email}' failed: {loginResponse.StatusCode} {detail}");
            }
        }

        var csrfToken = await GetCsrfTokenAsync(client);

        return new CookieSession(client, csrfToken);
    }

    /// <summary>
    /// Выдаёт antiforgery-токен для cookie-контейнера клиента (и ставит его cookie).
    /// </summary>
    public static async Task<string> GetCsrfTokenAsync(HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);

        using var response = await client.GetAsync("api/auth/csrf");

        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new InvalidOperationException(
                $"GET api/auth/csrf failed: {response.StatusCode}");
        }

        var body = await response.Content.ReadFromJsonAsync<CsrfResponse>();

        if (body is null || string.IsNullOrWhiteSpace(body.Token))
        {
            throw new InvalidOperationException("GET api/auth/csrf returned an empty token.");
        }

        return body.Token;
    }

    /// <summary>
    /// Прогоняет один тик диспетчера outbox: тест получает письма без ожидания таймера.
    /// </summary>
    /// <remarks>
    /// Воркер в тестовом хосте тикает раз в час (<see cref="EmailOutboxDefaults"/>), поэтому
    /// письмо появляется у <see cref="CapturingEmailSender"/> только после явного тика.
    /// При <c>EmailOutbox:Enabled=false</c> тик ничего не делает.
    /// </remarks>
    public async Task<EmailTickResult> RunEmailDispatchAsync()
    {
        var service = Services.GetRequiredService<EmailDispatchService>();

        return await service.RunTickAsync(CancellationToken.None);
    }

    /// <summary>
    /// Прогоняет один тик push-воркера: тест получает push без ожидания таймера.
    /// </summary>
    /// <remarks>
    /// В тестовом хосте интервал — час (<c>Push__IntervalSeconds=3600</c>), поэтому строка
    /// появляется у <see cref="CapturingPushSender"/> только после явного тика. При
    /// <c>Push:Enabled=false</c> тик ничего не делает.
    /// </remarks>
    public async Task<PushTickResult> RunPushTickAsync()
    {
        var service = Services.GetRequiredService<PushDispatchService>();

        return await service.RunTickAsync(CancellationToken.None);
    }

    /// <summary>
    /// Прогоняет один прогон уборки закрытых обращений поддержки без ожидания таймера.
    /// </summary>
    public async Task<int> RunSupportCleanupAsync()
    {
        var service = Services.GetRequiredService<SupportRequestCleanupService>();

        return await service.CleanupOnceAsync(CancellationToken.None);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _factory.DisposeAsync();

        // Временный корень хранилища удаляется после остановки хоста: открытых файлов
        // к этому моменту нет, а файлы-сироты не должны копиться между прогонами.
        TryDeleteStorageDirectory();
    }

    /// <summary>
    /// Удаляет временный каталог хранилища; ошибка файловой системы не валит тест.
    /// </summary>
    private void TryDeleteStorageDirectory()
    {
        try
        {
            if (Directory.Exists(StorageRootPath))
            {
                Directory.Delete(StorageRootPath, recursive: true);
            }
        }
        catch (IOException)
        {
            // Временный каталог — не предмет проверки.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
