using System.Net;
using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Api.Barber;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Offline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels.Barber;

/// <summary>
/// Оболочка кабинета мастера: проверка сессии, роли и привязанного профиля.
/// </summary>
/// <remarks>
/// <para>
/// Кабинет — не отдельная вкладка, а экран, который открывается из профиля. Поэтому
/// страница сначала спрашивает <c>GET api/auth/me</c> и только после этого решает, что
/// показать: форму входа, отказ по роли, предложение создать профиль или сам кабинет.
/// Ни один раздел не делает запросов до этого гейта — иначе клиент получил бы <c>403</c>,
/// а аноним <c>401</c> вместо объяснения.
/// </para>
/// <para>
/// Имя для шапки берётся из email: <c>/me</c> отдаёт claims, а не карточку мастера, и
/// придумывать имя из ничего нельзя. Настоящее имя покажет раздел «Профиль».
/// </para>
/// <para>
/// Счётчик непрочитанных обновляется тихо: сбой бейджа не должен превращать рабочий
/// кабинет в экран ошибки. Повторяемый сбой <c>/me</c> лечится циклом автоповтора, но
/// только пока экран виден; записи здесь не повторяются вовсе.
/// </para>
/// <para>
/// С переданным <see cref="IOfflineReader"/> гейт <c>/me</c> и счётчик непрочитанных читаются
/// через локальный кэш: без сети кабинет открывается по сохранённому ответу, а
/// <see cref="OfflineNotice"/> говорит, что показанное состояние гейта или бейдж взяты из
/// кэша. Терминальные отказы кэшем не подменяются, а без сохранённой копии экран ведёт себя
/// как прежде.
/// </para>
/// </remarks>
public sealed partial class BarberCabinetViewModel : ObservableObject
{
    private static string LoadFailedText => Loc.T("Не удалось загрузить кабинет.");

    private readonly IAccountApi _accountApi;
    private readonly IBarberNotificationsApi _notificationsApi;
    private readonly TokenSession _session;
    private readonly AutoRetryLoop _autoRetry;

    /// <summary>
    /// Чтение гейта и счётчика с переходом на локальный кэш; <c>null</c> — экран ходит в API
    /// напрямую, как до появления кэша.
    /// </summary>
    private readonly IOfflineReader? _offline;

    /// <summary>
    /// Момент сохранения показанного гейта <c>/me</c>, если он пришёл из кэша; <c>null</c> —
    /// гейт свежий либо ещё не применён.
    /// </summary>
    private DateTimeOffset? _meCachedAt;

    /// <summary>
    /// Момент сохранения показанного числа непрочитанных, если оно пришло из кэша.
    /// </summary>
    private DateTimeOffset? _unreadCachedAt;

    /// <summary>
    /// Самая ранняя метка сохранения среди реально показанных кэшированных данных; <c>null</c> —
    /// на экране только свежее.
    /// </summary>
    private DateTimeOffset? _offlineSavedAt;

    /// <summary>
    /// Вид последнего сбоя <c>/me</c>: по нему решает цикл автоповтора.
    /// </summary>
    private ApiFailureKind _lastFailureKind;

    /// <summary>
    /// Экран сейчас виден: цикл работает только пока это так.
    /// </summary>
    private bool _isPageVisible;

    /// <summary>
    /// Создаёт оболочку кабинета.
    /// </summary>
    /// <param name="accountApi">Проверка сессии: <c>/me</c>.</param>
    /// <param name="notificationsApi">Счётчик непрочитанных для колокольчика.</param>
    /// <param name="session">Сессия: <c>401</c> завершает её.</param>
    /// <param name="autoRetry">
    /// Цикл автоповтора <c>/me</c>; <c>null</c> — собственный цикл с обычным расписанием.
    /// </param>
    /// <param name="offline">
    /// Офлайн-чтение гейта и счётчика; <c>null</c> — прежнее поведение без кэша. Параметр
    /// необязательный и стоит последним, чтобы существующие вызовы (DI и тесты) не менялись.
    /// </param>
    public BarberCabinetViewModel(
        IAccountApi accountApi,
        IBarberNotificationsApi notificationsApi,
        TokenSession session,
        AutoRetryLoop? autoRetry = null,
        IOfflineReader? offline = null)
    {
        ArgumentNullException.ThrowIfNull(accountApi);
        ArgumentNullException.ThrowIfNull(notificationsApi);
        ArgumentNullException.ThrowIfNull(session);

        _accountApi = accountApi;
        _notificationsApi = notificationsApi;
        _session = session;
        _offline = offline;

        _autoRetry = autoRetry ?? new AutoRetryLoop();
        _autoRetry.StateChanged += OnAutoRetryStateChanged;

        // Первый кадр страницы — уже загрузка: InitializeAsync вызывается только из
        // OnAppearing, и до него ячейка разделов осталась бы пустой. Признак сбросит
        // сама проверка, когда гейт ответит.
        IsFirstLoading = true;
    }

