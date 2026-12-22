using System.Collections.ObjectModel;
using System.Net;
using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfileSalons;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Api.Barber;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Offline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels.Barber;

/// <summary>
/// Раздел «Салоны» кабинета мастера: привязанные места и основной салон.
/// </summary>
/// <remarks>
/// <para>
/// Список — рабочий, а не витрина: сервер отдаёт все привязки профиля, включая салон на
/// проверке и отклонённый, и основной первым. Порядок и признак «основной» не
/// пересобираются на клиенте: их решает домен, а экран показывает ответ как есть.
/// </para>
/// <para>
/// «Сделать основным» — мобильное дополнение к вебу: в браузере основной салон выбирают
/// только при привязке, а с телефона это одна кнопка на карточке. Как и привязка, это
/// запись, поэтому она не повторяется сама: после сбоя исход неизвестен, и человек сам
/// решает, повторить ли действие.
/// </para>
/// <para>
/// Поиск нового места и привязка живут на отдельной странице
/// (<see cref="BarberSalonAddViewModel"/>): у раздела остаётся прочитанный список и смена
/// основного. Поэтому у раздела больше нет ни каталога, ни отложенных запросов, а вместе с
/// ними исчезла и подменяемая пауза тестового конструктора: подменять больше нечего.
/// </para>
/// <para>
/// Правка данных и состав салона — тоже отдельные страницы, и они же решают, каким строкам
/// их показывать: карточка несёт <see cref="BarberSalonItem.CanEdit"/>. Владение — это
/// <c>Salon.OwnerUserId</c>, а ответ «Мои салоны» не говорит, кто смотрит список, поэтому
/// раздел один раз читает <c>/me</c> и сверяет владельца с текущим аккаунтом. Неудача этого
/// чтения не ломает список: он остаётся рабочим, а правка просто не показывается.
/// </para>
/// <para>
/// С подключённым <see cref="IOfflineReader"/> оба чтения идут через локальный кэш:
/// список салонов — под ключом <c>user:barber-salons</c>, аккаунт — под общим <c>user:auth-me</c>.
/// Офлайн раздел показывает последний сохранённый список с датой сохранения; пометку
/// включает только список, потому что только он виден на экране. Смена основного салона —
/// запись: она идёт в сеть как раньше, а кэш обновляет следующее штатное перечитывание.
/// </para>
/// </remarks>
public sealed partial class BarberSalonsViewModel : ObservableObject, IBarberCabinetSection
{
    private static string LoadFailedText => Loc.T("Не удалось загрузить салоны.");
    private static string PrimaryFailedText => Loc.T("Не удалось изменить основной салон.");
    private static string PrimaryChangedText => Loc.T("Основной салон изменён.");
    private static string EmptyTitleText => Loc.T("Салон не добавлен");
    private static string EmptyDescriptionText => Loc.T("Без салона расписание и запись не работают.");

    private readonly IBarberProfileApi _profileApi;
    private readonly IAccountApi _accountApi;
    private readonly AutoRetryLoop _salonsAutoRetry;
    private readonly IOfflineReader? _offline;

    private Guid _profileId = Guid.Empty;
    private Guid? _currentUserId;
    private bool _isActive;
    private bool _isActivating;
    private bool _hasLoaded;
    private CancellationTokenSource? _loadCts;
    private int _generation;
    private ApiFailureKind _salonsFailureKind;

    /// <summary>
    /// Момент сохранения показанного из кэша списка салонов; <c>null</c> — список свежий
    /// или его нет на экране.
    /// </summary>
    private DateTimeOffset? _offlineSavedAt;

    /// <summary>
    /// Создаёт раздел салонов.
    /// </summary>
    /// <param name="profileApi">Список привязок и назначение основного.</param>
    /// <param name="accountApi">
    /// Текущий аккаунт: по его идентификатору раздел понимает, какие салоны принадлежат
    /// мастеру и где показывать правку.
    /// </param>
    /// <param name="salonsAutoRetry">
    /// Цикл повтора чтения салонов; <c>null</c> — собственный цикл.
    /// </param>
    /// <param name="offline">
    /// Ридер офлайн-чтения; <c>null</c> — чтение идёт прямо в API, как до появления кэша.
    /// Параметр последний и необязательный: существующие вызовы остаются прежними.
    /// </param>
    public BarberSalonsViewModel(
        IBarberProfileApi profileApi,
        IAccountApi accountApi,
        AutoRetryLoop? salonsAutoRetry = null,
        IOfflineReader? offline = null)
    {
        ArgumentNullException.ThrowIfNull(profileApi);
        ArgumentNullException.ThrowIfNull(accountApi);

        _profileApi = profileApi;
        _accountApi = accountApi;
        _offline = offline;

        _salonsAutoRetry = salonsAutoRetry ?? new AutoRetryLoop();
        _salonsAutoRetry.StateChanged += OnSalonsAutoRetryStateChanged;
    }

