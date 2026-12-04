using System.Net;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Formatting;

namespace BarberSearch.Mobile.Core.Auth.QuickSignIn;

/// <summary>
/// Единственная точка правды о входе по 4-значному коду.
/// </summary>
/// <remarks>
/// <para>
/// Синглтон: настройки, зеркало счётчика и состояние привязки должны быть одни на приложение,
/// иначе «Безопасность» и «Профиль» показывали бы разное. Сервис не знает про MAUI — только
/// порты и <see cref="TokenSession"/>, поэтому политика попыток и режимы хранилища
/// проверяются обычным xunit.
/// </para>
/// <para>
/// Кода на телефоне нет ни в каком виде: сервер проверяет его и считает попытки, а телефон
/// помнит только <see cref="PinDevice"/>. Пара токенов в этом режиме живёт исключительно в
/// памяти процесса: <see cref="TokenSession.AdoptAsync"/> не пишет на диск, а
/// <see cref="ISealedTokenStore"/> в режиме кода не пишет вообще ничего. Со следующего запуска
/// человек снова вводит код.
/// </para>
/// <para>
/// Два режима взаимоисключающие. Включение кода стирает с диска всё, что осталось от пароля и
/// биометрии, а <see cref="RefreshAsync"/> вычищает мусорное «оба включены» в пользу кода —
/// режима, который принципиально не держит пару на диске.
/// </para>
/// </remarks>
public sealed class PinSignInService
{
    /// <summary>
    /// Длина кода: ровно четыре цифры, как в контракте сервера (<c>^\d{4}$</c>).
    /// </summary>
    private const int PinDigits = 4;

    private readonly IPinSignInApi _api;
    private readonly IPinDeviceApi? _deviceApi;
    private readonly IPinDeviceStore _deviceStore;
    private readonly IPinSignInSettingsStore _settingsStore;
    private readonly TokenSession _session;
    private readonly ISealedTokenStore _sealedStore;
    private readonly IQuickSignInSettingsStore _quickSettingsStore;

    private PinSignInSettings _settings;
    private PinDevice? _device;
    private string? _unlockError;

    /// <summary>
    /// Создаёт сервис над портами, сессией и настройками обоих режимов.
    /// </summary>
    /// <param name="api">Анонимный клиент проверки кода и отзыва привязки.</param>
    /// <param name="deviceStore">Хранилище привязки устройства.</param>
    /// <param name="settingsStore">Настройки входа по коду.</param>
    /// <param name="session">Сессия в памяти.</param>
    /// <param name="sealedStore">
    /// Хранилище пары: включение кода стирает с диска обычную пару и блоб, оставляя сессию в
    /// памяти.
    /// </param>
    /// <param name="quickSettingsStore">Настройки биометрии — только чтобы вычистить «оба включены».</param>
    /// <param name="deviceApi">
    /// Авторизованный клиент регистрации; <c>null</c> — регистрация идёт через
    /// <paramref name="api"/> (тесты сервиса без второго клиента).
    /// </param>
    public PinSignInService(
        IPinSignInApi api,
        IPinDeviceStore deviceStore,
        IPinSignInSettingsStore settingsStore,
        TokenSession session,
        ISealedTokenStore sealedStore,
        IQuickSignInSettingsStore quickSettingsStore,
        IPinDeviceApi? deviceApi = null)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(deviceStore);
        ArgumentNullException.ThrowIfNull(settingsStore);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(sealedStore);
        ArgumentNullException.ThrowIfNull(quickSettingsStore);

        _api = api;
        _deviceStore = deviceStore;
        _settingsStore = settingsStore;
        _session = session;
        _sealedStore = sealedStore;
        _quickSettingsStore = quickSettingsStore;
        _deviceApi = deviceApi;
        _settings = settingsStore.Read();

