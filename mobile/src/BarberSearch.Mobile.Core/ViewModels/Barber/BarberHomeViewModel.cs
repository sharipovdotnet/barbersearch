using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfile;
using BarberSearch.Contracts.Bookings.Barber;
using BarberSearch.Domain.Bookings;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Barber;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels.Barber;

/// <summary>
/// Раздел «Главная» кабинета мастера: сегодняшний день, карточка визита, блок внимания
/// и напоминание о проверке профиля.
/// </summary>
/// <remarks>
/// <para>
/// Сегодняшний день собирается из обоих скоупов записей: завершённые визиты живут только
/// в «Истории», а просроченные подтверждённые уходят из «Ближайших» после серверного льготного
/// окна. Поэтому обе ленты читаются параллельно, страницами по 50 записей, с отсечением по
/// календарной дате устройства и дедупликацией по идентификатору; строка из «Ближайших»
/// свежее строки из «Истории», как и на «Записях». Сбой любого скоупа проваливает всё чтение:
/// неполный день на «Главной» выглядел бы фактом, а не дырой.
/// </para>
/// <para>
/// Неудача чтения профиля не ломает день: карточка нужна только напоминанию о проверке,
/// а его состояние остаётся прежним. Ошибку показывает только чтение записей: именно без
/// него разделу нечего показать. Повторяемый сбой записей поднимает
/// <see cref="AutoRetryLoop"/> только на время, пока раздел активен.
/// </para>
/// <para>
/// Данные длятся до смены профиля мастера: <see cref="Initialize"/> для нового
/// идентификатора останавливает повтор, отменяет и обесценивает чтения прошлого профиля и
/// стирает показанное, чтобы чужая сводка не мелькнула на новом экране.
/// </para>
/// <para>
/// После первого успешного чтения «Главная» всегда показывает полный шаблон дашборда:
/// карточка «Сегодня» и блок «Требуют внимания» не скрываются, а пустые позиции
/// заполняются нулями и дружелюбными заглушками. Поэтому <see cref="ShowDaySummary"/> и
/// <see cref="ShowAttention"/> совпадают с <see cref="ShowContent"/>, а на дне без записей
/// показываются «Свободный день», «0 визитов» и место ближайшего клиента.
/// </para>
/// </remarks>
public sealed partial class BarberHomeViewModel : ObservableObject, IBarberCabinetSection
{
    private const int ScopePageSize = 50;
    private const int MaxPagesPerScope = 20;
    private const string UpcomingScope = "upcoming";
    private const string PastScope = "past";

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
    private int _doneCount;
    private decimal _doneMoney;
    private int _remainingCount;
    private decimal _remainingMoney;
    private int _cancelledCount;
    private decimal _cancelledMoney;
    private int _pendingCount;
    private int _unclosedCount;
    private bool _hasHero;
    private string _heroStatusText = string.Empty;
    private string _heroTimingText = string.Empty;
    private string _heroTimeRangeText = string.Empty;
    private string _heroClientText = string.Empty;
    private string _heroMetaText = string.Empty;
    private bool _hasNextVisit;
    private string _nextVisitTimingText = string.Empty;
    private string _nextVisitTimeRangeText = string.Empty;
    private string _nextVisitClientText = string.Empty;
    private string _nextVisitMetaText = string.Empty;
    private CancellationTokenSource? _loadCts;
    private int _generation;
    private ApiFailureKind _failureKind;

    /// <summary>
    /// Создаёт раздел «Главная».
    /// </summary>
    /// <param name="bookingsApi">«Ближайшие» и «История» записей мастера.</param>
    /// <param name="profileApi">Собственная карточка мастера: имя и признак проверки.</param>
    /// <param name="timeProvider">Часы: от них зависят «сегодня», визит и внимание.</param>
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
    /// Сегодняшняя дата в поясе устройства: «Воскресенье, 27 декабря».
    /// </summary>
    public string TodayDateText => SalonClock.FormatDateCapitalized(DeviceTodayNow());

    /// <summary>
    /// Статус пустого героя: «Свободный день». Стоит на месте подписи карточки визита,
    /// когда на сегодня нет ни одного визита.
    /// </summary>
    [SuppressMessage(
        "Performance",
        "CA1822:Mark members as static",
        Justification = "Свойство связано XAML: статическое свойство сломало бы привязку.")]
    public string EmptyText => Loc.T("Свободный день");

