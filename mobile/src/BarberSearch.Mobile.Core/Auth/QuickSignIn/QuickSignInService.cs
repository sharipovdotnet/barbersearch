using BarberSearch.Mobile.Core.Formatting;

namespace BarberSearch.Mobile.Core.Auth.QuickSignIn;

/// <summary>
/// Единственная точка правды о быстром входе по биометрии.
/// </summary>
/// <remarks>
/// <para>
/// Синглтон: настройки, счётчик неудач и состояние привязки должны быть одни на приложение,
/// иначе «Безопасность» и «Профиль» показывали бы разное. Сервис не знает про MAUI — только
/// порты, поэтому политика попыток и запечатывание проверяются обычным xunit.
/// </para>
/// <para>
/// Пока сессия запечатана, <see cref="TokenSession.IsAuthenticated"/> равен <c>false</c>:
/// запечатанная пара не читается хранилищем, и приложение ведёт себя как «не вошёл». Ни один
/// фоновый путь не показывает системный диалог: подтверждение просят ровно три действия —
/// включить, выключить, войти.
/// </para>
/// </remarks>
public sealed class QuickSignInService
{
    private readonly ISealedTokenStore _sealedStore;
    private readonly IQuickSignInSettingsStore _settingsStore;
    private readonly TokenSession _session;
    private readonly ISessionKeyProvider _keyProvider;

    private QuickSignInSettings _settings;
    private bool _sealedBlobExists;
    private string? _unlockError;

    /// <summary>
    /// Создаёт сервис над хранилищами и сессией.
    /// </summary>
    /// <param name="sealedStore">Хранилище пары, умеющее её запечатывать.</param>
    /// <param name="settingsStore">Настройки быстрого входа.</param>
    /// <param name="session">Сессия в памяти.</param>
    /// <param name="keyProvider">Платформенный ключ.</param>
    public QuickSignInService(
        ISealedTokenStore sealedStore,
        IQuickSignInSettingsStore settingsStore,
        TokenSession session,
        ISessionKeyProvider keyProvider)
    {
        ArgumentNullException.ThrowIfNull(sealedStore);
        ArgumentNullException.ThrowIfNull(settingsStore);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(keyProvider);

        _sealedStore = sealedStore;
        _settingsStore = settingsStore;
        _session = session;
        _keyProvider = keyProvider;
        _settings = settingsStore.Read();

        // Успешный вход паролем снимает объяснение «отключено после трёх попыток» и обнуляет
        // счётчик: правило живёт до следующего успеха, а не до конца жизни настроек.
        _session.SessionStarted += OnSessionStarted;

        // Любой ClearAsync уничтожает блоб через хранилище (инвариант 8), поэтому кэш
        // «привязка жива» обязан умереть вместе с сессией: иначе экран показал бы карточку
        // быстрого входа, которого уже нет на диске.
        _session.SessionEnded += OnSessionEnded;
    }

    /// <summary>
    /// Быстрый вход включён человеком.
    /// </summary>
    public bool IsEnabled => _settings.Enabled;

    /// <summary>
    /// Привязка жива: включено и блоб на месте.
    /// </summary>
    public bool HasSealedSession => _settings.Enabled && _sealedBlobExists;

    /// <summary>
    /// Email из настроек — подставляется в форму входа до разблокировки.
    /// </summary>
    public string? HintEmail => _settings.Email;

    /// <summary>
    /// Имя из настроек — подпись карточки на «Профиле» до разблокировки.
    /// </summary>
    public string? HintName => _settings.DisplayName;

    /// <summary>
    /// Сколько подтверждений ещё можно сделать до уничтожения привязки.
    /// </summary>
    public int AttemptsLeft => Math.Max(0, QuickSignInPolicy.MaxAttempts - _settings.FailedAttempts);

    /// <summary>
    /// Привязка уничтожена политикой трёх попыток: форма входа объясняет это человеку.
    /// </summary>
    public bool BlockedNotice => _settings.BlockedNotice;

    /// <summary>
    /// Какой биометрией подтверждает этот телефон.
    /// </summary>
    public BiometryKind Biometry => _keyProvider.Kind;

    /// <summary>
    /// Объяснение последней неудачной разблокировки или <c>null</c>.
    /// </summary>
    /// <remarks>
    /// Строку показывает карточка «Профиля»; <see cref="UnlockAsync"/> обнуляет её в начале
    /// каждой попытки, чтобы отказ прошлого раза не висел над новым.
    /// </remarks>
    public string? UnlockError => _unlockError;

