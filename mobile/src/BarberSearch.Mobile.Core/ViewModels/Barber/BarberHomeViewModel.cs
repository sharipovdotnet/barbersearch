using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfile;
using BarberSearch.Contracts.Bookings.Barber;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.Bookings;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Barber;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels.Barber;

/// <summary>
/// Раздел «Главная» кабинета мастера: приветствие, сегодняшняя сводка, ближайший клиент
/// и напоминание о проверке профиля.
/// </summary>
/// <remarks>
/// <para>
/// Раздел намеренно читает ровно столько же, сколько показывает: одну первую страницу
/// «Ближайших» записей и собственную карточку мастера. Сводка дня повторяет правила ленты
/// «Записи» (<see cref="BarberBookingsViewModel"/>): только живые записи текущего
/// календарного дня в поясе устройства, без дублей, по началу визита. Поэтому число и сумма
/// на «Главной» не расходятся с «Записями» на том же экране.
/// </para>
/// <para>
/// Неудача чтения профиля не ломает сводку: без имени показывается общее приветствие, а
/// состояние проверки остаётся прежним. Ошибку показывает только чтение записей: именно без
/// него разделу нечего показать. Повторяемый сбой записей поднимает
/// <see cref="AutoRetryLoop"/> только на время, пока раздел активен.
/// </para>
/// <para>
/// Данные длятся до смены профиля мастера: <see cref="Initialize"/> для нового
/// идентификатора останавливает повтор, отменяет и обесценивает чтения прошлого профиля и
/// стирает показанное, чтобы чужая сводка не мелькнула на новом экране.
/// </para>
/// </remarks>
public sealed partial class BarberHomeViewModel : ObservableObject, IBarberCabinetSection
{
    private static string LoadFailedText => Loc.T("Не удалось загрузить главную.");

    private readonly IBarberBookingsApi _bookingsApi;
    private readonly IBarberProfileApi _profileApi;
    private readonly TimeProvider _timeProvider;
    private readonly AutoRetryLoop _homeAutoRetry;

    private Guid _profileId = Guid.Empty;
    private bool _isActive;
    private bool _isLoading;
    private bool _hasLoaded;
    private bool _hasProfile;
    private bool _isVerified;
    private string? _displayName;
    private int _visits;
    private decimal _revenue;
    private string? _nextClientText;
    private CancellationTokenSource? _loadCts;
    private int _generation;
    private ApiFailureKind _failureKind;

    /// <summary>
    /// Создаёт раздел «Главная».
    /// </summary>
    /// <param name="bookingsApi">Первая страница «Ближайших» записей мастера.</param>
    /// <param name="profileApi">Собственная карточка мастера: имя и признак проверки.</param>
    /// <param name="timeProvider">Часы: от них зависят «сегодня» и ближайший клиент.</param>
    /// <param name="homeRetry">
    /// Цикл повтора чтения записей; <c>null</c> — собственный цикл.
    /// </param>
    public BarberHomeViewModel(
        IBarberBookingsApi bookingsApi,
        IBarberProfileApi profileApi,
        TimeProvider timeProvider,
        AutoRetryLoop? homeRetry = null)
    {
        ArgumentNullException.ThrowIfNull(bookingsApi);
        ArgumentNullException.ThrowIfNull(profileApi);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _bookingsApi = bookingsApi;
        _profileApi = profileApi;
        _timeProvider = timeProvider;

        _homeAutoRetry = homeRetry ?? new AutoRetryLoop();
        _homeAutoRetry.StateChanged += OnHomeAutoRetryStateChanged;
    }

    /// <inheritdoc />
    public Guid? BarberProfileId => _profileId == Guid.Empty ? null : _profileId;

    /// <summary>
    /// Приветствие: «Здравствуйте, Тимур» либо «Здравствуйте», пока имени нет.
    /// </summary>
    public string GreetingText => string.IsNullOrWhiteSpace(_displayName)
        ? Loc.T("Здравствуйте")
        : Loc.T("Здравствуйте, {0}", _displayName);