        // Успешный вход паролем снимает объяснение «отключено после трёх попыток» и обнуляет
        // зеркало: правило живёт до следующего успеха, а не до конца жизни настроек. Это то же
        // поведение, что у биометрии, иначе форма входа продолжала бы объяснять старую неудачу.
        _session.SessionStarted += OnSessionStarted;
    }

    /// <summary>
    /// Вход по коду включён человеком.
    /// </summary>
    public bool IsEnabled => _settings.Enabled;

    /// <summary>
    /// Привязка жива: включено и устройство на месте.
    /// </summary>
    /// <remarks>
    /// Источник правды — пара «флаг и устройство», а не один флаг: «включено без устройства» —
    /// мусор после сбоя записи, и карточка не должна обещать вход, которого не будет.
    /// </remarks>
    public bool HasBinding => _settings.Enabled && _device is not null;

    /// <summary>
    /// Email из настроек — подставляется в форму входа до ввода кода.
    /// </summary>
    public string? HintEmail => _settings.Email;

    /// <summary>
    /// Имя из настроек — подпись карточки на «Профиле» до ввода кода.
    /// </summary>
    public string? HintName => _settings.DisplayName;

    /// <summary>
    /// Сколько попыток ещё можно потратить; зеркало серверного счётчика.
    /// </summary>
    public int AttemptsLeft => Math.Max(0, QuickSignInPolicy.MaxAttempts - _settings.FailedAttempts);

    /// <summary>
    /// Привязка уничтожена политикой трёх попыток: форма входа объясняет это человеку.
    /// </summary>
    public bool BlockedNotice => _settings.BlockedNotice;

    /// <summary>
    /// Объяснение последней неудачной попытки входа или <c>null</c>.
    /// </summary>
    /// <remarks>
    /// Строку показывает карточка «Профиля»; <see cref="UnlockAsync"/> обнуляет её в начале
    /// каждой попытки, чтобы отказ прошлого раза не висел над новым.
    /// </remarks>
    public string? UnlockError => _unlockError;

    /// <summary>
    /// Длина кода — для четырёх точек и цифровой клавиатуры.
    /// </summary>
    public int PinLength { get; } = PinDigits;

    /// <summary>
    /// Перечитывает настройки и привязку и вычищает мусорные состояния.
    /// </summary>
    /// <remarks>
    /// <para>
    /// «Включено без устройства» и «устройство без включённого флага» — не состояния, а мусор
    /// после сбоя записи: первое считается «не привязано» (человек входит по паролю), второе —
    /// удалением устройства, ключ которого уже никто не спросит.
    /// </para>
    /// <para>
    /// Если вместе с кодом включена биометрия, побеждает код: запечатанный блоб удаляется, её
    /// <c>Enabled</c> сбрасывается. Блоб в режиме кода нечем открыть (обычной пары на диске
    /// нет), а держать два быстрых входа одновременно нельзя.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        _settings = _settingsStore.Read();
        _device = await _deviceStore.ReadAsync(cancellationToken).ConfigureAwait(false);

        if (_settings.Enabled && _device is null)
        {
            _settings = _settings with { Enabled = false, FailedAttempts = 0 };
            _settingsStore.Write(_settings);

            return;
        }

        if (_device is not null && !_settings.Enabled)
        {
            await _deviceStore.ClearAsync(cancellationToken).ConfigureAwait(false);
            _device = null;

            return;
        }

        if (_device is null)
        {
            return;
        }

        var quickSettings = _quickSettingsStore.Read();

        if (!quickSettings.Enabled)
        {
            return;
        }

        await _sealedStore.DeleteSealedAsync(cancellationToken).ConfigureAwait(false);
        _quickSettingsStore.Write(quickSettings with { Enabled = false, FailedAttempts = 0 });
    }

    /// <summary>
    /// Включает вход по коду: регистрация устройства, стирание пары с диска, настройки.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Требует сессии: пару неоткуда взять без входа, а привязка без аккаунта бессмысленна.
    /// Формат кода проверяется до запроса: <c>12345</c> и <c>12ab</c> — это
    /// <see cref="PinEnableResult.Format"/> без обращения к серверу.
    /// </para>
    /// <para>
    /// При успехе <see cref="ISealedTokenStore.ClearStoredAsync"/> стирает с диска обычную пару и
    /// запечатанный блоб (сессия в памяти остаётся): с этого момента вход в аккаунт на этом
    /// телефоне — только код или пароль. При любой неудаче настройки не пишутся, устройство не
    /// сохраняется.
    /// </para>
    /// </remarks>
    /// <param name="pin">Код из четырёх цифр.</param>
    /// <param name="email">Email из аккаунта для подсказки на форме входа.</param>
    /// <param name="displayName">Имя из аккаунта для подписи карточки.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Итог для строки ошибки и возврата <c>Switch</c>.</returns>
    public async Task<PinEnableResult> EnableAsync(
        string pin,
        string email,
        string? displayName,
        CancellationToken cancellationToken = default)
    {
        if (!IsValidPin(pin))
        {
            return new PinEnableResult.Format();
        }

        if (!await _session.IsAuthenticatedAsync(cancellationToken).ConfigureAwait(false))
        {
            return new PinEnableResult.Failed();
        }

        var (registered, failure) = await RegisterAsync(null, pin, cancellationToken)
            .ConfigureAwait(false);

        if (registered is null)
        {
            return failure ?? new PinEnableResult.Failed();
        }

        await _sealedStore.ClearStoredAsync(cancellationToken).ConfigureAwait(false);
        await _deviceStore.SaveAsync(registered, cancellationToken).ConfigureAwait(false);

        _device = registered;
        _settings = new PinSignInSettings
        {
            Enabled = true,
            Email = Normalize(email),
            DisplayName = Normalize(displayName),
            FailedAttempts = 0,
            BlockedNotice = false,
        };

        _settingsStore.Write(_settings);
        _unlockError = null;

        return new PinEnableResult.Success();
    }

    /// <summary>
    /// Меняет код на уже существующей привязке.
    /// </summary>
    /// <remarks>
    /// Новые идентификатор и ключ устройства не нужны: повторная регистрация с тем же
    /// <c>device_id</c> заменяет хеш кода на сервере. Локальная привязка остаётся той же, а
    /// счётчик попыток и объяснение блокировки сбрасываются — правило живёт до следующего
    /// успеха.
    /// </remarks>
    /// <param name="pin">Новый код из четырёх цифр.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Итог для строки ошибки и возврата <c>Switch</c>.</returns>
    public async Task<PinEnableResult> ChangeAsync(
        string pin,
        CancellationToken cancellationToken = default)
    {
        if (!IsValidPin(pin))
        {
            return new PinEnableResult.Format();
        }

        if (!HasBinding)
        {
            await RefreshAsync(cancellationToken).ConfigureAwait(false);

            if (!HasBinding)
            {
                return new PinEnableResult.Failed();
            }
        }

        if (!await _session.IsAuthenticatedAsync(cancellationToken).ConfigureAwait(false))
        {
            return new PinEnableResult.Failed();
        }

        var (registered, failure) = await RegisterAsync(_device, pin, cancellationToken)
            .ConfigureAwait(false);

        if (registered is null)
        {
            return failure ?? new PinEnableResult.Failed();
        }

        await _sealedStore.ClearStoredAsync(cancellationToken).ConfigureAwait(false);
        await _deviceStore.SaveAsync(registered, cancellationToken).ConfigureAwait(false);

        _device = registered;
        _settings = _settings with { Enabled = true, FailedAttempts = 0, BlockedNotice = false };
        _settingsStore.Write(_settings);
        _unlockError = null;

        return new PinEnableResult.Success();
    }

    /// <summary>
    /// Задаёт код со страницы «Задание кода»: включает привязку, если её нет, иначе меняет код.
    /// </summary>
    /// <remarks>
    /// Один вход для страницы, чтобы она показывала одну строку ошибки: оба пути возвращают
    /// <see cref="PinEnableResult"/>. Подсказки email и имени берутся из настроек текущей
    /// привязки; при первом включении их можно передать перегрузкой.
    /// </remarks>
    /// <param name="pin">Код из четырёх цифр.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Итог включения или смены.</returns>
    public Task<PinEnableResult> SetPinAsync(
        string pin,
        CancellationToken cancellationToken = default) =>
        SetPinAsync(pin, _settings.Email, _settings.DisplayName, cancellationToken);

    /// <summary>
    /// Задаёт код со страницы «Задание кода», сохраняя подсказки из аккаунта.
    /// </summary>
    /// <param name="pin">Код из четырёх цифр.</param>
    /// <param name="email">Email из аккаунта для формы входа.</param>
    /// <param name="displayName">Имя из аккаунта для карточки.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Итог включения или смены.</returns>
    public Task<PinEnableResult> SetPinAsync(
        string pin,
        string? email,
        string? displayName,
        CancellationToken cancellationToken = default) =>
        HasBinding
            ? ChangeAsync(pin, cancellationToken)
            : EnableAsync(pin, email ?? string.Empty, displayName, cancellationToken);

    /// <summary>
    /// Выключает вход по коду и снимает привязку на сервере.
    /// </summary>
    /// <remarks>
    /// <c>RevokeAsync</c> — best effort: полномочие на отзыв даёт ключ устройства, но если сети
    /// нет, локальная привязка всё равно удаляется, иначе телефон продолжил бы открывать
    /// аккаунт кодом после «Выйти». Метод безопасен и без сессии — им пользуется «Войти по
    /// паролю» на карточке.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task DisableAsync(CancellationToken cancellationToken = default)
    {
        var device = _device;

        if (device is null)
        {
            await RefreshAsync(cancellationToken).ConfigureAwait(false);

            device = _device;
        }

        if (device is not null)
        {
            try
            {
                await _api.RevokeAsync(device, cancellationToken).ConfigureAwait(false);
            }
            catch (BarberSearchApiException)
            {
                // Отзыв не удался — привязка всё равно уходит с телефона.
            }
            catch (HttpRequestException)
            {
                // Сети нет: сервер отзовёт привязку при следующей попытке или по смене пароля.
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Таймаут HttpClient — тот же «нет связи», локальная уборка продолжается.
            }
        }

        await _deviceStore.ClearAsync(cancellationToken).ConfigureAwait(false);

        _device = null;
        _unlockError = null;
        _settings = new PinSignInSettings();
        _settingsStore.Write(_settings);
    }

    /// <summary>
    /// Проверяет код на сервере и впускает в аккаунт.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Успех — <see cref="TokenSession.AdoptAsync"/>: пара приходит с сервера и не пишется на
    /// диск (в режиме кода пара на диске не живёт). Счётчик обнуляется и на сервере, и в
    /// зеркале.
    /// </para>
    /// <para>
    /// Неверный код не считается локально: остаток берётся из ответа сервера, потому что
    /// правда о попытках — там. <see cref="PinUnlockResult.Invalid"/> без числа означает, что
    /// привязки нет (ключ не тот или её убрали): устройство удаляется, попытка не тратится.
    /// <see cref="PinUnlockResult.Revoked"/>, <see cref="PinUnlockResult.TooManyRequests"/> и
    /// <see cref="PinUnlockResult.Unavailable"/> оставляют счётчик как есть.
    /// </para>
    /// </remarks>
    /// <param name="pin">Код из четырёх цифр.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns><c>true</c>, если сессия началась.</returns>
    public async Task<bool> UnlockAsync(string pin, CancellationToken cancellationToken = default)
    {
        _unlockError = null;

        if (!HasBinding)
        {
            await RefreshAsync(cancellationToken).ConfigureAwait(false);

            if (!HasBinding)
            {
                return false;
            }
        }

        var result = await UnlockCoreAsync(pin, cancellationToken).ConfigureAwait(false);

        switch (result)
        {
            case PinUnlockResult.Success success:
                await _session.AdoptAsync(success.Tokens, cancellationToken).ConfigureAwait(false);

                _settings = _settings with { FailedAttempts = 0, BlockedNotice = false };
                _settingsStore.Write(_settings);

                return true;

            case PinUnlockResult.Invalid invalid when invalid.AttemptsLeft is int attemptsLeft:
                // Сервер уже посчитал попытку: зеркало повторяет остаток, а не прибавляет своё.
                var failed = Math.Clamp(
                    QuickSignInPolicy.MaxAttempts - attemptsLeft,
                    0,
                    QuickSignInPolicy.MaxAttempts);

                _settings = _settings with { FailedAttempts = failed };
                _settingsStore.Write(_settings);
                _unlockError = PinSignInText.WrongCode(attemptsLeft);

                return false;

            case PinUnlockResult.Invalid:
                // Ключ не тот или привязку убрали: попытка не потрачена, устройство уходит.
                await DropBindingAsync(blocked: false, cancellationToken).ConfigureAwait(false);

                return false;

            case PinUnlockResult.Revoked:
                await DropBindingAsync(blocked: true, cancellationToken).ConfigureAwait(false);

                return false;

            case PinUnlockResult.TooManyRequests:
                _unlockError = PinSignInText.TooMany;

                return false;

            default:
                _unlockError = PinSignInText.Network;

                return false;
        }
    }

    /// <summary>
    /// Забывает привязку локально, не трогая сеть и сессию.
    /// </summary>
    /// <remarks>
    /// Нужен после смены пароля: сервер уже отозвал привязки, и приложение только убирает
    /// мёртвый ключ и настройки. Выход и «Войти по паролю» пользуются <see cref="DisableAsync"/>,
    /// он ещё и отзывает привязку на сервере.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task ForgetAsync(CancellationToken cancellationToken = default)
    {
        await _deviceStore.ClearAsync(cancellationToken).ConfigureAwait(false);

        _device = null;
        _unlockError = null;
        _settings = new PinSignInSettings();
        _settingsStore.Write(_settings);
    }

    /// <summary>
    /// Спрашивает сервер и сводит любой его сбой к <see cref="PinUnlockResult.Unavailable"/>.
    /// </summary>
    /// <remarks>
    /// Порт обещает не бросать на сетевых сбоях, но сервис не должен зависеть от дисциплины
    /// реализации: любая ошибка ответа — это «нет связи», а не упавший экран. Отмена
    /// вызывающего кода остаётся отменой и наружу уходит исключением.
    /// </remarks>
    private async Task<PinUnlockResult> UnlockCoreAsync(
        string pin,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _api
                .UnlockAsync(_device!, pin, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (BarberSearchApiException)
        {
            return new PinUnlockResult.Unavailable();
        }
        catch (HttpRequestException)
        {
            return new PinUnlockResult.Unavailable();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new PinUnlockResult.Unavailable();
        }
    }

    /// <summary>
    /// Регистрирует привязку на авторизованном клиенте и переводит отказ в строку ошибки.
    /// </summary>
    /// <param name="existing">Существующая привязка для смены кода или <c>null</c> для новой.</param>
    /// <param name="pin">Код из четырёх цифр.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>
    /// Привязка и <c>null</c> при успехе; <c>null</c> и причина отказа в паре с ней при неудаче.
    /// </returns>
    private async Task<(PinDevice? Device, PinEnableResult? Failure)> RegisterAsync(
        PinDevice? existing,
        string pin,
        CancellationToken cancellationToken)
    {
        try
        {
            if (_deviceApi is null)
            {
                return (await _api.RegisterAsync(pin, cancellationToken).ConfigureAwait(false), null);
            }

            return existing is null
                ? (await _deviceApi.RegisterAsync(pin, cancellationToken).ConfigureAwait(false), null)
                : (await _deviceApi
                    .RegisterAsync(existing, pin, cancellationToken)
                    .ConfigureAwait(false), null);
        }
        catch (BarberSearchApiException exception)
        {
            return (null, MapEnableFailure(exception));
        }
        catch (HttpRequestException)
        {
            return (null, new PinEnableResult.Network());
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, new PinEnableResult.Network());
        }
        catch (InvalidOperationException)
        {
            // Пустой ответ сервера — нарушение контракта, но экран не должен падать.
            return (null, new PinEnableResult.Failed());
        }
    }

    /// <summary>
    /// Переводит отказ регистрации в итог экрана.
    /// </summary>
    private static PinEnableResult MapEnableFailure(BarberSearchApiException exception) =>
        (int)exception.StatusCode switch
        {
            (int)HttpStatusCode.TooManyRequests => new PinEnableResult.TooMany(),
            >= 500 => new PinEnableResult.Network(),
            (int)HttpStatusCode.RequestTimeout => new PinEnableResult.Network(),
            _ => new PinEnableResult.Failed(),
        };

    /// <summary>
    /// Снимает привязку, оставляя человека на форме входа.
    /// </summary>
    /// <param name="blocked">Показать ли на форме «отключено после трёх попыток».</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task DropBindingAsync(bool blocked, CancellationToken cancellationToken)
    {
        await _deviceStore.ClearAsync(cancellationToken).ConfigureAwait(false);

        _device = null;
        _settings = _settings with
        {
            Enabled = false,
            FailedAttempts = 0,
            BlockedNotice = blocked || _settings.BlockedNotice,
        };

        _settingsStore.Write(_settings);
    }

    /// <summary>
    /// Проверяет формат кода: ровно четыре ASCII-цифры.
    /// </summary>
    private static bool IsValidPin(string? pin) =>
        pin is { Length: PinDigits } && pin.All(char.IsAsciiDigit);

    /// <summary>
    /// Обрезает подсказку и превращает пустую строку в <c>null</c>.
    /// </summary>
    private static string? Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>
    /// Успешный вход снимает объяснение блокировки и обнуляет зеркало счётчика.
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
}
