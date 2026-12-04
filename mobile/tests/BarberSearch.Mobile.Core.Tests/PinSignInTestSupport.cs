using BarberSearch.Contracts.Auth.Login;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Auth.QuickSignIn;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Стенд входа по 4-значному коду: настоящие <see cref="TokenSession"/> и
/// <see cref="PinSignInService"/> над фейками портов.
/// </summary>
/// <remarks>
/// <para>
/// Настройки, устройство, API и хранилище пары подменены, потому что порты описывают платформу:
/// <c>SecureStorage</c> и HTTP в тестах Core недоступны. Пара в памяти проверяется настоящей
/// <see cref="TokenSession"/>, а не копией её поведения.
/// </para>
/// <para>
/// «Перезапуск приложения» — это новые <see cref="TokenSession"/> и
/// <see cref="PinSignInService"/> над теми же хранилищами: в режиме кода пара на диске не живёт,
/// поэтому после перезапуска сессии нет, а привязка устройства и настройки остались.
/// </para>
/// </remarks>
internal sealed class PinSignInRig
{
    /// <summary>
    /// Создаёт стенд с пустыми хранилищами: «свежая установка».
    /// </summary>
    public PinSignInRig()
    {
        Store = new FakePinTokenStore(PinSettings, BiometricSettings);
        Session = new TokenSession(Store);
        Service = new PinSignInService(
            Api,
            Devices,
            PinSettings,
            Session,
            Store,
            BiometricSettings,
            Api);
    }

    public FakePinSignInSettingsStore PinSettings { get; } = new();

    public FakeQuickSignInSettingsStore BiometricSettings { get; } = new();

    public FakePinDeviceStore Devices { get; } = new();

    public FakePinSignInApi Api { get; } = new();

    public FakePinTokenStore Store { get; }

    public TokenSession Session { get; }

    public PinSignInService Service { get; }

    /// <summary>
    /// Вход паролем: пара появляется в памяти и в обычном хранилище.
    /// </summary>
    public Task SignInAsync(string access = "access-1", string refresh = "refresh-1") =>
        Session.ApplyAsync(new TokenResponse(access, "Bearer", 900, refresh, 1_209_600));

    /// <summary>
    /// Включает код на стенде так, как это делает «Безопасность»: сначала вход, затем регистрация.
    /// </summary>
    public async Task EnableAsync(
        string pin = "1234",
        string email = "person@example.com",
        string? name = "Анна")
    {
        await SignInAsync().ConfigureAwait(false);
        await Service.EnableAsync(pin, email, name).ConfigureAwait(false);
    }

    /// <summary>
    /// Перезапуск приложения: новый сервис и новая сессия над теми же хранилищами.
    /// </summary>
    /// <remarks>
    /// <see cref="PinSignInService.RefreshAsync"/> обязателен: синхронные свойства сервиса
    /// отвечают по кэшу, и без чтения привязки <see cref="PinSignInService.HasBinding"/> ещё
    /// не видно.
    /// </remarks>
    public async Task<PinSignInRestart> RestartAsync()
    {
        var session = new TokenSession(Store);
        var service = new PinSignInService(
            Api,
            Devices,
            PinSettings,
            session,
            Store,
            BiometricSettings,
            Api);

        await service.RefreshAsync().ConfigureAwait(false);

        return new PinSignInRestart(session, service);
    }
}

/// <summary>
/// Перезапущенное приложение: сессия в памяти пуста, привязка и настройки прочитаны сервисом.
/// </summary>
internal sealed class PinSignInRestart : IDisposable
{
    public PinSignInRestart(TokenSession session, PinSignInService service)
    {
        Session = session;
        Service = service;
    }

    public TokenSession Session { get; }

    public PinSignInService Service { get; }

    public void Dispose() => Session.Dispose();
}

/// <summary>
/// Настройки входа по коду в памяти.
/// </summary>
internal sealed class FakePinSignInSettingsStore : IPinSignInSettingsStore
{
    public PinSignInSettings Settings { get; set; } = new();