    /// <inheritdoc />
    public Guid? BarberProfileId => _profileId == Guid.Empty ? null : _profileId;

    /// <summary>
    /// Привязанные салоны в порядке сервера: основной первым.
    /// </summary>
    public ObservableCollection<BarberSalonItem> Salons { get; } = [];

    /// <summary>
    /// Идёт первое чтение списка: на экране индикатор.
    /// </summary>
    [ObservableProperty]
    private bool _isFirstLoading;

    /// <summary>
    /// Идёт обновление свайпом: индикатор держит <c>RefreshView</c>.
    /// </summary>
    [ObservableProperty]
    private bool _isRefreshing;

    /// <summary>
    /// Причина неудачи чтения списка; <c>null</c>, когда читать удалось.
    /// </summary>
    [ObservableProperty]
    private string? _errorMessage;

    /// <summary>
    /// Цикл сам повторяет упавшее чтение списка.
    /// </summary>
    [ObservableProperty]
    private bool _isAutoRetrying;

    /// <summary>
    /// Объявление после успешной привязки или смены основного.
    /// </summary>
    [ObservableProperty]
    private string? _announcement;

    /// <summary>
    /// Идёт назначение основного салона: кнопки не нажимаются дважды.
    /// </summary>
    [ObservableProperty]
    private bool _isSettingPrimary;

    /// <summary>
    /// Причина неудачи смены основного салона.
    /// </summary>
    [ObservableProperty]
    private string? _actionError;

    /// <summary>
    /// Список уже читался: первое чтение закончилось успешно хотя бы раз.
    /// </summary>
    public bool HasLoaded => _hasLoaded;

    /// <summary>
    /// В профиле есть привязанные салоны.
    /// </summary>
    public bool HasSalons => Salons.Count > 0;

    /// <summary>
    /// Показывать список салонов.
    /// </summary>
    public bool ShowContent => !IsFirstLoading && Salons.Count > 0;

    /// <summary>
    /// Показывать пустое состояние: читать удалось, но салонов нет.
    /// </summary>
    public bool ShowEmpty => !IsFirstLoading && _hasLoaded
        && ErrorMessage is null && Salons.Count == 0;

    /// <summary>
    /// Показывать карточку ошибки: салонов нет и читать не удалось.
    /// </summary>
    public bool ShowError => !IsFirstLoading && ErrorMessage is not null && Salons.Count == 0;

    /// <summary>
    /// Заголовок пустого состояния.
    /// </summary>
    public string EmptyTitle => Salons.Count == 0 ? EmptyTitleText : string.Empty;

    /// <summary>
    /// Подпись пустого состояния.
    /// </summary>
    public string EmptyDescription => Salons.Count == 0 ? EmptyDescriptionText : string.Empty;

    /// <summary>
    /// Есть баннер о результате.
    /// </summary>
    public bool HasAnnouncement => !string.IsNullOrEmpty(Announcement);

    /// <summary>
    /// Есть ошибка смены основного салона.
    /// </summary>
    public bool HasActionError => ActionError is not null;

    /// <summary>
    /// Пометка «показаны сохранённые данные» с датой сохранения; <c>null</c>, когда список
    /// свежий или его нет на экране.
    /// </summary>
    public string? OfflineNotice => _offlineSavedAt is { } at ? OfflineText.Notice(at) : null;

    /// <summary>
    /// Показывать ли пометку о сохранённых данных.
    /// </summary>
    public bool HasOfflineNotice => _offlineSavedAt is not null;

    /// <summary>
    /// Цикл повтора списка: тестам нужен счётчик попыток и завершение.
    /// </summary>
    internal AutoRetryLoop SalonsAutoRetry => _salonsAutoRetry;

    /// <summary>
    /// Завершается, когда цикл списка останавливается.
    /// </summary>
    internal Task SalonsRetryCompletion => _salonsAutoRetry.Completion;