    /// <summary>
    /// Подсказка пустого дня: «Запишите клиента, если он придёт без записи.».
    /// </summary>
    [SuppressMessage(
        "Performance",
        "CA1822:Mark members as static",
        Justification = "Свойство связано XAML: статическое свойство сломало бы привязку.")]
    public string EmptyHintText => Loc.T("Запишите клиента, если он придёт без записи.");

    /// <summary>
    /// Числовая позиция пустого героя: «0 визитов». Держит шаблон заполненным, пока
    /// визитов на сегодня нет.
    /// </summary>
    [SuppressMessage(
        "Performance",
        "CA1822:Mark members as static",
        Justification = "Свойство связано XAML: статическое свойство сломало бы привязку.")]
    public string EmptyVisitsText => Loc.Plural(PluralKey.Visits, 0);

    /// <summary>
    /// Заглушка карточки клиента пустого героя: «Здесь появится ближайший клиент».
    /// </summary>
    [SuppressMessage(
        "Performance",
        "CA1822:Mark members as static",
        Justification = "Свойство связано XAML: статическое свойство сломало бы привязку.")]
    public string EmptyClientText => Loc.T("Здесь появится ближайший клиент");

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
    /// Показывать пустой день: содержимое есть, а записей на сегодня нет (одни неявки
    /// не в счёт).
    /// </summary>
    /// <remarks>
    /// Неявки не делают день непустым: мастеру нечего делать с записью, которой не будет.
    /// Отмена же — третий показатель сводки дня, поэтому день с одной отменой не пуст.
    /// </remarks>
    public bool ShowEmpty => ShowContent
        && _doneCount == 0
        && _remainingCount == 0
        && _cancelledCount == 0
        && _pendingCount == 0
        && _unclosedCount == 0;

    /// <summary>
    /// Показывать сводку дня: совпадает с <see cref="ShowContent"/>. После успешного
    /// чтения карточка «Сегодня» видна всегда — и в пустой день с нулями, и в день,
    /// где есть только записи, требующие внимания.
    /// </summary>
    public bool ShowDaySummary => ShowContent;

    /// <summary>
    /// Завершённые визиты дня: «1 визит».
    /// </summary>
    public string DoneVisitsText => Loc.Plural(PluralKey.Visits, _doneCount);

    /// <summary>
    /// Сумма завершённых визитов дня: «2 400 ₽».
    /// </summary>
    public string DoneMoneyText => BarberText.Price(_doneMoney);

    /// <summary>
    /// Оставшиеся визиты дня: «2 визита».
    /// </summary>
    public string RemainingVisitsText => Loc.Plural(PluralKey.Visits, _remainingCount);

    /// <summary>
    /// Сумма оставшихся визитов дня: «4 800 ₽».
    /// </summary>
    public string RemainingMoneyText => BarberText.Price(_remainingMoney);

    /// <summary>
    /// Отменённые визиты дня: «1 отмена».
    /// </summary>
    public string CancelledVisitsText => Loc.Plural(PluralKey.Cancellations, _cancelledCount);

    /// <summary>
    /// Сумма отменённых визитов дня: «1 500 ₽».
    /// </summary>
    public string CancelledMoneyText => BarberText.Price(_cancelledMoney);

    /// <summary>
    /// Общая сумма дня: завершённые, оставшиеся и отменённые визиты.
    /// </summary>
    public string TotalMoneyText => BarberText.Price(TotalMoney);

    /// <summary>
    /// Денежная доля завершённых визитов в общей сумме дня, от 0 до 1.
    /// </summary>
    /// <remarks>
    /// Доли считаются по деньгам, а не по числу визитов: кольцо диаграммы делит общую
    /// сумму дня. При нулевой сумме все доли нулевые — кольцо показывает только дорожку.
    /// </remarks>
    public double DoneShare => ShareOf(_doneMoney);

    /// <summary>
    /// Денежная доля оставшихся визитов в общей сумме дня, от 0 до 1.
    /// </summary>
    public double RemainingShare => ShareOf(_remainingMoney);

    /// <summary>
    /// Денежная доля отменённых визитов в общей сумме дня, от 0 до 1.
    /// </summary>
    public double CancelledShare => ShareOf(_cancelledMoney);

    /// <summary>
    /// Есть текущий или следующий визит: карточка визита показывается.
    /// </summary>
    public bool ShowHeroVisit => _hasHero;

