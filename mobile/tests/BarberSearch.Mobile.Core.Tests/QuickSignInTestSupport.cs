using BarberSearch.Contracts.Auth.Login;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Auth.QuickSignIn;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Общие фейки быстрого входа: политика проверяется на настоящем сервисе, а не на его копии.
/// </summary>
/// <remarks>
/// Фейки лежат в тестах, а не в Core: порты описывают платформу, и подменять её должен тест.
/// Один набор на несколько файлов — чтобы <c>ProfileViewModelTests</c>,
/// <c>SecurityViewModelTests</c> и <c>QuickSignInServiceTests</c> видели одинаковую семантику
/// «включено / запечатано / ключ потерян».
/// </remarks>
internal sealed class QuickSignInRig
{
    public QuickSignInRig()
    {
        Store = new FakeSealedTokenStore(Settings);
        Session = new TokenSession(Store);
        Service = new QuickSignInService(Store, Settings, Session, Keys);
    }

    public FakeQuickSignInSettingsStore Settings { get; } = new();

    public FakeSealedTokenStore Store { get; }

    public FakeSessionKeyProvider Keys { get; } = new();

    public TokenSession Session { get; }

    public QuickSignInService Service { get; }

    /// <summary>
    /// Заводит сессию так, как это делает вход паролем: пара появляется в памяти и в хранилище.
    /// </summary>
    public Task SignInAsync(string access = "access-1", string refresh = "refresh-1") =>
        Session.ApplyAsync(new TokenResponse(access, "Bearer", 900, refresh, 1_209_600));

    /// <summary>
    /// Включает быстрый вход на готовом стенде и возвращает сервис в этом состоянии.
    /// </summary>
    public async Task EnableAsync(string email = "person@example.com", string? name = "Анна")
    {
        await SignInAsync().ConfigureAwait(false);
        await Service.EnableAsync(email, name).ConfigureAwait(false);
    }

    /// <summary>
    /// Готовит состояние «включено, блоб на месте» без диалога: как после успешного включения.
    /// </summary>
    public void EnableWithoutDialog(
        string access = "access-1",
        string refresh = "refresh-1",
        string email = "person@example.com",
        string? name = "Анна")
    {
        Settings.Settings = new QuickSignInSettings
        {
            Enabled = true,
            Email = email,
            DisplayName = name,
        };

        Store.Sealed = new StoredTokens(access, refresh);
    }
}

/// <summary>
/// Настройки в памяти.
/// </summary>
internal sealed class FakeQuickSignInSettingsStore : IQuickSignInSettingsStore
{
    public QuickSignInSettings Settings { get; set; } = new();

    public int Writes { get; private set; }

    public QuickSignInSettings Read() => Settings;

    public void Write(QuickSignInSettings settings)
    {
        Settings = settings;
        Writes++;
    }
}

/// <summary>
/// Запомненный выбор режима в памяти: тест видит и запись, и момент её стирания.
/// </summary>
internal sealed class FakeQuickSignInIntentStore : IQuickSignInIntentStore
{
    public QuickSignInIntent? Intent { get; set; }

    public int Writes { get; private set; }

    public int Clears { get; private set; }

    public QuickSignInIntent? Read() => Intent;

    public void Write(QuickSignInIntent intent)
    {
        Intent = intent;
        Writes++;
    }

    public void Clear()
    {
        Intent = null;
        Clears++;
    }
}

/// <summary>
/// Платформенный ключ: управляемые исходы диалога и счётчики вызовов.
/// </summary>
internal sealed class FakeSessionKeyProvider : ISessionKeyProvider
{
    public BiometryKind Kind { get; set; } = BiometryKind.Fingerprint;

    public SessionKeyFailure LastFailure { get; private set; }

    public SessionKeyAvailability Availability { get; set; } = SessionKeyAvailability.Available;

    public byte[] Key { get; set; } = new byte[32];

    public bool HasUnlockedKey { get; set; } = true;

    public SessionKeyFailure ReadFailure { get; set; } = SessionKeyFailure.None;

    public bool CreateSucceeds { get; set; } = true;

    public SessionKeyFailure CreateFailure { get; set; } = SessionKeyFailure.Denied;

    public int CheckCalls { get; private set; }

    public int GetCalls { get; private set; }

    public int CreateCalls { get; private set; }

    /// <summary>
    /// Момент создания ключа: тесту нужен порядок «сначала сняли другой режим, потом создали
    /// ключ», поэтому хук зовётся до ответа, не полагаясь на скорость машины.
    /// </summary>
    public Action? OnCreateKey { get; set; }

    public int UnlockedCalls { get; private set; }

    public int DeleteCalls { get; private set; }

    public Task<SessionKeyAvailability> CheckAsync(CancellationToken cancellationToken = default)
    {
        CheckCalls++;

        return Task.FromResult(Availability);
    }