    /// <inheritdoc />
    public void Initialize(Guid barberProfileId)
    {
        if (_profileId == barberProfileId)
        {
            OnPropertyChanged(nameof(BarberProfileId));

            return;
        }

        _profileId = barberProfileId;

        // Аккаунт мог смениться вместе с профилем: владельца салонов надо определить заново.
        _currentUserId = null;

        _salonsAutoRetry.Stop();

        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;

        _generation++;

        Salons.Clear();

        _hasLoaded = false;
        _salonsFailureKind = ApiFailureKind.None;

        IsFirstLoading = false;
        IsRefreshing = false;
        ErrorMessage = null;
        IsAutoRetrying = false;
        Announcement = null;
        IsSettingPrimary = false;
        ActionError = null;
        SetOfflineSavedAt(null);

        NotifySalonState();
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

        if (_isActivating)
        {
            return;
        }

        _isActivating = true;

        var silent = _hasLoaded;

        if (silent)
        {
            IsRefreshing = true;
        }

        try
        {
            await LoadSalonsAsync(silent, cancellationToken);
        }
        finally
        {
            _isActivating = false;
            IsRefreshing = false;
        }

        TryStartSalonsAutoRetry();
    }

    /// <inheritdoc />
    public void Deactivate()
    {
        _isActive = false;

        _salonsAutoRetry.Stop();

        IsAutoRetrying = false;
    }

    /// <summary>
    /// Сообщает, что раздел виден, и запускает автоповтор упавшего чтения.
    /// </summary>
    public void StartAutoRetry()
    {
        _isActive = true;

        TryStartSalonsAutoRetry();
    }

    /// <summary>
    /// Останавливает автоповтор, не сбрасывая показанные данные.
    /// </summary>
    public void StopAutoRetry() => Deactivate();

    /// <summary>
    /// Перечитывает список салонов по кнопке — сразу, без паузы цикла.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task RetryAsync(CancellationToken cancellationToken)
    {
        if (_profileId == Guid.Empty || IsFirstLoading)
        {
            return;
        }

        _salonsAutoRetry.Stop();

        await LoadSalonsAsync(Salons.Count > 0, cancellationToken);

        TryStartSalonsAutoRetry();
    }

    /// <summary>
    /// Обновляет список свайпом.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        if (IsFirstLoading || IsRefreshing || _profileId == Guid.Empty)
        {
            IsRefreshing = false;

            return;
        }

        IsRefreshing = true;
        _salonsAutoRetry.Stop();

        try
        {
            await LoadSalonsAsync(silent: true, cancellationToken);
        }
        finally
        {
            IsRefreshing = false;
        }