    /// <summary>
    /// Подпись карточки визита: «Идёт визит» или «Следующий клиент».
    /// </summary>
    public string HeroStatusText => _heroStatusText;

    /// <summary>
    /// Время карточки визита: остаток идущего либо отсчёт до следующего.
    /// </summary>
    public string HeroTimingText => _heroTimingText;

    /// <summary>
    /// Интервал визита в поясе салона: «10:00–11:00».
    /// </summary>
    public string HeroTimeRangeText => _heroTimeRangeText;

    /// <summary>
    /// Имя клиента карточки визита; пустое имя заменено на «Клиент».
    /// </summary>
    public string HeroClientText => _heroClientText;

    /// <summary>
    /// Услуга и салон карточки визита: «Стрижка · Klipp».
    /// </summary>
    public string HeroMetaText => _heroMetaText;

    /// <summary>
    /// Показывать блок следующего визита: карточка занята идущим визитом, а после него
    /// сегодня есть ещё живой визит.
    /// </summary>
    public bool ShowNextVisit => _hasNextVisit;

    /// <summary>
    /// Время следующего визита: обратный отсчёт до его начала.
    /// </summary>
    public string NextVisitTimingText => _nextVisitTimingText;

    /// <summary>
    /// Интервал следующего визита в поясе салона: «10:00–11:00».
    /// </summary>
    public string NextVisitTimeRangeText => _nextVisitTimeRangeText;

    /// <summary>
    /// Имя клиента следующего визита; пустое имя заменено на «Клиент».
    /// </summary>
    public string NextVisitClientText => _nextVisitClientText;

    /// <summary>
    /// Услуга и салон следующего визита: «Стрижка · Klipp».
    /// </summary>
    public string NextVisitMetaText => _nextVisitMetaText;

    /// <summary>
    /// Показывать строку «следующих визитов нет»: день не пуст, но визитов впереди нет.
    /// </summary>
    public bool ShowNoUpcoming => ShowContent && !ShowEmpty && !ShowHeroVisit;

    /// <summary>
    /// Текст строки без следующих визитов: «На сегодня всё» или «Следующих визитов нет».
    /// </summary>
    public string NoUpcomingText => _doneCount > 0
        && _pendingCount == 0
        && _unclosedCount == 0
        ? Loc.T("На сегодня всё")
        : Loc.T("Следующих визитов нет");

    /// <summary>
    /// Показывать блок внимания: совпадает с <see cref="ShowContent"/>. Блок остаётся на
    /// экране и без записей, требующих внимания, — тогда внутри стоит заглушка
    /// <see cref="ShowAttentionPlaceholder"/>.
    /// </summary>
    public bool ShowAttention => ShowContent;

    /// <summary>
    /// Показывать заглушку блока внимания: содержимое есть, а ждущих подтверждения и
    /// незакрытых визитов нет.
    /// </summary>
    public bool ShowAttentionPlaceholder => ShowContent
        && _pendingCount == 0
        && _unclosedCount == 0;

    /// <summary>
    /// Заголовок заглушки блока внимания: «Всё под контролем».
    /// </summary>
    [SuppressMessage(
        "Performance",
        "CA1822:Mark members as static",
        Justification = "Свойство связано XAML: статическое свойство сломало бы привязку.")]
    public string AttentionPlaceholderTitle => Loc.T("Всё под контролем");

    /// <summary>
    /// Текст заглушки блока внимания: «Сейчас нет записей, требующих внимания.».
    /// </summary>
    [SuppressMessage(
        "Performance",
        "CA1822:Mark members as static",
        Justification = "Свойство связано XAML: статическое свойство сломало бы привязку.")]
    public string AttentionPlaceholderText => Loc.T("Сейчас нет записей, требующих внимания.");

    /// <summary>
    /// Показывать строку записей, ожидающих подтверждения.
    /// </summary>
    public bool ShowPendingAttention => ShowContent && _pendingCount > 0;

    /// <summary>
    /// Строка записей, ожидающих подтверждения: «2 записи ждут подтверждения».
    /// </summary>
    public string PendingAttentionText => Loc.Plural(PluralKey.PendingBookings, _pendingCount);

    /// <summary>
    /// Показывать строку незакрытых визитов.
    /// </summary>
    public bool ShowUnclosedAttention => ShowContent && _unclosedCount > 0;