    /// <summary>
    /// Сегодняшняя дата в поясе устройства: «сб, 15 ноября».
    /// </summary>
    public string TodayDateText => SalonClock.FormatWeekdayDate(DeviceTodayNow());

    /// <summary>
    /// Сводка дня: «2 визита · 4 800 ₽».
    /// </summary>
    public string SummaryText => BarberCabinetText.Summary(_visits, _revenue);

    /// <summary>
    /// Строка о ближайшем клиенте; <c>null</c>, когда на сегодня его больше нет.
    /// </summary>
    public string? NextClientText => _nextClientText;

    /// <summary>
    /// Есть ближайший клиент.
    /// </summary>
    public bool HasNextClient => _nextClientText is not null;

    /// <summary>
    /// Пустой день: «На сегодня записей нет.».
    /// </summary>
    [SuppressMessage(
        "Performance",
        "CA1822:Mark members as static",
        Justification = "Свойство связано XAML: статическое свойство сломало бы привязку.")]
    public string EmptyText => Loc.T("На сегодня записей нет.");

    /// <summary>
    /// Показывать напоминание о проверке: карточка прочитана и ещё не подтверждена.
    /// </summary>
    /// <remarks>
    /// До успешного чтения профиля напоминания нет: незнание состояния не повод говорить
    /// мастеру о проверке.
    /// </remarks>
    public bool ShowVerificationNotice => _hasProfile && !_isVerified;

    /// <summary>
    /// Текст напоминания о проверке профиля.
    /// </summary>
    [SuppressMessage(
        "Performance",
        "CA1822:Mark members as static",
        Justification = "Свойство связано XAML: статическое свойство сломало бы привязку.")]
    public string VerificationNoticeText => Loc.T(
        "Профиль на проверке. Заполняйте карточку — она появится в поиске после подтверждения администратором.");

    /// <summary>
    /// Идёт первое чтение: на экране индикатор.
    /// </summary>
    [ObservableProperty]
    private bool _isFirstLoading;

    /// <summary>
    /// Причина неудачи чтения записей; <c>null</c>, когда читать удалось или показана
    /// прежняя сводка.
    /// </summary>
    [ObservableProperty]
    private string? _errorMessage;

    /// <summary>
    /// Цикл сам повторяет упавшее чтение записей.
    /// </summary>
    [ObservableProperty]
    private bool _isAutoRetrying;

    /// <summary>
    /// Показывать карточку ошибки: первое чтение не удалось и сводки ещё нет.
    /// </summary>
    public bool ShowError => !IsFirstLoading && ErrorMessage is not null && !_hasLoaded;

    /// <summary>
    /// Показывать содержимое: первое чтение когда-либо удалось.
    /// </summary>
    public bool ShowContent => !IsFirstLoading && _hasLoaded;

    /// <summary>
    /// Показывать пустой день: содержимое есть, а визитов на сегодня нет.
    /// </summary>
    public bool ShowEmpty => ShowContent && _visits == 0;

    /// <summary>
    /// Показывать сводку: содержимое есть и визиты на сегодня есть.
    /// </summary>
    public bool HasVisits => ShowContent && _visits > 0;

    /// <summary>
    /// Цикл повтора записей: тестам нужны состояние и завершение.
    /// </summary>
    internal AutoRetryLoop HomeAutoRetry => _homeAutoRetry;

    /// <summary>
    /// Завершается, когда цикл повтора записей останавливается.
    /// </summary>
    internal Task HomeRetryCompletion => _homeAutoRetry.Completion;