        TryStartSalonsAutoRetry();
    }

    /// <summary>
    /// Назначает салон основным: сервер сам снимает признак с прежнего.
    /// </summary>
    /// <param name="item">Строка салона из списка.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task SetPrimaryAsync(
        BarberSalonItem? item,
        CancellationToken cancellationToken)
    {
        if (item is null
            || item.IsPrimary
            || IsSettingPrimary
            || _profileId == Guid.Empty)
        {
            return;
        }

        IsSettingPrimary = true;
        ActionError = null;

        try
        {
            await _profileApi.SetPrimarySalonAsync(
                _profileId,
                item.SalonId,
                cancellationToken);

            Announcement = PrimaryChangedText;

            await LoadSalonsAsync(silent: true, CancellationToken.None);
        }
        catch (BarberSearchApiException exception)
            when (exception.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict)
        {
            // Привязку убрали с другого устройства: строка устарела, список надо перечитать.
            ActionError = BarberSalonText.WriteError(exception, PrimaryFailedText);

            await LoadSalonsAsync(silent: true, CancellationToken.None);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Экран ушёл: ошибку показывать некому.
        }
        catch (Exception exception)
        {
            ActionError = BarberSalonText.WriteError(exception, PrimaryFailedText);
        }
        finally
        {
            IsSettingPrimary = false;
        }
    }

    /// <summary>
    /// Убирает баннер о результате.
    /// </summary>
    [RelayCommand]
    private void DismissAnnouncement() => Announcement = null;

    /// <summary>
    /// Убирает ошибку смены основного салона.
    /// </summary>
    [RelayCommand]
    private void DismissActionError() => ActionError = null;

    /// <summary>
    /// Читает список привязанных салонов.
    /// </summary>
    /// <param name="silent">Обновление уже показанного списка.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Вид сбоя: по нему решает цикл повтора.</returns>
    private async Task<ApiFailureKind> LoadSalonsAsync(
        bool silent,
        CancellationToken cancellationToken)
    {
        var generation = ++_generation;
        var cts = StartRequest(cancellationToken);

        // Тихая попытка могла отменить ещё не закончившееся первое чтение: индикатор
        // первого чтения принадлежит отменённому запросу, и оставить его включённым значит
        // навсегда показать пустой экран со спиннером.
        if (silent)
        {
            IsFirstLoading = false;
        }

        if (!silent)
        {
            IsFirstLoading = true;
            ErrorMessage = null;
        }

        var kind = ApiFailureKind.None;

        try
        {
            await ResolveCurrentUserAsync(cts.Token);

            var (salons, savedAt) = await ReadSalonsAsync(cts.Token);

            if (generation != _generation)
            {
                return ApiFailureKind.None;
            }

            Salons.Clear();

            foreach (var salon in salons)
            {
                Salons.Add(new BarberSalonItem(salon, IsOwnedByCurrentUser(salon)));
            }

            SetOfflineSavedAt(savedAt);
            _hasLoaded = true;
            ErrorMessage = null;
            _salonsFailureKind = ApiFailureKind.None;
        }
        catch (Exception exception)
        {
            if (generation != _generation)
            {
                return ApiFailureKind.None;
            }

            kind = ApiFailureClassifier.Classify(exception, cts.Token);

            if (kind != ApiFailureKind.None)
            {
                _salonsFailureKind = kind;

                // Тихий повтор не стирает уже показанные салоны: причина нужна только
                // пустому списку, где она объясняет отсутствие данных.
                if (Salons.Count == 0)
                {
                    ErrorMessage = BarberProfileText.ReadError(
                        exception,
                        kind,
                        LoadFailedText);
                }
            }
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts))
            {
                _loadCts = null;
                IsFirstLoading = false;
            }

            cts.Dispose();
            NotifySalonState();
        }

        if (kind.IsRetryable())
        {
            TryStartSalonsAutoRetry();
        }

        return kind;
    }

    /// <summary>
    /// Запускает цикл повтора списка, если раздел виден и сбой повторяемый.
    /// </summary>
    private void TryStartSalonsAutoRetry()
    {
        if (!_isActive
            || _profileId == Guid.Empty
            || !_salonsFailureKind.IsRetryable())
        {
            return;
        }

        _salonsAutoRetry.Start(RetrySalonsAsync);
    }

    /// <summary>
    /// Читает список салонов: через ридер, если он подключён, иначе прямо из API.
    /// </summary>
    /// <remarks>
    /// Момент сохранения возвращается только для данных из кэша: свежий ответ пометки не
    /// требует. Ключ — один на раздел, без идентификатора профиля: пользовательское
    /// пространство кэша принадлежит текущей сессии и очищается при её завершении. Срок
    /// жизни — как у личных данных: без сети лучше показать месячный список, чем ошибку.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Список и момент сохранения, если он взят из кэша.</returns>
    private async Task<(IReadOnlyList<BarberSalonSummaryResponse> Value, DateTimeOffset? SavedAt)> ReadSalonsAsync(
        CancellationToken cancellationToken)
    {
        if (_offline is null)
        {
            return (await _profileApi.GetSalonsAsync(_profileId, cancellationToken), null);
        }

        var result = await _offline.ReadAsync(
            CacheKeys.User("barber-salons"),
            ct => _profileApi.GetSalonsAsync(_profileId, ct),
            CacheDurations.UserData,
            cancellationToken);

        return (result.Value, result.FromCache ? result.SavedAt : null);
    }

    /// <summary>
    /// Читает идентификатор текущего аккаунта, если он ещё неизвестен.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Ответ «Мои салоны» называет владельца каждого места, но не говорит, кто смотрит
    /// список. Без этой пары нельзя решить, показывать ли правку: кнопка на чужом салоне
    /// вела бы в форму, которую сервер всё равно отклонит (<c>403</c>). Поэтому раздел
    /// один раз за жизнь читает <c>/me</c> и запоминает идентификатор.
    /// </para>
    /// <para>
    /// Неудача <c>/me</c> не ломает список: салоны показываются, кнопок правки просто нет.
    /// Причина не выводится — это не то, что человек пришёл смотреть, а повторять запрос
    /// на каждое обновление списка было бы лишним запросом под невидимой строкой.
    /// </para>
    /// <para>
    /// Ответ <c>/me</c> — вспомогательное чтение: сам по себе он на экране не показывается,
    /// поэтому пометку о сохранённых данных не включает, даже если пришёл из кэша. Ключ
    /// общий с остальными экранами, которые читают <c>GET api/auth/me</c>.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены чтения.</param>
    private async Task ResolveCurrentUserAsync(CancellationToken cancellationToken)
    {
        if (_currentUserId is not null)
        {
            return;
        }

        try
        {
            _currentUserId = (await ReadMeAsync(cancellationToken)).Id;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Аккаунт не прочитан: список остаётся рабочим, правка — недоступной.
        }
    }

    /// <summary>
    /// Читает текущий аккаунт: через ридер, если он подключён, иначе прямо из API.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены чтения.</param>
    /// <returns>Проекция claims текущей сессии.</returns>
    private async Task<MeResponse> ReadMeAsync(CancellationToken cancellationToken)
    {
        if (_offline is null)
        {
            return await _accountApi.GetMeAsync(cancellationToken);
        }

        var result = await _offline.ReadAsync(
            CacheKeys.User(CacheKeys.AuthMe),
            ct => _accountApi.GetMeAsync(ct),
            CacheDurations.UserData,
            cancellationToken);

        return result.Value;
    }

    /// <summary>
    /// Салон принадлежит текущему мастеру: карточка показывает правку и состав.
    /// </summary>
    /// <param name="salon">Салон из ответа «Мои салоны».</param>
    /// <returns><c>true</c>, если владелец салона — текущий аккаунт.</returns>
    private bool IsOwnedByCurrentUser(BarberSalonSummaryResponse salon) =>
        salon.OwnerUserId is { } owner
        && _currentUserId is { } current
        && owner == current;

    /// <summary>
    /// Одна попытка цикла: перечитывает список, не сбрасывая показанное и причину.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены цикла.</param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё попытка.</returns>
    private Task<ApiFailureKind> RetrySalonsAsync(CancellationToken cancellationToken) =>
        LoadSalonsAsync(silent: true, cancellationToken);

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
    /// Переключает строку «Пробуем снова…» списка вслед за циклом.
    /// </summary>
    private void OnSalonsAutoRetryStateChanged(object? sender, EventArgs e) =>
        IsAutoRetrying = _salonsAutoRetry.IsRunning;

    /// <summary>
    /// Запоминает момент сохранения показанного из кэша списка и поднимает уведомления
    /// пометки.
    /// </summary>
    /// <param name="savedAt">
    /// Момент из кэша; <c>null</c> — показаны свежие данные или списка на экране нет.
    /// </param>
    private void SetOfflineSavedAt(DateTimeOffset? savedAt)
    {
        if (_offlineSavedAt == savedAt)
        {
            return;
        }

        _offlineSavedAt = savedAt;
        OnPropertyChanged(nameof(OfflineNotice));
        OnPropertyChanged(nameof(HasOfflineNotice));
    }

    /// <summary>
    /// Поднимает уведомления обо всём, что зависит от списка салонов.
    /// </summary>
    private void NotifySalonState()
    {
        OnPropertyChanged(nameof(HasLoaded));
        OnPropertyChanged(nameof(HasSalons));
        OnPropertyChanged(nameof(ShowContent));
        OnPropertyChanged(nameof(ShowEmpty));
        OnPropertyChanged(nameof(ShowError));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyDescription));
    }

    /// <summary>
    /// Первое чтение закончилось: переключаются «список», «пусто» и «ошибка».
    /// </summary>
    partial void OnIsFirstLoadingChanged(bool value) => NotifySalonState();

    /// <summary>
    /// Причина чтения изменилась: переключаются «список» и «ошибка».
    /// </summary>
    partial void OnErrorMessageChanged(string? value) => NotifySalonState();

    /// <summary>
    /// Баннер появился или исчез.
    /// </summary>
    partial void OnAnnouncementChanged(string? value) =>
        OnPropertyChanged(nameof(HasAnnouncement));

    /// <summary>
    /// Ошибка смены основного появилась или исчезла.
    /// </summary>
    partial void OnActionErrorChanged(string? value) =>
        OnPropertyChanged(nameof(HasActionError));
}