    /// <summary>
    /// Строка незакрытых визитов: «1 визит не закрыт».
    /// </summary>
    public string UnclosedAttentionText => Loc.Plural(PluralKey.UnclosedVisits, _unclosedCount);

    /// <summary>
    /// Цикл повтора записей: тестам нужны состояние и завершение.
    /// </summary>
    internal AutoRetryLoop HomeAutoRetry => _homeAutoRetry;

    /// <summary>
    /// Завершается, когда цикл повтора записей останавливается.
    /// </summary>
    internal Task HomeRetryCompletion => _homeAutoRetry.Completion;

    /// <summary>
    /// Общая сумма дня: завершённые, оставшиеся и отменённые визиты.
    /// </summary>
    private decimal TotalMoney => _doneMoney + _remainingMoney + _cancelledMoney;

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

        // Состояние проверки принадлежало прошлому профилю: чужое «Профиль на проверке»
        // на новом экране было бы ложью.
        _hasProfile = false;
        _isVerified = false;
        ResetDay();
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
    /// Перечитывает записи по кнопке — сразу, без паузы цикла.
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
    /// Читает сегодняшний день из обоих скоупов и карточку мастера и пересобирает состояние.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Все три чтения стартуют вместе: карточка нужна только имени и напоминанию, а день
    /// важнее; «Ближайшие» и «История» читаются параллельно, потому что завершённые визиты
    /// есть только во второй, а просроченные подтверждённые — уже не в первой. Неудача
    /// карточки поглощается здесь же, поэтому ошибкой чтения может стать только запись.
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

        var now = _timeProvider.GetUtcNow();
        var today = DeviceToday(now);
        var profileTask = ReadProfileAsync(cts.Token);
        var upcomingTask = ReadTodayAsync(UpcomingScope, ascending: true, today, cts.Token);
        var pastTask = ReadTodayAsync(PastScope, ascending: false, today, cts.Token);
        var kind = ApiFailureKind.None;