    /// <inheritdoc />
    public void Initialize(Guid barberProfileId)
    {
        if (_profileId == barberProfileId)
        {
            OnPropertyChanged(nameof(BarberProfileId));

            return;
        }

        StopHomeAutoRetry();

        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;

        _generation++;

        _profileId = barberProfileId;
        _isActive = false;
        _isLoading = false;
        _hasLoaded = false;

        // Имя и состояние проверки принадлежали прошлому профилю: чужое приветствие и
        // чужое «Профиль на проверке» на новом экране были бы ложью.
        _hasProfile = false;
        _isVerified = false;
        _displayName = null;
        _visits = 0;
        _revenue = 0m;
        _nextClientText = null;
        _failureKind = ApiFailureKind.None;

        IsFirstLoading = false;
        IsAutoRetrying = false;
        ErrorMessage = null;

        NotifyHomeState();
        OnPropertyChanged(nameof(BarberProfileId));
    }

    /// <inheritdoc />
    public async Task ActivateAsync(CancellationToken cancellationToken = default)
    {
        if (_profileId == Guid.Empty)
        {
            return;
        }

        _isActive = true;

        if (_isLoading)
        {
            return;
        }

        // Тихий путь выбирает уже показанная сводка: содержимое остаётся на экране, пока
        // читается новая, а индикатор первого чтения не мигает.
        await LoadHomeAsync(_hasLoaded, cancellationToken);
    }

    /// <summary>
    /// Тихо перечитывает раздел по таймеру страницы.
    /// </summary>
    /// <remarks>
    /// Вызывается каждые тридцать секунд, пока раздел виден. Обновление уступает первому
    /// чтению и запускается только после успешного чтения: до него показать нечего. Сбой
    /// ничего не стирает и ничего не показывает: прежняя сводка остаётся до ответа, а
    /// причина ошибки не выводится, потому что человек не запускал чтение.
    /// </remarks>
    /// <returns>Задача чтения.</returns>
    public async Task AutoRefreshAsync()
    {
        if (_profileId == Guid.Empty || !_hasLoaded || _isLoading)
        {
            return;
        }

        await LoadHomeAsync(silent: true, CancellationToken.None);
    }

    /// <inheritdoc />
    public void Deactivate()
    {
        _isActive = false;

        StopHomeAutoRetry();
    }

    /// <summary>
    /// Перечитывает записей по кнопке — сразу, без паузы цикла.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task RetryAsync(CancellationToken cancellationToken)
    {
        if (_profileId == Guid.Empty || _isLoading)
        {
            return;
        }

        StopHomeAutoRetry();

        await LoadHomeAsync(_hasLoaded, cancellationToken);
    }