    public Task<byte[]?> GetKeyAsync(string reason, CancellationToken cancellationToken = default)
    {
        GetCalls++;

        if (HasUnlockedKey)
        {
            LastFailure = SessionKeyFailure.None;

            return Task.FromResult<byte[]?>(Key);
        }

        if (ReadFailure != SessionKeyFailure.None)
        {
            LastFailure = ReadFailure;

            return Task.FromResult<byte[]?>(null);
        }

        HasUnlockedKey = true;
        LastFailure = SessionKeyFailure.None;

        return Task.FromResult<byte[]?>(Key);
    }

    public Task<byte[]?> CreateKeyAsync(string reason, CancellationToken cancellationToken = default)
    {
        CreateCalls++;
        OnCreateKey?.Invoke();

        if (!CreateSucceeds)
        {
            LastFailure = CreateFailure;
            HasUnlockedKey = false;

            return Task.FromResult<byte[]?>(null);
        }

        Key = new byte[32];
        HasUnlockedKey = true;
        LastFailure = SessionKeyFailure.None;

        return Task.FromResult<byte[]?>(Key);
    }

    public Task<byte[]?> GetUnlockedKeyAsync(CancellationToken cancellationToken = default)
    {
        UnlockedCalls++;

        return Task.FromResult(HasUnlockedKey ? Key : null);
    }

    public Task DeleteKeyAsync(CancellationToken cancellationToken = default)
    {
        DeleteCalls++;
        HasUnlockedKey = false;
        LastFailure = SessionKeyFailure.None;

        return Task.CompletedTask;
    }
}

/// <summary>
/// Хранилище пары: обычное и запечатанное, с управляемым исходом чтения блоба.
/// </summary>
internal sealed class FakeSealedTokenStore : ISealedTokenStore
{
    private readonly FakeQuickSignInSettingsStore _settings;

    public FakeSealedTokenStore(FakeQuickSignInSettingsStore settings) => _settings = settings;

    public StoredTokens? Ordinary { get; set; }

    public StoredTokens? Sealed { get; set; }

    public SealedReadFailure ReadFailure { get; set; }

    public bool SaveSealedSucceeds { get; set; } = true;

    public int ReadCalls { get; private set; }

    public int ReadSealedCalls { get; private set; }

    public int SaveSealedCalls { get; private set; }

    public int DeleteSealedCalls { get; private set; }

    public int ClearCalls { get; private set; }

    public bool Enabled => _settings.Settings.Enabled;

    public bool HasSealedSession => Enabled && Sealed is not null;

    public SealedReadFailure LastReadFailure => ReadFailure;

    public Task<StoredTokens?> ReadAsync(CancellationToken cancellationToken = default)
    {
        ReadCalls++;

        return Task.FromResult(Enabled ? null : Ordinary);
    }

    public Task SaveAsync(StoredTokens tokens, CancellationToken cancellationToken = default)
    {
        if (!Enabled)
        {
            Ordinary = tokens;

            return Task.CompletedTask;
        }

        if (SaveSealedSucceeds)
        {
            Sealed = tokens;
            SaveSealedCalls++;
        }

        return Task.CompletedTask;
    }

    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        ClearCalls++;
        Ordinary = null;
        Sealed = null;

        return Task.CompletedTask;
    }

    public Task ClearStoredAsync(CancellationToken cancellationToken = default)
    {
        Ordinary = null;
        Sealed = null;

        return Task.CompletedTask;
    }

    public Task<bool> HasSealedSessionAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Sealed is not null);

    public Task<bool> SaveSealedAsync(StoredTokens tokens, CancellationToken cancellationToken = default)
    {
        SaveSealedCalls++;

        if (!SaveSealedSucceeds)
        {
            return Task.FromResult(false);
        }

        Sealed = tokens;

        // Как и настоящее хранилище: открытая пара с диска уходит вместе с запечатанной записью.
        Ordinary = null;

        return Task.FromResult(true);
    }

    public Task<StoredTokens?> ReadSealedAsync(string reason, CancellationToken cancellationToken = default)
    {
        ReadSealedCalls++;

        return Task.FromResult(ReadFailure == SealedReadFailure.None ? Sealed : null);
    }

    public Task DeleteSealedAsync(CancellationToken cancellationToken = default)
    {
        DeleteSealedCalls++;
        Sealed = null;
        ReadFailure = SealedReadFailure.None;

        return Task.CompletedTask;
    }
}

/// <summary>
/// Блоб в памяти; тест может испортить строку руками.
/// </summary>
internal sealed class FakeSealedBlobStore : ISealedBlobStore
{
    public string? Blob { get; set; }

    public int Sets { get; private set; }

    public int Removes { get; private set; }

    public Task<string?> GetAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Blob);

    public Task SetAsync(string blob, CancellationToken cancellationToken = default)
    {
        Blob = blob;
        Sets++;

        return Task.CompletedTask;
    }

    public Task RemoveAsync(CancellationToken cancellationToken = default)
    {
        Removes++;
        Blob = null;

        return Task.CompletedTask;
    }

    public Task<bool> ExistsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(Blob is not null);
}