        try
        {
            await Task.WhenAll(upcomingTask, pastTask);
            var profile = await profileTask;

            if (generation != _generation)
            {
                return ApiFailureKind.None;
            }

            ApplyProfile(profile);
            ApplyDay(pastTask.Result, upcomingTask.Result, today, now);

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
    /// Имя и состояние проверки — украшение дня, а не условие его показа. Любой сбой здесь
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
    /// Читает сегодняшние записи одного скоупа, пока не дойдёт до границы дня.
    /// </summary>
    /// <remarks>
    /// <para>
    /// «Ближайшие» идут по возрастанию начала, «История» — по убыванию. Поэтому день
    /// покрыт, когда встретилась запись по другую его сторону или сервер отдал последнюю
    /// страницу. Пустая страница и повтор курсора обрывают чтение: сервер, который всегда
    /// отдаёт следующий курсор, не должен держать экран в бесконечном цикле.
    /// </para>
    /// <para>
    /// Размер страницы — 50, предел — 20 страниц на скоуп: заведомо больше любого
    /// реального дня, но защищает память и сеть от сломанного ответа.
    /// </para>
    /// </remarks>
    /// <param name="scope">Скоуп: <c>upcoming</c> или <c>past</c>.</param>
    /// <param name="ascending">
    /// <c>true</c> для «Ближайших» (будущее после сегодняшнего дня), <c>false</c> для
    /// «Истории» (прошлое после сегодняшнего дня).
    /// </param>
    /// <param name="today">Сегодняшняя календарная дата устройства.</param>
    /// <param name="cancellationToken">Токен отмены чтения.</param>
    /// <returns>Записи сегодняшнего дня из этого скоупа.</returns>
    private async Task<List<BarberBookingResponse>> ReadTodayAsync(
        string scope,
        bool ascending,
        DateOnly today,
        CancellationToken cancellationToken)
    {
        var bookings = new List<BarberBookingResponse>();
        var requestedCursors = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;

        for (var pageNumber = 0; pageNumber < MaxPagesPerScope; pageNumber++)
        {
            if (cursor is not null && !requestedCursors.Add(cursor))
            {
                break;
            }

            var page = await _bookingsApi.GetAsync(
                scope,
                cursor,
                ScopePageSize,
                cancellationToken);

            if (page.Items.Count == 0)
            {
                break;
            }

            var reachedOtherSideOfDay = false;

            foreach (var booking in page.Items)
            {
                var day = DeviceDay(booking.StartAt);

                if (day == today)
                {
                    bookings.Add(booking);
                }

                if (ascending ? day > today : day < today)
                {
                    reachedOtherSideOfDay = true;
                }
            }

            if (reachedOtherSideOfDay || page.NextCursor is null)
            {
                break;
            }

            cursor = page.NextCursor;
        }

        return bookings;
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
        _isVerified = profile.IsVerified;
    }

    /// <summary>
    /// Собирает сегодняшний день из обоих скоупов и раскладывает записи по смыслу.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Записи сначала сливаются по идентификатору: «История» кладётся первой, поэтому
    /// строка из «Ближайших» побеждает — она свежее. Отменённые входят третьим показателем
    /// «Отмена» и в блок внимания не попадают, как и неявки: мастеру нечего делать с
    /// записью, которой не будет.
    /// </para>
    /// <para>
    /// Завершённая запись — «Сделано» независимо от времени. Живые <c>Pending</c> и
    /// <c>Confirmed</c> с концом в будущем — «Осталось», включая идущий сейчас визит.
    /// <c>Pending</c> с любым концом просит подтверждения, а <c>Confirmed</c> с уже
    /// прошедшим концом не закрыт; просроченный <c>Pending</c> в «не закрытые» не попадает.
    /// </para>
    /// </remarks>
    /// <param name="past">Сегодняшние записи «Истории».</param>
    /// <param name="upcoming">Сегодняшние записи «Ближайших».</param>
    /// <param name="today">Сегодняшняя календарная дата устройства.</param>
    /// <param name="now">Текущий момент чтения.</param>
    private void ApplyDay(
        IReadOnlyList<BarberBookingResponse> past,
        IReadOnlyList<BarberBookingResponse> upcoming,
        DateOnly today,
        DateTimeOffset now)
    {
        var byId = new Dictionary<Guid, BarberBookingResponse>();

        CollectToday(byId, past, today);
        CollectToday(byId, upcoming, today);

        _doneCount = 0;
        _doneMoney = 0m;
        _remainingCount = 0;
        _remainingMoney = 0m;
        _cancelledCount = 0;
        _cancelledMoney = 0m;
        _pendingCount = 0;
        _unclosedCount = 0;

        var remaining = new List<BarberBookingResponse>();

        foreach (var booking in byId.Values)
        {
            switch (booking.Status)
            {
                case BookingStatus.Completed:
                    _doneCount++;
                    _doneMoney += booking.Price;
                    break;
                case BookingStatus.Cancelled:
                    _cancelledCount++;
                    _cancelledMoney += booking.Price;
                    break;
                case BookingStatus.Pending:
                    _pendingCount++;

                    if (booking.EndAt > now)
                    {
                        _remainingCount++;
                        _remainingMoney += booking.Price;
                        remaining.Add(booking);
                    }

                    break;
                case BookingStatus.Confirmed:
                    if (booking.EndAt > now)
                    {
                        _remainingCount++;
                        _remainingMoney += booking.Price;
                        remaining.Add(booking);
                    }
                    else
                    {
                        _unclosedCount++;
                    }

                    break;
            }
        }

        ApplyHero(remaining, now);
    }

    /// <summary>
    /// Кладёт сегодняшние записи скоупа в общий словарь по идентификатору.
    /// </summary>
    /// <param name="byId">Словарь дня.</param>
    /// <param name="bookings">Записи скоупа.</param>
    /// <param name="today">Сегодняшняя календарная дата устройства.</param>
    private static void CollectToday(
        Dictionary<Guid, BarberBookingResponse> byId,
        IReadOnlyList<BarberBookingResponse> bookings,
        DateOnly today)
    {
        foreach (var booking in bookings)
        {
            if (booking.Status is BookingStatus.NoShow)
            {
                continue;
            }

            if (!IsDeviceDay(booking.StartAt, today))
            {
                continue;
            }

            byId[booking.Id] = booking;
        }
    }

    /// <summary>
    /// Выбирает визит для карточки: идущий сейчас, иначе ближайший будущий, и заполняет
    /// блок следующего визита, когда карточка показывает идущий.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Остальные визиты упорядочены по началу, затем по идентификатору — тем же правилом,
    /// что и лента «Записи». Идущий визит всегда начинается раньше будущих, поэтому выбор
    /// одного из них по порядку и есть «сначала идущий, потом ближайший».
    /// </para>
    /// <para>
    /// Блок следующего визита наполняется только при идущем визите в карточке: тогда это
    /// первый по порядку визит с началом строго после текущего момента. Уже начавшиеся
    /// визиты, в том числе пересекающиеся с идущим, в него не попадают. При будущем визите
    /// в карточке блок скрыт, чтобы не повторять его.
    /// </para>
    /// </remarks>
    /// <param name="remaining">Живые визиты дня.</param>
    /// <param name="now">Текущий момент чтения.</param>
    private void ApplyHero(IReadOnlyList<BarberBookingResponse> remaining, DateTimeOffset now)
    {
        var ordered = remaining
            .OrderBy(booking => booking.StartAt)
            .ThenBy(
                booking => booking.Id.ToString("D", CultureInfo.InvariantCulture),
                StringComparer.Ordinal)
            .ToList();

        var hero = ordered.FirstOrDefault(
            booking => booking.StartAt <= now && now < booking.EndAt)
            ?? ordered.FirstOrDefault(booking => booking.StartAt > now);

        if (hero is null)
        {
            ClearHero();

            return;
        }

        var inProgress = hero.StartAt <= now;
        var timeZone = SalonClock.TryResolve(hero.Salon.TimeZoneId);

        _hasHero = true;
        _heroStatusText = BarberCabinetText.HeroStatus(inProgress);
        _heroTimingText = BarberCabinetText.HeroTiming(
            hero.StartAt,
            hero.EndAt,
            now,
            timeZone);
        _heroTimeRangeText = SalonClock.FormatTimeRange(
            hero.StartAt,
            hero.EndAt,
            timeZone);
        _heroClientText = BarberCabinetText.HeroClient(hero.Customer.DisplayName);
        _heroMetaText = BarberCabinetText.HeroMeta(hero.Service.Name, hero.Salon.Name);

        if (inProgress)
        {
            var next = ordered.FirstOrDefault(booking => booking.StartAt > now);

            if (next is null)
            {
                ClearNextVisit();
            }
            else
            {
                ApplyNextVisit(next, now);
            }
        }
        else
        {
            // Карточка показывает будущий визит: дублировать его блоком «следующий» нельзя.
            ClearNextVisit();
        }
    }

    /// <summary>
    /// Заполняет блок следующего визита.
    /// </summary>
    /// <remarks>
    /// Блок показывается только при идущем визите в карточке, поэтому следующий визит —
    /// это первый по порядку живой визит с началом строго после текущего момента. Время,
    /// клиент и строка услуги с салоном считаются теми же помощниками, что и у карточки.
    /// </remarks>
    /// <param name="booking">Следующий визит.</param>
    /// <param name="now">Текущий момент чтения.</param>
    private void ApplyNextVisit(BarberBookingResponse booking, DateTimeOffset now)
    {
        var timeZone = SalonClock.TryResolve(booking.Salon.TimeZoneId);

        _hasNextVisit = true;
        _nextVisitTimingText = BarberCabinetText.HeroTiming(
            booking.StartAt,
            booking.EndAt,
            now,
            timeZone);
        _nextVisitTimeRangeText = SalonClock.FormatTimeRange(
            booking.StartAt,
            booking.EndAt,
            timeZone);
        _nextVisitClientText = BarberCabinetText.HeroClient(booking.Customer.DisplayName);
        _nextVisitMetaText = BarberCabinetText.HeroMeta(
            booking.Service.Name,
            booking.Salon.Name);
    }

    /// <summary>
    /// Скрывает блок следующего визита: карточка не идёт сейчас или впереди никого нет.
    /// </summary>
    private void ClearNextVisit()
    {
        _hasNextVisit = false;
        _nextVisitTimingText = string.Empty;
        _nextVisitTimeRangeText = string.Empty;
        _nextVisitClientText = string.Empty;
        _nextVisitMetaText = string.Empty;
    }

    /// <summary>
    /// Снимает карточку визита и блок следующего визита: на сегодня впереди никого нет.
    /// </summary>
    private void ClearHero()
    {
        _hasHero = false;
        _heroStatusText = string.Empty;
        _heroTimingText = string.Empty;
        _heroTimeRangeText = string.Empty;
        _heroClientText = string.Empty;
        _heroMetaText = string.Empty;
        ClearNextVisit();
    }

    /// <summary>
    /// Стирает сегодняшний день: счётчики, суммы, карточку визита и блок следующего визита.
    /// </summary>
    private void ResetDay()
    {
        _doneCount = 0;
        _doneMoney = 0m;
        _remainingCount = 0;
        _remainingMoney = 0m;
        _cancelledCount = 0;
        _cancelledMoney = 0m;
        _pendingCount = 0;
        _unclosedCount = 0;
        ClearHero();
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
    /// Поднимает уведомления обо всём, что зависит от дня, имени и состояния чтения.
    /// </summary>
    private void NotifyHomeState()
    {
        OnPropertyChanged(nameof(TodayDateText));
        OnPropertyChanged(nameof(ShowVerificationNotice));
        OnPropertyChanged(nameof(ShowError));
        OnPropertyChanged(nameof(ShowContent));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(EmptyVisitsText));
        OnPropertyChanged(nameof(EmptyClientText));
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(ShowDaySummary));
        OnPropertyChanged(nameof(DoneVisitsText));
        OnPropertyChanged(nameof(DoneMoneyText));
        OnPropertyChanged(nameof(RemainingVisitsText));
        OnPropertyChanged(nameof(RemainingMoneyText));
        OnPropertyChanged(nameof(CancelledVisitsText));
        OnPropertyChanged(nameof(CancelledMoneyText));
        OnPropertyChanged(nameof(TotalMoneyText));
        OnPropertyChanged(nameof(DoneShare));
        OnPropertyChanged(nameof(RemainingShare));
        OnPropertyChanged(nameof(CancelledShare));
        OnPropertyChanged(nameof(ShowHeroVisit));
        OnPropertyChanged(nameof(HeroStatusText));
        OnPropertyChanged(nameof(HeroTimingText));
        OnPropertyChanged(nameof(HeroTimeRangeText));
        OnPropertyChanged(nameof(HeroClientText));
        OnPropertyChanged(nameof(HeroMetaText));
        OnPropertyChanged(nameof(ShowNextVisit));
        OnPropertyChanged(nameof(NextVisitTimingText));
        OnPropertyChanged(nameof(NextVisitTimeRangeText));
        OnPropertyChanged(nameof(NextVisitClientText));
        OnPropertyChanged(nameof(NextVisitMetaText));
        OnPropertyChanged(nameof(ShowNoUpcoming));
        OnPropertyChanged(nameof(NoUpcomingText));
        OnPropertyChanged(nameof(ShowAttention));
        OnPropertyChanged(nameof(ShowAttentionPlaceholder));
        OnPropertyChanged(nameof(AttentionPlaceholderTitle));
        OnPropertyChanged(nameof(AttentionPlaceholderText));
        OnPropertyChanged(nameof(ShowPendingAttention));
        OnPropertyChanged(nameof(PendingAttentionText));
        OnPropertyChanged(nameof(ShowUnclosedAttention));
        OnPropertyChanged(nameof(UnclosedAttentionText));
    }