    public int Writes { get; private set; }

    public PinSignInSettings Read() => Settings;

    public void Write(PinSignInSettings settings)
    {
        Settings = settings;
        Writes++;
    }
}

/// <summary>
/// Привязка устройства в памяти с управляемыми счётчиками.
/// </summary>
internal sealed class FakePinDeviceStore : IPinDeviceStore
{
    public PinDevice? Device { get; set; }

    public int ReadCalls { get; private set; }

    public int SaveCalls { get; private set; }

    public int ClearCalls { get; private set; }

    public Task<PinDevice?> ReadAsync(CancellationToken cancellationToken = default)
    {
        ReadCalls++;

        return Task.FromResult(Device);
    }

    public Task SaveAsync(PinDevice device, CancellationToken cancellationToken = default)
    {
        Device = device;
        SaveCalls++;

        return Task.CompletedTask;
    }

    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        Device = null;
        ClearCalls++;

        return Task.CompletedTask;
    }
}

/// <summary>
/// HTTP-порт входа по коду: заданные ответы, отказы и счётчики вызовов.
/// </summary>
/// <remarks>
/// Один фейк реализует оба порта, как и настоящий <c>PinSignInApi</c>: стенд передаёт его и
/// анонимным (<see cref="IPinSignInApi"/>), и авторизованным (<see cref="IPinDeviceApi"/>)
/// клиентом, чтобы смена кода проверялась тем же путём, что и в приложении.
/// </remarks>
internal sealed class FakePinSignInApi : IPinSignInApi, IPinDeviceApi
{
    public PinDevice RegisterDevice { get; set; } = new(
        "0192f5a4-0000-7000-8000-000000000001",
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=");

    public Exception? RegisterFailure { get; set; }

    public int RegisterCalls { get; private set; }

    public int RegisterChangeCalls { get; private set; }

    public string? LastRegisterPin { get; private set; }

    public PinDevice? LastRegisterDevice { get; private set; }

    public PinUnlockResult UnlockResult { get; set; } = new PinUnlockResult.Unavailable();

    public Exception? UnlockFailure { get; set; }

    /// <summary>
    /// Задерживает ответ проверки кода: тесту нужно увидеть состояние «проверяем», не полагаясь
    /// на скорость машины. <c>null</c> — ответ приходит сразу, как у настоящего сервера.
    /// </summary>
    public TaskCompletionSource? UnlockGate { get; set; }

    public int UnlockCalls { get; private set; }

    public PinDevice? LastUnlockDevice { get; private set; }

    public string? LastUnlockPin { get; private set; }

    public Exception? RevokeFailure { get; set; }

    public int RevokeCalls { get; private set; }

    public PinDevice? LastRevokeDevice { get; private set; }

    public Task<PinDevice> RegisterAsync(
        string pin,
        CancellationToken cancellationToken = default)
    {
        RegisterCalls++;
        LastRegisterPin = pin;
        LastRegisterDevice = null;

        return RegisterFailure is null
            ? Task.FromResult(RegisterDevice)
            : Task.FromException<PinDevice>(RegisterFailure);
    }

    public Task<PinDevice> RegisterAsync(
        PinDevice device,
        string pin,
        CancellationToken cancellationToken = default)
    {
        RegisterChangeCalls++;
        LastRegisterPin = pin;
        LastRegisterDevice = device;

        return RegisterFailure is null
            ? Task.FromResult(device)
            : Task.FromException<PinDevice>(RegisterFailure);
    }

    public Task<PinUnlockResult> UnlockAsync(
        PinDevice device,
        string pin,
        CancellationToken cancellationToken = default)
    {
        UnlockCalls++;
        LastUnlockDevice = device;
        LastUnlockPin = pin;

        if (UnlockGate is null)
        {
            return UnlockFailure is null
                ? Task.FromResult(UnlockResult)
                : Task.FromException<PinUnlockResult>(UnlockFailure);
        }

        var gate = UnlockGate;

        return AwaitGateAsync(gate);

        async Task<PinUnlockResult> AwaitGateAsync(TaskCompletionSource held)
        {
            await held.Task.ConfigureAwait(false);

            return UnlockFailure is null ? UnlockResult : throw UnlockFailure;
        }
    }

    public Task RevokeAsync(PinDevice device, CancellationToken cancellationToken = default)
    {
        RevokeCalls++;
        LastRevokeDevice = device;

        return RevokeFailure is null
            ? Task.CompletedTask
            : Task.FromException(RevokeFailure);
    }
}

/// <summary>
/// Хранилище пары в памяти, которое, как и настоящее, спрашивает
/// <see cref="QuickSignInStoragePolicy"/> перед чтением и записью.
/// </summary>
/// <remarks>
/// <see cref="ClearAsync"/> убирает только пару и блоб: привязка устройства живёт в отдельном
/// хранилище и переживает конец сессии (§5). Счётчик <see cref="SaveCalls"/> — доказательство,
/// что успешный <c>UnlockAsync</c> не пишет пару на диск.
/// </remarks>
internal sealed class FakePinTokenStore : ISealedTokenStore
{
    private readonly FakePinSignInSettingsStore _pinSettings;
    private readonly FakeQuickSignInSettingsStore _biometricSettings;