    /// <summary>
    /// Перечитывает настройки и блоб и вычищает мусорные состояния.
    /// </summary>
    /// <remarks>
    /// «Включено, а блоба нет» и «блоб есть, а выключено» — не состояния, а мусор после сбоя
    /// записи. Первое считается «не привязано» (человек входит по паролю), второе — удалением
    /// блоба, который уже некому открыть.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        _settings = _settingsStore.Read();
        _sealedBlobExists = await _sealedStore.HasSealedSessionAsync(cancellationToken)
            .ConfigureAwait(false);

        if (_settings.Enabled && !_sealedBlobExists)
        {
            _settings = _settings with { Enabled = false, FailedAttempts = 0 };
            _settingsStore.Write(_settings);
        }
        else if (_sealedBlobExists && !_settings.Enabled)
        {
            await _sealedStore.DeleteSealedAsync(cancellationToken).ConfigureAwait(false);
            _sealedBlobExists = false;
        }
    }

    /// <summary>
    /// Проверяет, можно ли сейчас подтвердить личность, — без системного диалога.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Готовность платформы.</returns>
    public Task<SessionKeyAvailability> GetAvailabilityAsync(
        CancellationToken cancellationToken = default) =>
        _keyProvider.CheckAsync(cancellationToken);

    /// <summary>
    /// Включает быстрый вход: диалог, новый ключ, запечатанная пара, настройки.
    /// </summary>
    /// <remarks>
    /// Неудача диалога не пишет настроек вообще: «включено» без ключа было бы флагом, который
    /// врёт. Включать можно только из аккаунта — пару неоткуда взять без входа.
    /// </remarks>
    /// <param name="email">Email из аккаунта.</param>
    /// <param name="displayName">Имя из аккаунта.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns><c>true</c>, если быстрый вход включён.</returns>
    public async Task<bool> EnableAsync(
        string email,
        string? displayName,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return false;
        }

        if (!await _session.IsAuthenticatedAsync(cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        var availability = await GetAvailabilityAsync(cancellationToken).ConfigureAwait(false);

        if (availability != SessionKeyAvailability.Available)
        {
            return false;
        }

        var key = await _keyProvider.CreateKeyAsync(QuickSignInText.EnableReason, cancellationToken)
            .ConfigureAwait(false);

        if (key is null)
        {
            return false;
        }

        var accessToken = _session.AccessToken;
        var refreshToken = _session.RefreshToken;

        if (string.IsNullOrEmpty(accessToken) || string.IsNullOrEmpty(refreshToken))
        {
            return false;
        }

        var tokens = new StoredTokens(accessToken, refreshToken);

        if (!await _sealedStore.SaveSealedAsync(tokens, cancellationToken).ConfigureAwait(false))
        {
            await _sealedStore.DeleteSealedAsync(cancellationToken).ConfigureAwait(false);
            _sealedBlobExists = false;

            return false;
        }

        _settings = new QuickSignInSettings
        {
            Enabled = true,
            Email = email.Trim(),
            DisplayName = displayName?.Trim(),
            FailedAttempts = 0,
            BlockedNotice = false,
        };

        _settingsStore.Write(_settings);
        _sealedBlobExists = true;
        _unlockError = null;

        return true;
    }

    /// <summary>
    /// Выключает быстрый вход, возвращая пару в обычное хранилище.
    /// </summary>
    /// <remarks>
    /// Пару сначала читают и только потом выключают: иначе выключение стирало бы сессию, и
    /// человек входил бы заново без всякой причины. Поэтому отказ человека при чтении отменяет
    /// и выключение. Мёртвый блоб — исключение: снимать привязку всё равно надо, иначе она
    /// останется на диске навсегда.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns><c>true</c>, если быстрый вход выключен.</returns>
    public async Task<bool> DisableAsync(CancellationToken cancellationToken = default)
    {
        if (!HasSealedSession)
        {
            await RefreshAsync(cancellationToken).ConfigureAwait(false);

            return false;
        }

        var tokens = await _sealedStore.ReadSealedAsync(QuickSignInText.UnlockReason, cancellationToken)
            .ConfigureAwait(false);

        if (tokens is null)
        {
            if (_sealedStore.LastReadFailure is SealedReadFailure.Denied or SealedReadFailure.Unavailable)
            {
                return false;
            }

            await DropBindingAsync(cancellationToken).ConfigureAwait(false);

            return true;
        }

        // Настройки — вперёд пары: хранилище решает, куда писать, по включённому флагу.
        _settings = _settings with { Enabled = false, FailedAttempts = 0 };
        _settingsStore.Write(_settings);

        await _sealedStore.SaveAsync(tokens, cancellationToken).ConfigureAwait(false);
        await _sealedStore.DeleteSealedAsync(cancellationToken).ConfigureAwait(false);

        _sealedBlobExists = false;
        _unlockError = null;

        return true;
    }

    /// <summary>
    /// Разблокирует сессию: диалог, распечатанная пара, вход.
    /// </summary>
    /// <remarks>
    /// Неудача считается по политике трёх: неверный отпечаток и системный локаут тратят
    /// попытку, отказ и системная отмена — нет. Третья неудача уничтожает привязку и оставляет
    /// форму входа с объяснением.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns><c>true</c>, если сессия разблокирована.</returns>
    public async Task<bool> UnlockAsync(CancellationToken cancellationToken = default)
    {
        _unlockError = null;

        if (!HasSealedSession)
        {
            return false;
        }

        var tokens = await _sealedStore.ReadSealedAsync(QuickSignInText.UnlockReason, cancellationToken)
            .ConfigureAwait(false);

        if (tokens is not null)
        {
            await _session.AdoptAsync(tokens, cancellationToken).ConfigureAwait(false);

            _settings = _settings with { FailedAttempts = 0 };
            _settingsStore.Write(_settings);

            return true;
        }

        switch (_sealedStore.LastReadFailure)
        {
            case SealedReadFailure.Failed:
            case SealedReadFailure.LockedOut:
                await CountFailureAsync(
                    _sealedStore.LastReadFailure == SealedReadFailure.LockedOut,
                    cancellationToken).ConfigureAwait(false);
                break;

            case SealedReadFailure.Invalidated:
            case SealedReadFailure.Corrupt:
                await DropBindingAsync(cancellationToken).ConfigureAwait(false);
                _unlockError = QuickSignInText.Invalidated;
                break;

            case SealedReadFailure.Missing:
                await RefreshAsync(cancellationToken).ConfigureAwait(false);
                break;

            default:
                // Denied и Unavailable: блоб и счётчик остаются как есть.
                break;
        }

        return false;
    }

    /// <summary>
    /// Забывает привязку: «Войти по паролю» и выход.
    /// </summary>
    /// <remarks>
    /// <see cref="TokenSession"/> не трогается: в памяти пары и нет (пока блоб запечатан), а
    /// выход гасит сессию сам через <see cref="TokenSession.ClearAsync"/>.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task ForgetAsync(CancellationToken cancellationToken = default)
    {
        await _sealedStore.DeleteSealedAsync(cancellationToken).ConfigureAwait(false);

        _sealedBlobExists = false;
        _unlockError = null;
        _settings = new QuickSignInSettings();
        _settingsStore.Write(_settings);
    }

    /// <summary>
    /// Снимает привязку, оставляя человека на форме входа.
    /// </summary>
    private async Task DropBindingAsync(CancellationToken cancellationToken)
    {
        await _sealedStore.DeleteSealedAsync(cancellationToken).ConfigureAwait(false);

        _sealedBlobExists = false;
        _settings = _settings with { Enabled = false, FailedAttempts = 0 };
        _settingsStore.Write(_settings);
    }

    /// <summary>
    /// Тратит попытку и уничтожает привязку на третьей.
    /// </summary>
    private async Task CountFailureAsync(bool lockedOut, CancellationToken cancellationToken)
    {
        var attempts = _settings.FailedAttempts + 1;

        if (attempts >= QuickSignInPolicy.MaxAttempts)
        {
            await _sealedStore.DeleteSealedAsync(cancellationToken).ConfigureAwait(false);

            _sealedBlobExists = false;
            _unlockError = null;
            _settings = _settings with
            {
                Enabled = false,
                FailedAttempts = 0,
                BlockedNotice = true,
            };

            _settingsStore.Write(_settings);

            return;
        }

        _settings = _settings with { FailedAttempts = attempts };
        _settingsStore.Write(_settings);

        _unlockError = lockedOut
            ? QuickSignInText.LockedOut
            : $"{QuickSignInText.UnlockFailed} {QuickSignInText.AttemptsLeft(AttemptsLeft)}";
    }

    /// <summary>
    /// Успешный вход снимает объяснение блокировки.
    /// </summary>
    private void OnSessionStarted(object? sender, EventArgs e)
    {
        if (_settings.FailedAttempts == 0 && !_settings.BlockedNotice)
        {
            return;
        }

        _settings = _settings with { FailedAttempts = 0, BlockedNotice = false };
        _settingsStore.Write(_settings);
    }

    /// <summary>
    /// Конец сессии стирает блоб через хранилище: привязки больше нет.
    /// </summary>
    /// <remarks>
    /// Настройки здесь не трогаются: флаг «включено» после отказа сервера остаётся, и это
    /// нормально — <see cref="HasSealedSession"/> читает пару «флаг и блоб», а блоба уже нет.
    /// Следующий <see cref="RefreshAsync"/> вычистит и флаг.
    /// </remarks>
    private void OnSessionEnded(object? sender, EventArgs e)
    {
        _sealedBlobExists = false;
        _unlockError = null;
    }
}