    /// <summary>
    /// Читает первую страницу записей и карточку мастера и пересобирает сводку.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Оба чтения стартуют вместе: карточка нужна только имени и напоминанию, а сводка
    /// важнее. Неудача карточки поглощается здесь же — раздел остаётся рабочим, — поэтому
    /// ошибкой чтения может стать только страница записей.
    /// </para>
    /// <para>
    /// Новая попытка поднимает поколение и отменяет прошлое чтение: ответ прошлого профиля
    /// или устаревшего чтения не имеет права перезаписать уже показанное.
    /// </para>
    /// </remarks>
    /// <param name="silent">Тихое обновление уже показанной сводки.</param>
    /// <param name="cancellationToken">Токен отмены экрана.</param>
    /// <returns>Вид сбоя: по нему решают кнопка и цикл повтора.</returns>
    private async Task<ApiFailureKind> LoadHomeAsync(
        bool silent,
        CancellationToken cancellationToken)
    {
        var generation = ++_generation;
        var cts = StartRequest(cancellationToken);

        _isLoading = true;

        if (silent)
        {
            // Тихая попытка могла отменить незакончившееся первое чтение: индикатор
            // принадлежал отменённому запросу и не должен остаться включённым.
            IsFirstLoading = false;
        }
        else
        {
            IsFirstLoading = true;
            ErrorMessage = null;
        }

        var profileTask = ReadProfileAsync(cts.Token);
        var kind = ApiFailureKind.None;

        try
        {
            var page = await _bookingsApi.GetAsync(
                scope: "upcoming",
                cursor: null,
                pageSize: 20,
                cancellationToken: cts.Token);
            var profile = await profileTask;

            if (generation != _generation)
            {
                return ApiFailureKind.None;
            }

            ApplyProfile(profile);
            ApplyDay(page.Items);

            _hasLoaded = true;
            _failureKind = ApiFailureKind.None;
            ErrorMessage = null;
        }
        catch (Exception exception)
        {
            // Карточка могла ещё читаться: дожидаемся её, чтобы освобождение источника
            // отмены не застало незавершённое чтение. Сама она не бросает.
            await profileTask;

            if (generation != _generation)
            {
                return ApiFailureKind.None;
            }

            kind = ApiFailureClassifier.Classify(exception, cts.Token);

            if (kind != ApiFailureKind.None)
            {
                _failureKind = kind;

                // Тихий повтор не стирает уже показанную сводку: причина нужна только
                // пустому экрану, где она объясняет отсутствие данных.
                if (!_hasLoaded)
                {
                    ErrorMessage = BarberCabinetText.ReadError(exception, LoadFailedText);
                }
            }
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
            {
                _loadCts = null;
                _isLoading = false;
                IsFirstLoading = false;
            }

            cts.Dispose();
            NotifyHomeState();
        }

        if (kind.IsRetryable())
        {
            TryStartHomeAutoRetry();
        }
        else
        {
            // Успех, окончательный отказ и отмена одинаково снимают повтор: повторять
            // нечего либо повтор уже не поможет.
            StopHomeAutoRetry();
        }

        return kind;
    }

    /// <summary>
    /// Читает собственную карточку мастера, не давая её сбою выйти наружу.
    /// </summary>
    /// <remarks>
    /// Имя и состояние проверки — украшение сводки, а не условие её показа. Любой сбой здесь
    /// значит лишь «оставить как было»: имя остаётся прежним (или общим), а повторить
    /// чтение можно на следующей активации.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены чтения.</param>
    /// <returns>Карточка либо <c>null</c>, если прочитать не удалось.</returns>
    private async Task<BarberProfileResponse?> ReadProfileAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await _profileApi.GetOwnAsync(_profileId, cancellationToken);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Применяет карточку мастера: имя и признак проверки.
    /// </summary>
    /// <param name="profile">Прочитанная карточка; <c>null</c> — оставить прежнее состояние.</param>
    private void ApplyProfile(BarberProfileResponse? profile)
    {
        if (profile is null)
        {
            return;
        }

        _hasProfile = true;
        _displayName = profile.DisplayName;
        _isVerified = profile.IsVerified;
    }

    /// <summary>
    /// Пересобирает сводку дня из первой страницы «Ближайших».
    /// </summary>
    /// <remarks>
    /// Правила те же, что у ленты «Записи»: календарный день в поясе устройства, живые
    /// статусы, без дублей, порядок по началу визита, затем по идентификатору. Ближайший
    /// клиент — первая упорядоченная запись, которая ещё не закончилась.
    /// </remarks>
    /// <param name="bookings">Записи первой страницы «Ближайших».</param>
    private void ApplyDay(IReadOnlyList<BarberBookingResponse> bookings)
    {
        var now = _timeProvider.GetUtcNow();
        var today = DeviceToday(now);
        var byId = new Dictionary<Guid, BarberBookingResponse>();

        foreach (var booking in bookings)
        {
            if (booking.Status is BookingStatus.Pending or BookingStatus.Confirmed
                && IsDeviceDay(booking.StartAt, today))
            {
                byId[booking.Id] = booking;
            }
        }

        var ordered = byId.Values
            .OrderBy(booking => booking.StartAt)
            .ThenBy(
                booking => booking.Id.ToString("D", CultureInfo.InvariantCulture),
                StringComparer.Ordinal)
            .ToList();

        var next = ordered.FirstOrDefault(booking => booking.EndAt > now);

        _visits = ordered.Count;
        _revenue = ordered.Sum(booking => booking.Price);
        _nextClientText = next is null
            ? null
            : BarberCabinetText.NextClient(
                next.StartAt,
                next.EndAt,
                now,
                SalonClock.TryResolve(next.Salon.TimeZoneId));
    }