    /// <summary>
    /// Профиль мастера из текущей сессии; <c>null</c> до проверки.
    /// </summary>
    [ObservableProperty]
    private Guid? _barberProfileId;

    /// <summary>
    /// Имя для шапки: email текущего аккаунта.
    /// </summary>
    [ObservableProperty]
    private string _displayName = string.Empty;

    /// <summary>
    /// Идёт первая проверка сессии: страница уже показана, гейт ещё не ответил.
    /// </summary>
    /// <remarks>
    /// Признак взведён уже в конструкторе: между открытием страницы и <c>InitializeAsync</c>
    /// из <c>OnAppearing</c> проходит не один кадр, и первый из них должен показывать
    /// скелетон кабинета, а не пустую ячейку. Снимается, как только гейт ответил, —
    /// до счётчика непрочитанных, чтобы скелетон не перекрывал уже открытые разделы.
    /// </remarks>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowError))]
    private bool _isFirstLoading;

    /// <summary>
    /// Сессия, роль и профиль проверены: можно открывать разделы.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowError))]
    private bool _isReady;

    /// <summary>
    /// Сервер ответил <c>401</c>: пары токенов больше нет, нужен вход.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowError))]
    private bool _isSignInRequired;

    /// <summary>
    /// Роль не <c>Barber</c>: кабинет этой учётной записи не принадлежит.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowError))]
    private bool _isForbidden;

    /// <summary>
    /// Роль есть, профиля нет: его создают в онбординге.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowError))]
    private bool _isNoProfile;

    /// <summary>
    /// Причина сбоя проверки; <c>null</c>, когда ошибки нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowError))]
    private string? _errorMessage;

    /// <summary>
    /// Сбой проверки виден: причина есть, а конкретная карточка гейта не выбрана.
    /// </summary>
    /// <remarks>
    /// Видимость карточки ошибки задаёт это свойство, а не триггер на <c>null</c>:
    /// триггер с <c>{x:Null}</c> в MAUI не скрывал карточку, и она накладывалась на
    /// «Профиль ещё не создан» после одобрения заявки. Состояния гейта взаимоисключающие:
    /// ошибка не спорит ни с одной из конкретных карточек.
    /// </remarks>
    public bool ShowError =>
        ErrorMessage is not null
        && !IsReady
        && !IsNoProfile
        && !IsForbidden
        && !IsSignInRequired
        && !IsFirstLoading;

    /// <summary>
    /// Цикл сам повторяет <c>/me</c>: на экране видна строка «Пробуем снова…».
    /// </summary>
    [ObservableProperty]
    private bool _isAutoRetrying;

    /// <summary>
    /// Число непрочитанных уведомлений для бейджа.
    /// </summary>
    [ObservableProperty]
    private int _unreadCount;

    /// <summary>
    /// Есть ли непрочитанные: бейдж показывается только тогда.
    /// </summary>
    public bool HasUnread => UnreadCount > 0;

    /// <summary>
    /// Подпись бейджа: до 99 цифрами, дальше «99+».
    /// </summary>
    public string UnreadBadgeText => BarberProfileText.BadgeCount(UnreadCount);

    /// <summary>
    /// Пометка о показанных сохранённых данных; <c>null</c>, когда на экране только свежее.
    /// </summary>
    /// <remarks>
    /// Текст собирается при чтении свойства, а не при загрузке: так пометка следует за текущим
    /// языком интерфейса, как и остальные подписи экрана.
    /// </remarks>
    public string? OfflineNotice => _offlineSavedAt is { } at ? OfflineText.Notice(at) : null;

    /// <summary>
    /// Показывать ли пометку «данные из кэша» над содержимым кабинета.
    /// </summary>
    public bool HasOfflineNotice => _offlineSavedAt is not null;