    /// <summary>
    /// Сегодняшняя дата в поясе устройства по текущим часам.
    /// </summary>
    private DateOnly DeviceTodayNow() => DeviceToday(_timeProvider.GetUtcNow());

    /// <summary>
    /// Доля суммы в общей сумме дня; при нулевой сумме — ноль.
    /// </summary>
    /// <param name="money">Сумма одного показателя.</param>
    /// <returns>Доля от 0 до 1.</returns>
    private double ShareOf(decimal money)
    {
        var total = TotalMoney;

        return total > 0m ? (double)(money / total) : 0d;
    }

    /// <summary>
    /// Сегодняшняя дата в поясе устройства.
    /// </summary>
    private static DateOnly DeviceToday(DateTimeOffset now) => DeviceDay(now);

    /// <summary>
    /// Календарная дата момента в поясе устройства.
    /// </summary>
    private static DateOnly DeviceDay(DateTimeOffset instant) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, TimeZoneInfo.Local).DateTime);

    /// <summary>
    /// Момент попадает в заданную календарную дату устройства.
    /// </summary>
    private static bool IsDeviceDay(DateTimeOffset instant, DateOnly day) =>
        DeviceDay(instant) == day;

    /// <summary>
    /// Первое чтение закончилось: переключаются «содержимое» и «ошибка».
    /// </summary>
    partial void OnIsFirstLoadingChanged(bool value) => NotifyHomeState();

    /// <summary>
    /// Причина чтения изменилась: переключаются «содержимое» и «ошибка».
    /// </summary>
    partial void OnErrorMessageChanged(string? value) => NotifyHomeState();
}