    /// <summary>
    /// Начинает новое чтение, отменяя предыдущее.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены экрана.</param>
    /// <returns>Источник с связанным токеном.</returns>
    private CancellationTokenSource StartRequest(CancellationToken cancellationToken)
    {
        _loadCts?.Cancel();

        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        _loadCts = cts;

        return cts;
    }

    /// <summary>
    /// Запускает цикл повтора записей, если раздел виден и сбой повторяемый.
    /// </summary>
    private void TryStartHomeAutoRetry()
    {
        if (!_isActive
            || _profileId == Guid.Empty
            || !_failureKind.IsRetryable())
        {
            return;
        }

        _homeAutoRetry.Start(RetryHomeAsync);
    }

    /// <summary>
    /// Одна попытка цикла: тихо перечитывает раздел, не стирая показанное и причину.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены цикла.</param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё попытка.</returns>
    private async Task<ApiFailureKind> RetryHomeAsync(CancellationToken cancellationToken)
    {
        // Идёт другое чтение — не отменяем его попыткой цикла: вернём текущий вид сбоя,
        // и цикл решит, ждать ли следующего интервала.
        if (_isLoading)
        {
            return _failureKind;
        }

        return await LoadHomeAsync(silent: true, cancellationToken);
    }

    /// <summary>
    /// Останавливает цикл повтора и снимает индикатор «Пробуем снова…».
    /// </summary>
    private void StopHomeAutoRetry()
    {
        _homeAutoRetry.Stop();
        IsAutoRetrying = false;
    }

    /// <summary>
    /// Переключает строку «Пробуем снова…» вслед за циклом.
    /// </summary>
    private void OnHomeAutoRetryStateChanged(object? sender, EventArgs e) =>
        IsAutoRetrying = _homeAutoRetry.IsRunning;

    /// <summary>
    /// Поднимает уведомления обо всём, что зависит от сводки, имени и состояния чтения.
    /// </summary>
    private void NotifyHomeState()
    {
        OnPropertyChanged(nameof(TodayDateText));
        OnPropertyChanged(nameof(GreetingText));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(NextClientText));
        OnPropertyChanged(nameof(HasNextClient));
        OnPropertyChanged(nameof(ShowVerificationNotice));
        OnPropertyChanged(nameof(ShowError));
        OnPropertyChanged(nameof(ShowContent));
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(HasVisits));
    }

    /// <summary>
    /// Сегодняшняя дата в поясе устройства по текущим часам.
    /// </summary>
    private DateOnly DeviceTodayNow() => DeviceToday(_timeProvider.GetUtcNow());

    /// <summary>
    /// Сегодняшняя дата в поясе устройства.
    /// </summary>
    private static DateOnly DeviceToday(DateTimeOffset now) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, TimeZoneInfo.Local).DateTime);

    /// <summary>
    /// Момент попадает в заданную календарную дату устройства.
    /// </summary>
    private static bool IsDeviceDay(DateTimeOffset instant, DateOnly day) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, TimeZoneInfo.Local).DateTime) == day;

    /// <summary>
    /// Первое чтение закончилось: переключаются «содержимое» и «ошибка».
    /// </summary>
    partial void OnIsFirstLoadingChanged(bool value) => NotifyHomeState();

    /// <summary>
    /// Причина чтения изменилась: переключаются «содержимое» и «ошибка».
    /// </summary>
    partial void OnErrorMessageChanged(string? value) => NotifyHomeState();
}