    public FakePinTokenStore(
        FakePinSignInSettingsStore pinSettings,
        FakeQuickSignInSettingsStore biometricSettings)
    {
        _pinSettings = pinSettings;
        _biometricSettings = biometricSettings;
    }

    public StoredTokens? Ordinary { get; set; }

    public StoredTokens? Sealed { get; set; }

    public SealedReadFailure LastReadFailure => SealedReadFailure.None;

    public bool HasSealedSession =>
        _biometricSettings.Settings.Enabled && Sealed is not null;

    public int ReadCalls { get; private set; }

    public int SaveCalls { get; private set; }

    public int SaveSealedCalls { get; private set; }

    public int ReadSealedCalls { get; private set; }

    public int ClearCalls { get; private set; }

    public int ClearStoredCalls { get; private set; }

    public int DeleteSealedCalls { get; private set; }

    public Task<StoredTokens?> ReadAsync(CancellationToken cancellationToken = default)
    {
        ReadCalls++;

        return Task.FromResult(
            Decide().Read == QuickSignInStorageMode.Ordinary ? Ordinary : null);
    }

    public Task SaveAsync(StoredTokens tokens, CancellationToken cancellationToken = default)
    {
        SaveCalls++;

        switch (Decide().Save)
        {
            case QuickSignInStorageMode.Ordinary:
                Ordinary = tokens;
                break;

            case QuickSignInStorageMode.Sealed:
                SaveSealedCalls++;
                Ordinary = null;
                Sealed = tokens;
                break;
        }

        return Task.CompletedTask;
    }

    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        ClearCalls++;

        return ClearStoredAsync(cancellationToken);
    }

    public Task ClearStoredAsync(CancellationToken cancellationToken = default)
    {
        ClearStoredCalls++;
        Ordinary = null;
        Sealed = null;

        return Task.CompletedTask;
    }

    public Task<bool> HasSealedSessionAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Sealed is not null);

    public Task<bool> SaveSealedAsync(
        StoredTokens tokens,
        CancellationToken cancellationToken = default)
    {
        SaveSealedCalls++;
        Ordinary = null;
        Sealed = tokens;

        return Task.FromResult(true);
    }

    public Task<StoredTokens?> ReadSealedAsync(
        string reason,
        CancellationToken cancellationToken = default)
    {
        ReadSealedCalls++;

        return Task.FromResult(Sealed);
    }

    public Task DeleteSealedAsync(CancellationToken cancellationToken = default)
    {
        DeleteSealedCalls++;
        Sealed = null;

        return Task.CompletedTask;
    }

    private QuickSignInStorageDecision Decide() =>
        QuickSignInStoragePolicy.Decide(
            _biometricSettings.Settings.Enabled,
            _pinSettings.Settings.Enabled);
}