    /// <summary>
    /// Проверяет сессию и профиль.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Задача проверки.</returns>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        ResetState();
        IsFirstLoading = true;

        await LoadMeAsync(silent: false, cancellationToken);

        IsFirstLoading = false;
    }

    /// <summary>
    /// Перечитывает <c>/me</c> после возврата из онбординга или дочерних экранов.
    /// </summary>
    /// <remarks>
    /// Успешное обновление токена после создания профиля меняет claim, и прежний
    /// <see cref="BarberProfileId"/> остаётся <c>null</c> до этого чтения. Ошибка не
    /// прячет уже показанный кабинет: разделы остаются на экране, а сбой лечится повтором.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Задача чтения.</returns>
    public async Task ReloadAsync(CancellationToken cancellationToken = default)
    {
        await LoadMeAsync(silent: IsReady, cancellationToken);
    }

    /// <summary>
    /// Тихо обновляет счётчик непрочитанных.
    /// </summary>
    /// <remarks>
    /// Ошибка не показывается и не повторяется: бейдж — украшение шапки, а не данные,
    /// ради которых стоит тревожить человека. Следующий вызов сам попробует снова.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Задача чтения счётчика.</returns>
    public async Task RefreshUnreadAsync(CancellationToken cancellationToken = default)
    {
        if (!IsReady)
        {
            return;
        }

        try
        {
            var result = await ReadUnreadAsync(cancellationToken);

            _unreadCachedAt = result.FromCache ? result.SavedAt : null;
            UnreadCount = Math.Max(result.Value, 0);
        }
        catch (Exception)
        {
            // Сбой счётчика не должен всплывать: бейдж просто остаётся прежним.
        }

        UpdateOfflineNotice();
    }

    /// <summary>
    /// Сообщает, что экран виден, и запускает автоповтор упавшей проверки.
    /// </summary>
    /// <remarks>
    /// Вызывается страницей при появлении и возврате из фона. Без повторяемого сбоя или
    /// при уже загруженном кабинете цикл не запускается: повторять нечего.
    /// </remarks>
    public void StartAutoRetry()
    {
        _isPageVisible = true;

        if (!IsReady
            && _lastFailureKind.IsRetryable()
            && !IsSignInRequired
            && !IsForbidden
            && !IsNoProfile)
        {
            _autoRetry.Start(RetryMeAsync);
        }
    }

    /// <summary>
    /// Сообщает, что экран скрыт, и останавливает автоповтор.
    /// </summary>
    public void StopAutoRetry()
    {
        _isPageVisible = false;
        _autoRetry.Stop();
    }

    /// <summary>
    /// Повторяет проверку <c>/me</c> по кнопке — сразу, без паузы.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task RetryAsync(CancellationToken cancellationToken)
    {
        _autoRetry.Stop();

        await LoadMeAsync(silent: IsReady, cancellationToken);
    }

    /// <summary>
    /// Пересчитывает зависимости бейджа.
    /// </summary>
    partial void OnUnreadCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasUnread));
        OnPropertyChanged(nameof(UnreadBadgeText));
        UpdateOfflineNotice();
    }

    /// <summary>
    /// Готовит состояние к новой проверке.
    /// </summary>
    private void ResetState()
    {
        IsReady = false;
        IsSignInRequired = false;
        IsForbidden = false;
        IsNoProfile = false;
        ErrorMessage = null;
        BarberProfileId = null;
        DisplayName = string.Empty;
        UnreadCount = 0;
        _lastFailureKind = ApiFailureKind.None;
        _meCachedAt = null;
        _unreadCachedAt = null;
        UpdateOfflineNotice();
    }

    /// <summary>
    /// Читает <c>/me</c> и раскладывает ответ по состояниям оболочки.
    /// </summary>
    /// <param name="silent">
    /// Тихая проверка: причина не показывается и уже открытый кабинет не прячется.
    /// </param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Вид сбоя: по нему решает цикл.</returns>
    private async Task<ApiFailureKind> LoadMeAsync(
        bool silent,
        CancellationToken cancellationToken)
    {
        if (!await _session.IsAuthenticatedAsync(cancellationToken))
        {
            ClearGateState();
            IsSignInRequired = true;
            ErrorMessage = null;
            _meCachedAt = null;
            _unreadCachedAt = null;
            _autoRetry.Stop();
            UpdateOfflineNotice();

            return ApiFailureKind.None;
        }

        try
        {
            var me = await ReadMeAsync(cancellationToken);

            ErrorMessage = null;
            _autoRetry.Stop();
            ApplyMe(me.Value);
            _meCachedAt = me.FromCache ? me.SavedAt : null;
            UpdateOfflineNotice();

            // Гейт ответил — скелетон больше не нужен. Признак снимается здесь, до чтения
            // счётчика: бейдж уже не часть первой проверки, а скелетон, оставленный на
            // время ещё одного запроса, спорил бы с только что показанными сегментами.
            IsFirstLoading = false;

            _lastFailureKind = ApiFailureKind.None;

            if (IsReady)
            {
                // Счётчик не должен унаследовать токен попытки: цикл уже остановлен,
                // и отмена его запуска не имеет права оборвать бейдж успешной загрузки.
                await RefreshUnreadAsync(CancellationToken.None);
            }

            return ApiFailureKind.None;
        }
        catch (Exception exception)
        {
            var kind = ApiFailureClassifier.Classify(exception, cancellationToken);

            if (kind == ApiFailureKind.None)
            {
                return ApiFailureKind.None;
            }

            _lastFailureKind = kind;

            if (exception is BarberSearchApiException { StatusCode: HttpStatusCode.Unauthorized })
            {
                await _session.ClearAsync(cancellationToken);

                ClearGateState();
                IsSignInRequired = true;
                ErrorMessage = null;
                _meCachedAt = null;
                _unreadCachedAt = null;
                _autoRetry.Stop();
                UpdateOfflineNotice();

                return kind;
            }

            if (exception is BarberSearchApiException { StatusCode: HttpStatusCode.Forbidden })
            {
                ClearGateState();
                IsForbidden = true;
                ErrorMessage = null;
                _meCachedAt = null;
                _unreadCachedAt = null;
                _autoRetry.Stop();
                UpdateOfflineNotice();

                return kind;
            }

            if (!silent || !IsReady)
            {
                ClearGateState();
                ErrorMessage = BarberProfileText.ReadError(exception, kind, LoadFailedText);
                _meCachedAt = null;
                _unreadCachedAt = null;
                UpdateOfflineNotice();
            }

            if (kind.IsRetryable())
            {
                if (_isPageVisible)
                {
                    _autoRetry.Start(RetryMeAsync);
                }
                else
                {
                    _autoRetry.Stop();
                }
            }
            else
            {
                // Окончательный отказ: старый цикл не должен тикать поверх ошибки.
                _autoRetry.Stop();
            }

            return kind;
        }
    }

    /// <summary>
    /// Применяет ответ <c>/me</c> к состояниям гейта.
    /// </summary>
    /// <param name="me">Текущий пользователь из токена.</param>
    private void ApplyMe(MeResponse me)
    {
        ArgumentNullException.ThrowIfNull(me);

        IsSignInRequired = false;
        IsForbidden = false;
        IsNoProfile = false;
        IsReady = false;
        BarberProfileId = null;
        DisplayName = me.Email;

        if (!string.Equals(me.Role, "Barber", StringComparison.Ordinal))
        {
            IsForbidden = true;

            return;
        }

        if (me.BarberProfileId is not { } profileId || profileId == Guid.Empty)
        {
            IsNoProfile = true;

            return;
        }

        BarberProfileId = profileId;
        IsReady = true;
    }

    /// <summary>
    /// Снимает конкретную карточку гейта перед переходом в другое состояние.
    /// </summary>
    /// <remarks>
    /// Карточки входа, отказа по роли, отсутствия профиля и ошибки стоят в одной ячейке
    /// и должны быть взаимоисключающими: иначе старая карточка остаётся под ошибкой
    /// или следующей карточкой. Признак готовности и профиль гасятся вместе с ними,
    /// потому что разделы и иконки шапки принадлежат открытому кабинету.
    /// </remarks>
    private void ClearGateState()
    {
        IsSignInRequired = false;
        IsForbidden = false;
        IsNoProfile = false;
        IsReady = false;
        BarberProfileId = null;
    }

    /// <summary>
    /// Читает <c>/me</c> через кэш либо напрямую, если ридер экрану не передан.
    /// </summary>
    /// <remarks>
    /// Без <see cref="_offline"/> остаётся прежний прямой запрос, чтобы старые вызовы и тесты
    /// вели себя ровно так же, как до появления кэша. С ридером гейт читается под общим ключом
    /// <c>user:auth-me</c> со сроком личных данных: без сети кабинет откроется по сохранённому
    /// ответу, а терминальный отказ (<c>401</c>, <c>403</c>) уйдёт наверх как есть.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Ответ <c>/me</c> и сведения о том, взят ли он из кэша.</returns>
    private async Task<OfflineResult<MeResponse>> ReadMeAsync(CancellationToken cancellationToken)
    {
        if (_offline is null)
        {
            return new OfflineResult<MeResponse>(
                await _accountApi.GetMeAsync(cancellationToken),
                false,
                null);
        }

        return await _offline.ReadAsync(
            CacheKeys.User(CacheKeys.AuthMe),
            token => _accountApi.GetMeAsync(token),
            CacheDurations.UserData,
            cancellationToken);
    }

    /// <summary>
    /// Читает счётчик непрочитанных через кэш либо напрямую, если ридер экрану не передан.
    /// </summary>
    /// <remarks>
    /// Ключ общий с инбоксом уведомлений: оба экрана показывают одно число. Офлайн с валидной
    /// записью бейдж получает последнее сохранённое число, а промах кэша приходит исключением,
    /// которое <see cref="RefreshUnreadAsync"/> по-прежнему гасит молча.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Число непрочитанных и сведения о том, взято ли оно из кэша.</returns>
    private async Task<OfflineResult<int>> ReadUnreadAsync(CancellationToken cancellationToken)
    {
        if (_offline is null)
        {
            return new OfflineResult<int>(
                await _notificationsApi.GetUnreadCountAsync(cancellationToken),
                false,
                null);
        }

        return await _offline.ReadAsync(
            CacheKeys.User(CacheKeys.BarberNotificationsUnread),
            token => _notificationsApi.GetUnreadCountAsync(token),
            CacheDurations.UserData,
            cancellationToken);
    }

    /// <summary>
    /// Пересчитывает пометку о сохранённых данных по тому, что реально показано на экране.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Учитывается гейт: показанное состояние (кабинет, отказ по роли или онбординг) задаёт
    /// сохранённый <c>/me</c>, поэтому его кэш включает пометку. Счётчик непрочитанных
    /// добавляет свой момент, только пока бейдж виден: скрытое число пометки не требует.
    /// </para>
    /// <para>
    /// Если показано несколько кэшированных ответов, берётся самый ранний: пометка говорит о
    /// худшем возрасте данных на экране, а не о лучшем.
    /// </para>
    /// </remarks>
    private void UpdateOfflineNotice()
    {
        var earliest = _meCachedAt;

        if (IsReady && HasUnread)
        {
            earliest = Earliest(earliest, _unreadCachedAt);
        }

        if (earliest == _offlineSavedAt)
        {
            return;
        }

        _offlineSavedAt = earliest;

        OnPropertyChanged(nameof(OfflineNotice));
        OnPropertyChanged(nameof(HasOfflineNotice));
    }

    /// <summary>
    /// Выбирает более ранний из двух моментов сохранения.
    /// </summary>
    /// <param name="left">Первый момент или <c>null</c>.</param>
    /// <param name="right">Второй момент или <c>null</c>.</param>
    /// <returns>Самый ранний из заданных моментов либо <c>null</c>.</returns>
    private static DateTimeOffset? Earliest(DateTimeOffset? left, DateTimeOffset? right)
    {
        if (left is null)
        {
            return right;
        }

        if (right is null)
        {
            return left;
        }

        return left < right ? left : right;
    }

    /// <summary>
    /// Одна попытка цикла: перечитывает <c>/me</c> и обновляет гейт.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё попытка.</returns>
    private Task<ApiFailureKind> RetryMeAsync(CancellationToken cancellationToken) =>
        LoadMeAsync(silent: false, cancellationToken);

    /// <summary>
    /// Переключает строку «Пробуем снова…» вслед за состоянием цикла.
    /// </summary>
    private void OnAutoRetryStateChanged(object? sender, EventArgs e) =>
        IsAutoRetrying = _autoRetry.IsRunning;
}
