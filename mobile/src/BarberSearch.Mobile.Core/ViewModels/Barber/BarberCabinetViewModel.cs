using System.Net;
using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Contracts.BarberProfiles.BarberSchedule;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfile;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Api.Barber;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Media;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Support;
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
/// Шапка показывает личность мастера: имя и аватар из собственной карточки и признак
/// рабочего дня. Это украшение, а не условие гейта: сбой чтения карточки или расписания
/// не показывает ошибку и не запускает автоповтор, а имя молча остаётся прежним либо
/// откатывается к email из <c>/me</c>. Карточка и расписание перечитываются после каждой
/// проверки, поэтому возврат из «Профиля» и «Расписания» обновляет шапку.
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
    private readonly IBarberProfileApi? _profileApi;
    private readonly IBarberScheduleApi? _scheduleApi;
    private readonly TimeProvider _timeProvider;
    private readonly BarberSearchApiOptions? _apiOptions;

    /// <summary>
    /// Общий счётчик непрочитанных сообщений поддержки; <c>null</c> — вход «Поддержка»
    /// остаётся без бейджа, а кабинет работает как прежде.
    /// </summary>
    private readonly ISupportUnreadService? _supportUnread;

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
    /// Собственная карточка мастера для шапки; <c>null</c> — ещё не прочитана или чтение
    /// не удалось. Сбой не стирает ранее прочитанное.
    /// </summary>
    private BarberProfileResponse? _headerProfile;

    /// <summary>
    /// Профиль, к которому относится показанная шапка. Новый идентификатор сбрасывает
    /// прежние имя, аватар и статус рабочего дня.
    /// </summary>
    private Guid? _headerProfileId;

    /// <summary>
    /// Сегодня — рабочий день мастера хотя бы в одном салоне. Как и шапка, украшение:
    /// при сбое расписания остаётся прежним, а до первого успешного чтения — <c>false</c>.
    /// </summary>
    private bool _isWorkingDayToday;

    /// <summary>
    /// Поколение чтения шапки: ответ устаревшего чтения не должен перезаписать новый.
    /// </summary>
    private int _headerGeneration;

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
    /// <param name="profileApi">
    /// Собственная карточка мастера для шапки; <c>null</c> — имя остаётся email.
    /// </param>
    /// <param name="scheduleApi">
    /// Расписание мастера для признака рабочего дня; <c>null</c> — статус всегда выходной.
    /// </param>
    /// <param name="timeProvider">
    /// Часы для «сегодня» в поясе салона; <c>null</c> — системные часы.
    /// </param>
    /// <param name="apiOptions">
    /// Базовый адрес для абсолютного URL аватара; <c>null</c> — аватар не показывается.
    /// </param>
    /// <param name="supportUnread">
    /// Счётчик непрочитанных сообщений поддержки для строки «Поддержка» и вкладки «Ещё»;
    /// <c>null</c> — бейджа поддержки нет. Параметр необязательный и стоит последним, чтобы
    /// существующие вызовы (DI и тесты) не менялись.
    /// </param>
    public BarberCabinetViewModel(
        IAccountApi accountApi,
        IBarberNotificationsApi notificationsApi,
        TokenSession session,
        AutoRetryLoop? autoRetry = null,
        IOfflineReader? offline = null,
        IBarberProfileApi? profileApi = null,
        IBarberScheduleApi? scheduleApi = null,
        TimeProvider? timeProvider = null,
        BarberSearchApiOptions? apiOptions = null,
        ISupportUnreadService? supportUnread = null)
    {
        ArgumentNullException.ThrowIfNull(accountApi);
        ArgumentNullException.ThrowIfNull(notificationsApi);
        ArgumentNullException.ThrowIfNull(session);

        _accountApi = accountApi;
        _notificationsApi = notificationsApi;
        _session = session;
        _offline = offline;
        _profileApi = profileApi;
        _scheduleApi = scheduleApi;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _apiOptions = apiOptions;
        _supportUnread = supportUnread;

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
    /// Имя мастера для шапки кабинета: из собственной карточки, иначе email аккаунта.
    /// </summary>
    public string BarberHeaderName
    {
        get
        {
            var profileName = _headerProfile?.DisplayName;

            return string.IsNullOrWhiteSpace(profileName)
                ? DisplayName ?? string.Empty
                : profileName;
        }
    }

    /// <summary>
    /// Абсолютный адрес аватара мастера для шапки; <c>null</c>, когда фото нет или адрес
    /// собрать нельзя.
    /// </summary>
    /// <remarks>
    /// Адрес строится из базового адреса API и сырого <c>avatarUrl</c> карточки с вариантом
    /// <c>md</c>. Без настроек API или с нечитаемым адресом шапка остаётся с инициалами.
    /// </remarks>
    public string? BarberHeaderAvatarUrl
    {
        get
        {
            var raw = _headerProfile?.AvatarUrl;

            if (string.IsNullOrWhiteSpace(raw) || _apiOptions is null)
            {
                return null;
            }

            try
            {
                var resolved = MediaUrl.Resolve(
                    _apiOptions.BaseAddress,
                    MediaUrl.Resize(raw, "md"));

                return string.IsNullOrWhiteSpace(resolved) ? null : resolved;
            }
            catch (Exception exception) when (exception is ArgumentException or UriFormatException)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Есть ли аватар для шапки: тогда показывается фото, иначе инициалы.
    /// </summary>
    public bool HasBarberHeaderAvatar => !string.IsNullOrWhiteSpace(BarberHeaderAvatarUrl);

    /// <summary>
    /// Инициалы для заглушки аватара в шапке.
    /// </summary>
    public string BarberHeaderInitials => BarberText.Initials(BarberHeaderName);

    /// <summary>
    /// Сегодня мастер работает хотя бы в одном своём салоне.
    /// </summary>
    /// <remarks>
    /// Зелёная точка шапки значит только «сегодня рабочий день», а не «сейчас идёт смена».
    /// «Сегодня» считается в поясе каждого салона; неизвестный пояс салона считается
    /// нерабочим днём. Отпуск, покрывающий текущий момент, исключение на дату, недельный
    /// шаблон и часы работы салона повторяют серверную рамку рабочего дня.
    /// </remarks>
    public bool IsWorkingDayToday => _isWorkingDayToday;

    /// <summary>
    /// Подпись статуса рабочего дня для шапки: «Сегодня рабочий день» или «Сегодня выходной».
    /// </summary>
    public string WorkingDayStatusText => Loc.T(
        IsWorkingDayToday ? "Сегодня рабочий день" : "Сегодня выходной");

    /// <summary>
    /// Описание шапки для экранного диктора: имя мастера и статус дня.
    /// </summary>
    public string BarberHeaderAccessibilityText => Loc.T(
        "{0}, {1}",
        BarberHeaderName,
        WorkingDayStatusText);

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
    /// Число непрочитанных сообщений поддержки для входа «Поддержка» в меню «Ещё».
    /// </summary>
    /// <remarks>
    /// Счётчик общий с клиентской вкладкой «Сообщения»: это тот же singleton
    /// <see cref="ISupportUnreadService"/>, поэтому бейдж мастера и бейдж вкладки не
    /// расходятся, а сервис сам следит за сессией и кэшем.
    /// </remarks>
    public int SupportUnreadCount => _supportUnread?.Count ?? 0;

    /// <summary>
    /// Есть ли непрочитанные сообщения поддержки: бейдж показывается только тогда.
    /// </summary>
    public bool HasSupportUnread => SupportUnreadCount > 0;

    /// <summary>
    /// Подпись бейджа поддержки: пустая строка при нуле, до 99 цифрами, дальше «99+».
    /// </summary>
    public string SupportUnreadBadgeText => _supportUnread?.BadgeText ?? string.Empty;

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

        // Счётчик поддержки обновляется вместе со счётчиком уведомлений: страница зовёт
        // этот метод на появлении, возврате из фона и по минутному таймеру, поэтому бейдж
        // «Поддержки» в меню «Ещё» живёт по тем же правилам, что и колокольчик.
        await RefreshSupportUnreadAsync(cancellationToken);
    }

    /// <summary>
    /// Тихо обновляет счётчик непрочитанных сообщений поддержки и сообщает об изменении
    /// свойств бейджа.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Задача чтения счётчика.</returns>
    private async Task RefreshSupportUnreadAsync(CancellationToken cancellationToken = default)
    {
        if (_supportUnread is not null)
        {
            try
            {
                // Сервис сам гасит сетевые и сессионные сбои; страховка нужна, чтобы даже
                // неожиданное исключение не превратило кабинет в экран ошибки.
                await _supportUnread.RefreshAsync(cancellationToken);
            }
            catch (Exception)
            {
                // Бейдж поддержки — подсказка, а не данные кабинета.
            }
        }

        // Свойства считаются из сервиса при чтении, поэтому после чтения им нужно явное
        // уведомление: иначе привязка не перечитает счётчик.
        OnPropertyChanged(nameof(SupportUnreadCount));
        OnPropertyChanged(nameof(HasSupportUnread));
        OnPropertyChanged(nameof(SupportUnreadBadgeText));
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
    /// Email из <c>/me</c> изменился: пересчитываются имя шапки и его производные.
    /// </summary>
    partial void OnDisplayNameChanged(string value) => NotifyHeaderChanged();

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
        ResetHeaderState();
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

            if (IsReady && BarberProfileId is { } profileId)
            {
                // Шапка читается сразу после гейта и не держит его: карточка и расписание
                // стартуют вместе со счётчиком, а их сбой остаётся внутри LoadHeaderAsync.
                var headerTask = LoadHeaderAsync(profileId, cancellationToken);

                // Счётчик не должен унаследовать токен попытки: цикл уже остановлен,
                // и отмена его запуска не имеет права оборвать бейдж успешной загрузки.
                await RefreshUnreadAsync(CancellationToken.None);
                await headerTask;
            }
            else if (_headerProfileId is not null)
            {
                // Профиль пропал или роль сменилась: чужие имя и статус в шапке не остаются.
                ResetHeaderState();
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
        ResetHeaderState();
    }

    /// <summary>
    /// Обнуляет шапку: имя снова берётся из email, аватар и рабочий день скрываются.
    /// </summary>
    /// <remarks>
    /// Поколение чтения растёт, поэтому ответ шапки, начатый до сброса, уже не применится.
    /// </remarks>
    private void ResetHeaderState()
    {
        _headerGeneration++;
        _headerProfile = null;
        _headerProfileId = null;
        _isWorkingDayToday = false;
        NotifyHeaderChanged();
    }

    /// <summary>
    /// Читает карточку и расписание мастера для шапки, не давая сбою выйти наружу.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Оба чтения стартуют вместе: карточка даёт имя и аватар, расписание — статус рабочего
    /// дня. Сбой любого из них значит лишь «оставить прежнее значение», поэтому гейт не
    /// падает, ошибка не показывается и автоповтор не взводится.
    /// </para>
    /// <para>
    /// Новый профиль сбрасывает старую шапку до чтения: при неудаче имя честно откатится к
    /// email нового аккаунта, а не покажет чужое. Для того же профиля неудача сохраняет
    /// последнее успешное имя, аватар и статус.
    /// </para>
    /// </remarks>
    /// <param name="profileId">Профиль мастера из <c>/me</c>.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task LoadHeaderAsync(Guid profileId, CancellationToken cancellationToken)
    {
        if (_headerProfileId != profileId)
        {
            ResetHeaderState();
            _headerProfileId = profileId;
        }

        var generation = ++_headerGeneration;
        var profileTask = ReadHeaderProfileAsync(profileId, cancellationToken);
        var scheduleTask = ReadHeaderScheduleAsync(profileId, cancellationToken);

        await Task.WhenAll(profileTask, scheduleTask);

        if (BarberProfileId != profileId || generation != _headerGeneration)
        {
            return;
        }

        var changed = false;

        if (profileTask.Result is { } profile)
        {
            _headerProfile = profile;
            changed = true;
        }

        if (scheduleTask.Result is { } schedule)
        {
            _isWorkingDayToday = IsWorkingDay(schedule, _timeProvider.GetUtcNow());
            changed = true;
        }

        if (changed)
        {
            NotifyHeaderChanged();
        }
    }

    /// <summary>
    /// Читает собственную карточку мастера; сбой даёт <c>null</c>.
    /// </summary>
    /// <param name="profileId">Идентификатор профиля.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Карточка либо <c>null</c>, если клиент не передан или чтение не удалось.</returns>
    private async Task<BarberProfileResponse?> ReadHeaderProfileAsync(
        Guid profileId,
        CancellationToken cancellationToken)
    {
        if (_profileApi is null)
        {
            return null;
        }

        try
        {
            return await _profileApi.GetOwnAsync(profileId, cancellationToken);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Читает расписание мастера в окне вокруг текущих UTC-суток; сбой даёт <c>null</c>.
    /// </summary>
    /// <remarks>
    /// Окно — минус и плюс сутки от сегодняшней UTC-даты: локальное «сегодня» любого пояса
    /// салона попадает внутрь него, поэтому исключение на дату не потеряется из-за
    /// смещения часового пояса.
    /// </remarks>
    /// <param name="profileId">Идентификатор профиля.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Расписание либо <c>null</c>, если клиент не передан или чтение не удалось.</returns>
    private async Task<BarberScheduleResponse?> ReadHeaderScheduleAsync(
        Guid profileId,
        CancellationToken cancellationToken)
    {
        if (_scheduleApi is null)
        {
            return null;
        }

        var today = DateOnly.FromDateTime(_timeProvider.GetUtcNow().UtcDateTime);

        try
        {
            return await _scheduleApi.GetAsync(
                profileId,
                today.AddDays(-1),
                today.AddDays(1),
                cancellationToken);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Рабочий ли сегодня день хотя бы в одном салоне мастера.
    /// </summary>
    /// <remarks>
    /// Отпуск профиля, покрывающий текущий момент, делает нерабочими все салоны: границы
    /// UTC-инстанты и сравниваются с текущим моментом напрямую.
    /// </remarks>
    /// <param name="schedule">Расписание мастера.</param>
    /// <param name="now">Текущий момент.</param>
    /// <returns><c>true</c>, если мастер работает сегодня хотя бы в одном салоне.</returns>
    private static bool IsWorkingDay(BarberScheduleResponse schedule, DateTimeOffset now)
    {
        if (schedule.Salons is null || schedule.Salons.Count == 0)
        {
            return false;
        }

        if (schedule.TimeOffs is not null)
        {
            foreach (var timeOff in schedule.TimeOffs)
            {
                if (timeOff.StartAt <= now && now < timeOff.EndAt)
                {
                    return false;
                }
            }
        }

        foreach (var salon in schedule.Salons)
        {
            if (IsSalonWorkingToday(salon, now))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Рабочий ли сегодня день в одном салоне.
    /// </summary>
    /// <remarks>
    /// «Сегодня» считается в поясе салона; неизвестный пояс — нерабочий день, а не
    /// исключение. Исключение на дату перекрывает недельный шаблон, отсутствующий день
    /// шаблона — выходной. Поверх окна применяются часы работы салона.
    /// </remarks>
    /// <param name="salon">Салон из расписания.</param>
    /// <param name="now">Текущий момент.</param>
    /// <returns><c>true</c>, если салон открыт для мастера сегодня.</returns>
    private static bool IsSalonWorkingToday(
        BarberScheduleSalonResponse salon,
        DateTimeOffset now)
    {
        var timeZone = SalonClock.TryResolve(salon.TimeZoneId);

        if (timeZone is null)
        {
            return false;
        }

        var localNow = TimeZoneInfo.ConvertTime(now, timeZone);
        var today = DateOnly.FromDateTime(localNow.DateTime);
        var exception = salon.Exceptions?.FirstOrDefault(item => item.Date == today);
        TimeOnly start;
        TimeOnly end;

        if (exception is not null)
        {
            if (exception.IsDayOff)
            {
                return false;
            }

            start = exception.StartTime;
            end = exception.EndTime;
        }
        else
        {
            var day = salon.Weekly?.FirstOrDefault(item => item.DayOfWeek == today.DayOfWeek);

            if (day is null || day.IsDayOff)
            {
                return false;
            }

            start = day.StartTime;
            end = day.EndTime;
        }

        return OverlapsSalonHours(start, end, salon.WorkingHours, today.DayOfWeek);
    }

    /// <summary>
    /// Пересекается ли окно мастера с часами работы салона на этот день.
    /// </summary>
    /// <remarks>
    /// Рамка действует только при полной неделе из семи строк. Выходной салона закрывает
    /// день, отсутствие нужного дня в рамке её не применяет. Пустое пересечение окон —
    /// нерабочий день, как в серверной <c>SalonHoursFrame</c>: окно, кончающееся ровно в
    /// открытие салона, с ним не пересекается.
    /// </remarks>
    /// <param name="barberStart">Начало окна мастера.</param>
    /// <param name="barberEnd">Конец окна мастера.</param>
    /// <param name="workingHours">Часы салона; <c>null</c> или неполная неделя — не заданы.</param>
    /// <param name="dayOfWeek">День недели салона.</param>
    /// <returns><c>true</c>, если окно мастера попадает в часы салона.</returns>
    private static bool OverlapsSalonHours(
        TimeOnly barberStart,
        TimeOnly barberEnd,
        IReadOnlyList<BarberScheduleDayResponse>? workingHours,
        DayOfWeek dayOfWeek)
    {
        if (workingHours is null || workingHours.Count != 7)
        {
            return true;
        }

        var salonDay = workingHours.FirstOrDefault(day => day.DayOfWeek == dayOfWeek);

        if (salonDay is null)
        {
            return true;
        }

        if (salonDay.IsDayOff)
        {
            return false;
        }

        var start = barberStart > salonDay.StartTime ? barberStart : salonDay.StartTime;
        var end = barberEnd < salonDay.EndTime ? barberEnd : salonDay.EndTime;

        return end > start;
    }

    /// <summary>
    /// Поднимает уведомления обо всех свойствах шапки.
    /// </summary>
    private void NotifyHeaderChanged()
    {
        OnPropertyChanged(nameof(BarberHeaderName));
        OnPropertyChanged(nameof(BarberHeaderAvatarUrl));
        OnPropertyChanged(nameof(HasBarberHeaderAvatar));
        OnPropertyChanged(nameof(BarberHeaderInitials));
        OnPropertyChanged(nameof(IsWorkingDayToday));
        OnPropertyChanged(nameof(WorkingDayStatusText));
        OnPropertyChanged(nameof(BarberHeaderAccessibilityText));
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
