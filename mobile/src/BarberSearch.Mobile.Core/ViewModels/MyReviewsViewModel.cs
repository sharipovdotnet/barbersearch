using System.Collections.ObjectModel;
using System.Net;
using System.Text.Json;
using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.Reviews.UpdateReview;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Reviews;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels;

/// <summary>
/// Экран «Мои отзывы»: один список из опубликованных и ожидающих проверки.
/// </summary>
/// <remarks>
/// <para>
/// Список читается один раз за визит страницы: <c>GET api/reviews/mine</c> с размером
/// страницы 10, курсор возвращается серверу как есть. Повторно список обновляется только
/// свайпом и тихим перечитыванием по событиям очереди или delta; прокрутка догружает
/// следующую страницу, фонового опроса нет. Правка и удаление меняют свою строку на месте —
/// полный <c>GET</c> сдвинул бы страницы и прокрутил список.
/// </para>
/// <para>
/// У загрузок есть поколение: ответ, пришедший после обновления или завершения сессии,
/// отбрасывается, иначе запоздавшая страница вернула бы данные прошлого пользователя.
/// </para>
/// <para>
/// Удаление без очереди убирает строку сразу после ответа; если страница опустела, а курсор
/// есть, следующая догружается. <c>404</c> на удаление — не ошибка: отзыв уже удалён, в том
/// числе с другого устройства, и для списка это тот же результат. С очередью удаление ставится
/// в outbox и не убирает строку до подтверждения; подтверждение приходит событием
/// <c>Completed</c>.
/// </para>
/// <para>
/// Ошибки чтения, пока страница видна, повторяются сами: у первой страницы и у догрузки
/// свои циклы, потому что это два разных чтения с разными снимками. Снимок догрузки — её
/// курсор на момент сбоя: тихая попытка несёт именно его, а не текущий курсор списка. Под
/// причиной при этом видна строка «Пробуем снова…», а «Повторить» остаётся и значит
/// «повторить сейчас». Удаление отзыва — запись: оно не повторяется никогда.
/// </para>
/// <para>
/// Список и его курсор сохраняются снимком в локальном кэше: после первой страницы и после
/// каждой успешной догрузки. Без сети экран показывает снимок с пометкой, а догрузка ведёт
/// себя как прежняя сетевая ошибка: сохранённый снимок — это уже показанные строки, а не
/// следующая страница. Снимок перезаписывается текущими строками после подтверждённого
/// удаления; неподтверждённое состояние из очереди в кэш не попадает.
/// </para>
/// </remarks>
public sealed partial class MyReviewsViewModel : ObservableObject
{
    /// <summary>
    /// Размер страницы — как в вебе.
    /// </summary>
    public const int PageSize = 10;

    private static string LoadErrorText => Loc.T("Не удалось загрузить отзывы.");
    private static string LoadMoreErrorText => Loc.T("Не удалось загрузить следующие отзывы.");
    private static string NetworkErrorText => Loc.T(
        "Нет связи с сервером. Проверьте подключение и повторите попытку.");
    private static string TooManyRequestsText => Loc.T(
        "Слишком много запросов. Подождите минуту и повторите.");
    private static string DeletedAnnouncement => Loc.T("Отзыв удалён.");
    private static string AlreadyDeletedAnnouncement => Loc.T("Этот отзыв уже удалён.");
    private static string UpdatedAnnouncement => Loc.T("Отзыв обновлён.");
    private static string DeleteForbiddenText => Loc.T("Удалить отзыв может только его автор.");
    private static string DeleteFailedText => Loc.T("Не удалось удалить отзыв.");

    /// <summary>
    /// Ключ снимка списка и курсора: один на пользователя, курсор лежит внутри снимка.
    /// </summary>
    private static readonly string CacheKey = CacheKeys.User("reviews:mine");

    /// <summary>
    /// Текст пустого состояния.
    /// </summary>
    public static string EmptyTitle => Loc.T("Пока нет отзывов.");

    /// <summary>
    /// Объяснение пустого состояния.
    /// </summary>
    public static string EmptyDescription =>
        Loc.T("Отзыв можно оставить в «Моих записях» после завершённого визита.");

    private readonly IReviewsApi _reviewsApi;
    private readonly TokenSession _session;
    private readonly IOfflineReader? _offline;
    private readonly IOutbox? _outbox;
    private readonly IOutboxSync? _outboxSync;

    private readonly AutoRetryLoop _autoRetry;
    private readonly AutoRetryLoop _loadMoreAutoRetry;

    /// <summary>
    /// Последний прочитанный снимок очереди: по нему строится наложение на строки.
    /// </summary>
    private IReadOnlyList<OutboxOperation> _pendingOperations = [];

    /// <summary>
    /// Тихое перечитывание первой страницы уже идёт: второй параллельный запрос не нужен.
    /// </summary>
    private int _rereadActive;

    /// <summary>
    /// Во время перечитывания пришло ещё одно событие очереди или delta: после ответа список
    /// читается ещё раз одним отложенным проходом.
    /// </summary>
    private int _rereadRequested;

    /// <summary>
    /// Сырые ответы показанных строк: из них собирается снимок для локального кэша.
    /// </summary>
    private List<MyReviewResponse> _loadedReviews = [];

    private string? _nextCursor;
    private int _generation;

    /// <summary>
    /// Момент сохранения показанных данных из кэша; <c>null</c> — все показанные данные свежие.
    /// </summary>
    private DateTimeOffset? _offlineSavedAt;

    /// <summary>
    /// Вид последнего сбоя первой страницы: по нему решает цикл автоповтора.
    /// </summary>
    /// <remarks>
    /// Запоминается для каждого неуспеха, а не только для повторяемого: иначе «транспорт,
    /// потом 404» оставил бы в памяти старый <see cref="ApiFailureKind.Transport"/>, и кнопка
    /// снова запустила бы цикл на отказе, который не изменится.
    /// </remarks>
    private ApiFailureKind _firstPageFailureKind;

    /// <summary>
    /// Вид последнего сбоя догрузки: по нему решает второй цикл.
    /// </summary>
    /// <remarks>
    /// Хранится отдельно от вида сбоя первой страницы: у двух чтений разные сбои, и отказ
    /// догрузки не должен ни отменять повтор первой страницы, ни оживлять свой цикл.
    /// </remarks>
    private ApiFailureKind _loadMoreFailureKind;

    /// <summary>
    /// Курсор упавшей догрузки: повтор несёт его, а не текущий курсор списка.
    /// </summary>
    private string? _loadMoreRetryCursor;

    /// <summary>
    /// Страница сейчас видна: циклы автоповтора работают только пока это так.
    /// </summary>
    private bool _isPageVisible;

    /// <summary>
    /// Создаёт экран отзывов.
    /// </summary>
    /// <param name="reviewsApi">Список, правка и удаление отзывов.</param>
    /// <param name="session">Сессия — источник правды о входе.</param>
    /// <param name="autoRetry">
    /// Цикл автоповтора первой страницы; <c>null</c> — собственный цикл с обычным расписанием.
    /// Параметр необязательный, чтобы существующие позиционные вызовы (DI и тесты) не менялись.
    /// </param>
    /// <param name="loadMoreAutoRetry">
    /// Цикл автоповтора догрузки, отдельный от цикла первой страницы; <c>null</c> — собственный
    /// цикл с обычным расписанием. Параметр необязательный, чтобы существующие позиционные
    /// вызовы (DI и тесты) не менялись.
    /// </param>
    /// <param name="offline">
    /// Чтение с переходом на локальный кэш; <c>null</c> — прежний прямой путь в API. Параметр
    /// необязательный, чтобы существующие позиционные вызовы (DI и тесты) не менялись.
    /// </param>
    /// <param name="outbox">
    /// Очередь исходящих операций; <c>null</c> — прежний прямой путь в API. Параметр
    /// необязательный, чтобы существующие позиционные вызовы не менялись.
    /// </param>
    /// <param name="outboxSync">
    /// Движок отправки очереди: экран только просит прогон по свайпу. Параметр необязательный.
    /// </param>
    public MyReviewsViewModel(
        IReviewsApi reviewsApi,
        TokenSession session,
        AutoRetryLoop? autoRetry = null,
        AutoRetryLoop? loadMoreAutoRetry = null,
        IOfflineReader? offline = null,
        IOutbox? outbox = null,
        IOutboxSync? outboxSync = null)
    {
        ArgumentNullException.ThrowIfNull(reviewsApi);
        ArgumentNullException.ThrowIfNull(session);

        _reviewsApi = reviewsApi;
        _session = session;
        _offline = offline;
        _outbox = outbox;
        _outboxSync = outboxSync;

        _autoRetry = autoRetry ?? new AutoRetryLoop();
        _autoRetry.StateChanged += OnAutoRetryStateChanged;

        _loadMoreAutoRetry = loadMoreAutoRetry ?? new AutoRetryLoop();
        _loadMoreAutoRetry.StateChanged += OnLoadMoreAutoRetryStateChanged;
    }

    /// <summary>
    /// Нажата «Изменить» у строки: страница открывает экран правки.
    /// </summary>
    public event EventHandler<MyReviewListItem>? EditRequested;

    /// <summary>
    /// Нажата «Решить» у строки конфликта: страница открывает экран сравнения операции.
    /// </summary>
    /// <remarks>
    /// Навигацию делает страница: ViewModel не знает про Shell. В аргументе — идентификатор
    /// конфликтной операции, для которого страница собирает адрес сравнения.
    /// </remarks>
    public event EventHandler<Guid>? ResolveConflictRequested;

    /// <summary>
    /// Строки списка в порядке ответа сервера.
    /// </summary>
    public ObservableCollection<MyReviewListItem> Items { get; } = [];

    /// <summary>
    /// Карточки ожидающего создания отзыва: они выше серверных строк.
    /// </summary>
    public ObservableCollection<PendingReviewCreateItem> PendingCreates { get; } = [];

    /// <summary>
    /// Есть ли карточки ожидающего создания отзыва.
    /// </summary>
    public bool HasPendingCreates => PendingCreates.Count > 0;

    /// <summary>
    /// Текст пустого состояния: заголовок.
    /// </summary>
    public string EmptyStateTitle { get; } = EmptyTitle;

    /// <summary>
    /// Текст пустого состояния: объяснение.
    /// </summary>
    public string EmptyStateDescription { get; } = EmptyDescription;

    /// <summary>
    /// Пользователь вошёл.
    /// </summary>
    [ObservableProperty]
    private bool _isAuthenticated;

    /// <summary>
    /// Идёт первая загрузка списка.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLoading))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private bool _isFirstLoading;

    /// <summary>
    /// Идёт обновление свайпом: индикатор держит <c>RefreshView</c>.
    /// </summary>
    [ObservableProperty]
    private bool _isRefreshing;

    /// <summary>
    /// Идёт догрузка следующей страницы.
    /// </summary>
    [ObservableProperty]
    private bool _isLoadingMore;

    /// <summary>
    /// Цикл сам повторяет первую страницу: под причиной ошибки видна строка «Пробуем снова…».
    /// </summary>
    /// <remarks>
    /// Состояние цикла, а не экрана: свойство переключается подпиской на
    /// <see cref="AutoRetryLoop.StateChanged"/> и ничего не решает само.
    /// </remarks>
    [ObservableProperty]
    private bool _isAutoRetrying;

    /// <summary>
    /// Цикл сам повторяет догрузку: в футере видна строка «Пробуем снова…».
    /// </summary>
    /// <remarks>
    /// Отдельно от <see cref="IsAutoRetrying"/>: это второй цикл, и его строка в футере не
    /// должна загораться от повтора первой страницы.
    /// </remarks>
    [ObservableProperty]
    private bool _isLoadMoreAutoRetrying;

    /// <summary>
    /// Ошибка первой страницы; <c>null</c>, когда её нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowError))]
    [NotifyPropertyChangedFor(nameof(ShowList))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private string? _errorMessage;

    /// <summary>
    /// Ошибка догрузки: уже загруженные строки остаются.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLoadMoreError))]
    private string? _loadMoreError;

    /// <summary>
    /// Первая страница уже загружалась.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private bool _hasLoaded;

    /// <summary>
    /// Баннер о результате действия.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnnouncement))]
    private string? _announcement;

    /// <summary>
    /// Показывать индикатор первой загрузки.
    /// </summary>
    public bool ShowLoading => IsAuthenticated && IsFirstLoading;

    /// <summary>
    /// Показывать ошибку первой страницы с «Повторить».
    /// </summary>
    public bool ShowError => IsAuthenticated && !IsFirstLoading && ErrorMessage is not null;

    /// <summary>
    /// Показывать список.
    /// </summary>
    public bool ShowList => IsAuthenticated && !ShowError && !IsFirstLoading;

    /// <summary>
    /// Показывать пустое состояние: только когда загрузка закончилась и строк нет.
    /// </summary>
    public bool ShowEmptyState =>
        IsAuthenticated && HasLoaded && !IsFirstLoading && Items.Count == 0 && PendingCreates.Count == 0;

    /// <summary>
    /// Есть следующая страница.
    /// </summary>
    public bool CanLoadMore => _nextCursor is not null;

    /// <summary>
    /// Показывать ошибку догрузки в футере.
    /// </summary>
    public bool ShowLoadMoreError => LoadMoreError is not null;

    /// <summary>
    /// Виден ли баннер о результате действия.
    /// </summary>
    public bool HasAnnouncement => !string.IsNullOrEmpty(Announcement);

    /// <summary>
    /// Пометка о показанных сохранённых данных; <c>null</c>, когда все данные свежие.
    /// </summary>
    public string? OfflineNotice => _offlineSavedAt is { } at ? OfflineText.Notice(at) : null;

    /// <summary>
    /// Показаны ли сохранённые данные: от этого зависит видимость пометки.
    /// </summary>
    public bool HasOfflineNotice => _offlineSavedAt is not null;

    /// <summary>
    /// Проверяет сессию и читает первую страницу один раз за визит страницы.
    /// </summary>
    /// <remarks>
    /// Повторное появление экрана в рамках сессии ничего не перечитывает: список живёт до
    /// ухода со страницы. Обновить его можно только свайпом — так решение среза не гоняет
    /// сеть на каждый возврат.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await _session.EnsureLoadedAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!_session.IsAuthenticated)
        {
            ApplySignedOutState();
            return;
        }

        IsAuthenticated = true;

        if (HasLoaded)
        {
            // Возврат с экрана правки или из фона: серверный список не перечитываем, но
            // очередь могли изменить — pending-состояние должно быть актуальным.
            await RefreshPendingAsync(cancellationToken);

            return;
        }

        HasLoaded = true;

        await LoadFirstPageAsync(FirstPageMode.Initial, cancellationToken);
        await RefreshPendingAsync(cancellationToken);
    }

    /// <summary>
    /// Сообщает, что страница видна, и запускает автоповтор ошибок первой страницы и догрузки.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Зовётся страницей при каждом появлении и возврате из фона. Идемпотентен: без ошибки,
    /// при окончательном отказе или уже работающем цикле ничего не делает.
    /// </para>
    /// <para>
    /// Оба цикла поднимаются одним сигналом видимости: у догрузки нет своего жизненного
    /// цикла, а второй подписки на окно быть не должно. Запуск и остановка обязаны идти из
    /// UI-потока: <see cref="AutoRetryLoop.StateChanged"/> синхронно меняет привязанные
    /// <see cref="IsAutoRetrying"/> и <see cref="IsLoadMoreAutoRetrying"/>.
    /// </para>
    /// </remarks>
    public void StartAutoRetry()
    {
        _isPageVisible = true;

        TryStartAutoRetry();
        TryStartLoadMoreAutoRetry();
    }

    /// <summary>
    /// Сообщает, что страница скрыта, и останавливает оба автоповтора.
    /// </summary>
    /// <remarks>
    /// Идемпотентен. Остановка отменяет паузу и запрос в полёте, а строки «Пробуем снова…»
    /// сразу гаснут: скрытая страница не показывает работающий повтор и не ходит в сеть.
    /// </remarks>
    public void StopAutoRetry()
    {
        _isPageVisible = false;

        StopAutoRetryLoop();
        StopLoadMoreAutoRetryLoop();
    }

    /// <summary>
    /// Завершается, когда цикл автоповтора останавливается: тесты ждут его вместо пауз.
    /// </summary>
    internal Task AutoRetryCompletion => _autoRetry.Completion;

    /// <summary>
    /// Цикл автоповтора: тестам нужен счётчик попыток, приложению — нет.
    /// </summary>
    internal AutoRetryLoop AutoRetry => _autoRetry;

    /// <summary>
    /// Завершается, когда цикл повтора догрузки останавливается: тесты ждут его вместо пауз.
    /// </summary>
    internal Task LoadMoreAutoRetryCompletion => _loadMoreAutoRetry.Completion;

    /// <summary>
    /// Цикл повтора догрузки: тестам нужен счётчик попыток, приложению — нет.
    /// </summary>
    internal AutoRetryLoop LoadMoreAutoRetry => _loadMoreAutoRetry;

    /// <summary>
    /// Сбрасывает экран после завершения сессии.
    /// </summary>
    /// <remarks>
    /// Поколение сдвигается: ответ, который ещё летит, не вернёт отзывы прошлого пользователя
    /// на экран.
    /// </remarks>
    public void ApplySignedOutState()
    {
        // Выход — это и есть «повторять больше нечего»: циклы могли ждать паузу, пока сессию
        // гасили, и без остановки сходили бы в сеть без токена.
        StopAutoRetryLoop();
        StopLoadMoreAutoRetryLoop();

        _generation++;
        _nextCursor = null;
        _firstPageFailureKind = ApiFailureKind.None;
        _loadMoreFailureKind = ApiFailureKind.None;
        _loadMoreRetryCursor = null;
        _pendingOperations = [];
        Interlocked.Exchange(ref _rereadRequested, 0);

        IsAuthenticated = false;
        IsFirstLoading = false;
        IsLoadingMore = false;
        IsRefreshing = false;
        HasLoaded = false;
        ErrorMessage = null;
        LoadMoreError = null;
        Announcement = null;
        SetOfflineSavedAt(null);

        _loadedReviews.Clear();
        Items.Clear();
        PendingCreates.Clear();

        NotifyViewState();
    }

    /// <summary>
    /// Применяет результат правки: строка меняется на месте, список не перечитывается.
    /// </summary>
    /// <param name="item">Строка, которую правили.</param>
    /// <param name="response">Ответ сервера с новым статусом и временем правки.</param>
    /// <param name="rating">Отправленная оценка.</param>
    /// <param name="text">Отправленный текст; <c>null</c> — без комментария.</param>
    public void ApplyUpdated(
        MyReviewListItem item,
        UpdateReviewResponse response,
        int rating,
        string? text)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(response);

        item.ApplyUpdated(response, rating, text);

        // Снимок кэша хранит сырые ответы: правка строки на месте должна попасть и туда, иначе
        // следующая перезапись снимка (догрузка или удаление) вернула бы в кэш старый текст.
        for (var index = 0; index < _loadedReviews.Count; index++)
        {
            var review = _loadedReviews[index];

            if (review.Id != item.Id)
            {
                continue;
            }

            _loadedReviews[index] = review with
            {
                Rating = rating,
                Text = text,
                IsPublished = response.IsPublished,
                UpdatedAt = response.UpdatedAt,
            };

            break;
        }

        Announcement = UpdatedAnnouncement;
    }

    /// <summary>
    /// Удаляет отзыв после подтверждения на странице.
    /// </summary>
    /// <remarks>
    /// Возвращает текст для нативного диалога либо <c>null</c>, когда всё получилось (или
    /// сессия истекла — тогда страница уже ушла на вкладку «Профиль»). Повторное нажатие
    /// во время запроса игнорируется: строка помечена <see cref="MyReviewListItem.IsDeleting"/>.
    /// </remarks>
    /// <param name="item">Удаляемая строка.</param>
    /// <returns>Причина ошибки для показа либо <c>null</c>.</returns>
    public async Task<string?> DeleteAsync(MyReviewListItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (item.IsDeleting)
        {
            return null;
        }

        if (_outbox is not null)
        {
            return await EnqueueReviewDeleteAsync(item);
        }

        item.IsDeleting = true;

        try
        {
            await _reviewsApi.DeleteReviewAsync(
                item.Id,
                expectedUpdatedAt: NormalizeVersion(item.UpdatedAt));

            RemoveItem(item);
            Announcement = DeletedAnnouncement;

            await SyncCachedSnapshotAsync();

            await FillEmptiedPageAsync();

            return null;
        }
        catch (BarberSearchApiException exception) when (exception.StatusCode == HttpStatusCode.Unauthorized)
        {
            await EndSessionAsync();

            return null;
        }
        catch (BarberSearchApiException exception)
        {
            if (exception.StatusCode == HttpStatusCode.NotFound)
            {
                // Отзыв уже удалён — например, с другого устройства: для списка это успех.
                RemoveItem(item);
                Announcement = AlreadyDeletedAnnouncement;

                await SyncCachedSnapshotAsync();

                await FillEmptiedPageAsync();

                return null;
            }

            return exception.StatusCode switch
            {
                HttpStatusCode.Forbidden => DeleteForbiddenText,
                HttpStatusCode.TooManyRequests => TooManyRequestsText,
                _ => DeleteFailedText,
            };
        }
        catch (HttpRequestException)
        {
            return NetworkErrorText;
        }
        catch (OperationCanceledException)
        {
            // Таймаут транспорта приходит отменой: для человека это отсутствие связи.
            return NetworkErrorText;
        }
        finally
        {
            item.IsDeleting = false;
        }
    }

    /// <summary>
    /// Обрабатывает изменение очереди: пересчитывает наложение и при подтверждении тихо
    /// перечитывает первую страницу.
    /// </summary>
    /// <param name="e">Что изменилось в очереди.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task OnOutboxChangedAsync(
        OutboxChangedEventArgs e,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(e);

        if (_outbox is null || !IsAuthenticated || !IsReviewOperation(e.Operation.Kind))
        {
            return;
        }

        if (e.Kind == OutboxChangeKind.Completed && HasLoaded)
        {
            if (e.Operation.Kind == OutboxOperationKind.ReviewDelete)
            {
                RemoveConfirmedDelete(e.Operation);
                await SyncCachedSnapshotAsync();
                Announcement = DeletedAnnouncement;
            }
            else if (e.Operation.Kind == OutboxOperationKind.ReviewUpdate)
            {
                ApplyConfirmedUpdate(e.Operation);
                Announcement = UpdatedAnnouncement;
            }

            await RefreshPendingAsync(cancellationToken);
            await RereadFirstPageAsync(cancellationToken);

            return;
        }

        if (e.Kind == OutboxChangeKind.Conflict
            && (e.Operation.Kind is OutboxOperationKind.ReviewUpdate or OutboxOperationKind.ReviewDelete)
            && HasLoaded)
        {
            // Конфликт — не подтверждение: строку не убираем и успех не объявляем. Серверные
            // значения перечитываются, а строка показывает решение человека.
            await RefreshPendingAsync(cancellationToken);
            await RereadFirstPageAsync(cancellationToken);

            return;
        }

        if (e.Kind == OutboxChangeKind.Deleted
            && e.Operation.Status == OutboxOperationStatus.Conflict
            && HasLoaded)
        {
            // «Оставить серверное» удаляет конфликтную операцию: строка должна показать
            // серверное состояние, а не остаться с прежним видом и признаком решения.
            await RefreshPendingAsync(cancellationToken);
            await RereadFirstPageAsync(cancellationToken);

            return;
        }

        if (e.Kind == OutboxChangeKind.Failed
            && e.Operation.Kind == OutboxOperationKind.ReviewUpdate
            && HasLoaded
            && IsUpdateConflict(e.Operation))
        {
            // Сервер уже изменил отзыв в другом месте: показать подтверждённое состояние,
            // а причину оставить на строке отклонённой операции.
            await RefreshPendingAsync(cancellationToken);
            await RereadFirstPageAsync(cancellationToken);

            return;
        }

        await RefreshPendingAsync(cancellationToken);
    }

    /// <summary>
    /// Применяет событие delta-синхронизации: тихо перечитывает свою первую страницу.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Событие — только логическая инвалидация: снимок этапа 1 не удаляется и не
    /// переписывается, а экран читает данные штатным путём. Pending-наложение очереди
    /// сохраняется: delta не подтверждает операции, лежащие в outbox.
    /// </para>
    /// <para>
    /// Идёт не более одного перечитывания: событие, пришедшее во время чтения, просит один
    /// отложенный проход. Уже загруженные следующие страницы не сбрасываются, а ошибка чтения
    /// проглатывается и оставляет текущие строки и пометку офлайна. Форма правки по событию
    /// не открывается.
    /// </para>
    /// </remarks>
    /// <param name="resource">Ресурс, который изменился в каноническом слое.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Завершённая задача.</returns>
    public async Task OnSyncAppliedAsync(
        SyncResource resource,
        CancellationToken cancellationToken = default)
    {
        if (resource != SyncResource.Reviews)
        {
            return;
        }

        if (!IsAuthenticated || !HasLoaded)
        {
            return;
        }

        await RereadFirstPageAsync(cancellationToken);
    }

    /// <summary>
    /// Перечитывает очередь и перестраивает pending-наложение.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task RefreshPendingAsync(CancellationToken cancellationToken = default)
    {
        if (_outbox is null || !IsAuthenticated)
        {
            return;
        }

        var generation = _session.SessionGeneration;
        IReadOnlyList<OutboxOperation> operations;

        try
        {
            operations = await _outbox.GetOperationsAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        if (cancellationToken.IsCancellationRequested
            || !IsAuthenticated
            || generation != _session.SessionGeneration)
        {
            return;
        }

        _pendingOperations = operations;
        ApplyPendingOverlay();
    }

    /// <summary>
    /// Просит движок повторить отклонённую операцию.
    /// </summary>
    /// <param name="operationId">Идентификатор операции.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task RetryOperationAsync(Guid operationId, CancellationToken cancellationToken = default)
    {
        if (_outbox is null)
        {
            return;
        }

        await _outbox.RetryAsync(operationId, cancellationToken);
        await RefreshPendingAsync(cancellationToken);
    }

    /// <summary>
    /// Удаляет операцию очереди: отказ от отложенного изменения.
    /// </summary>
    /// <param name="operationId">Идентификатор операции.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task DeleteOperationAsync(Guid operationId, CancellationToken cancellationToken = default)
    {
        if (_outbox is null)
        {
            return;
        }

        await _outbox.DeleteAsync(operationId, cancellationToken);
        await RefreshPendingAsync(cancellationToken);
    }

    /// <summary>
    /// Обновляет первую страницу свайпом.
    /// </summary>
    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (!IsAuthenticated)
        {
            IsRefreshing = false;

            return;
        }

        IsRefreshing = true;

        // Свайп вниз — явный повод отправить очередь, даже если список ещё читается.
        _outboxSync?.RequestSync(OutboxSyncTrigger.PullToRefresh);

        try
        {
            await LoadFirstPageAsync(FirstPageMode.Silent, CancellationToken.None);
            await RefreshPendingAsync(CancellationToken.None);
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    /// <summary>
    /// Догружает следующую страницу.
    /// </summary>
    /// <remarks>
    /// Обычная догрузка: показывает «Идёт догрузка…» и стирает старую ошибку, потому что её
    /// запустил человек прокруткой. Само чтение живёт в <see cref="LoadMorePageAsync"/>: тем же
    /// путём ходят тихая попытка цикла и кнопка «Повторить».
    /// </remarks>
    [RelayCommand]
    private async Task LoadMoreAsync()
    {
        var cursor = _nextCursor;

        if (!IsAuthenticated || IsFirstLoading || IsLoadingMore || cursor is null)
        {
            return;
        }

        await LoadMorePageAsync(cursor, LoadMoreMode.Normal, CancellationToken.None);
    }

    /// <summary>
    /// Повторяет первую загрузку после ошибки.
    /// </summary>
    /// <remarks>
    /// «Повторить» значит «повторить сейчас»: цикл останавливается приватно (публичный
    /// <see cref="StopAutoRetry"/> ещё и пометил бы страницу скрытой), страница читается без
    /// паузы, а цикл запускается заново только если новый сбой снова повторяемый — это делает
    /// <see cref="SetPageFailure"/>. Успех цикл не запускает: повторять больше нечего.
    /// </remarks>
    [RelayCommand]
    private async Task RetryAsync()
    {
        if (!IsAuthenticated)
        {
            return;
        }

        StopAutoRetryLoop();

        ErrorMessage = null;
        NotifyViewState();

        await LoadFirstPageAsync(FirstPageMode.Initial, CancellationToken.None);

        TryStartAutoRetry();
    }

    /// <summary>
    /// Повторяет догрузку после ошибки, не трогая загруженные строки.
    /// </summary>
    /// <remarks>
    /// Цикл догрузки останавливается, страница читается сразу, а цикл возвращается к жизни
    /// только при новом повторяемом сбое — это делает <see cref="SetLoadMoreFailure"/>.
    /// Нажатие не «оживляет» скрытую страницу: запуск цикла проверяет <c>_isPageVisible</c>.
    /// </remarks>
    [RelayCommand]
    private async Task RetryLoadMoreAsync()
    {
        StopLoadMoreAutoRetryLoop();

        var cursor = _nextCursor;

        if (!IsAuthenticated || IsFirstLoading || cursor is null)
        {
            return;
        }

        await LoadMorePageAsync(cursor, LoadMoreMode.Normal, CancellationToken.None);
    }

    /// <summary>
    /// Закрывает баннер о результате действия.
    /// </summary>
    [RelayCommand]
    private void DismissAnnouncement() => Announcement = null;

    /// <summary>
    /// Просит страницу открыть правку отзыва.
    /// </summary>
    /// <param name="item">Строка списка.</param>
    [RelayCommand]
    private void Edit(MyReviewListItem? item)
    {
        if (item is null || item.HasPendingOperation)
        {
            return;
        }

        EditRequested?.Invoke(this, item);
    }

    /// <summary>
    /// Просит страницу открыть сравнение конфликтной операции.
    /// </summary>
    /// <param name="item">Строка списка в статусе <c>Conflict</c>.</param>
    [RelayCommand]
    private void ResolveConflict(MyReviewListItem? item)
    {
        if (item is null
            || !item.HasPendingConflict
            || item.PendingOperationId is not { } operationId)
        {
            return;
        }

        ResolveConflictRequested?.Invoke(this, operationId);
    }

    /// <summary>
    /// Читает первую страницу и заменяет список.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Поколение сдвигается на старте: ответ, пришедший после обновления или завершения
    /// сессии, отбрасывается. Ошибка тихого обновления не стирает уже загруженные строки.
    /// </para>
    /// <para>
    /// Режим <see cref="FirstPageMode.Retry"/> — попытка цикла автоповтора: причина ошибки
    /// остаётся на экране до ответа, иначе каждый повтор мигал бы пустым экраном и кнопкой,
    /// которую некуда нажать. Запрос первой страницы не имеет параметров, поэтому снимка у
    /// него нет: повторяемость определяется видом сбоя.
    /// </para>
    /// </remarks>
    /// <param name="mode">Показать индикатор, обновить молча или повторить в фоне.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё одна попытка.</returns>
    private async Task<ApiFailureKind> LoadFirstPageAsync(
        FirstPageMode mode,
        CancellationToken cancellationToken)
    {
        _generation++;
        var generation = _generation;

        if (mode != FirstPageMode.Retry)
        {
            ErrorMessage = null;
            LoadMoreError = null;
            _firstPageFailureKind = ApiFailureKind.None;
        }

        if (mode == FirstPageMode.Initial)
        {
            IsFirstLoading = true;
        }

        NotifyViewState();

        var kind = ApiFailureKind.None;

        try
        {
            var result = await ReadReviewsAsync(
                async ct =>
                {
                    var page = await _reviewsApi.GetMyReviewsAsync(cursor: null, PageSize, ct);

                    return new MyReviewsSnapshot(page.Items, page.NextCursor);
                },
                cancellationToken);

            if (generation != _generation)
            {
                return ApiFailureKind.None;
            }

            var snapshot = result.Value;

            Items.Clear();
            _loadedReviews.Clear();

            foreach (var review in snapshot.Items)
            {
                _loadedReviews.Add(review);
                Items.Add(new MyReviewListItem(review));
            }

            _nextCursor = snapshot.NextCursor;
            SetOfflineSavedAt(result.FromCache ? result.SavedAt : null);
            IsFirstLoading = false;
            ErrorMessage = null;
            LoadMoreError = null;
            _firstPageFailureKind = ApiFailureKind.None;
            _loadMoreFailureKind = ApiFailureKind.None;
            _loadMoreRetryCursor = null;

            ApplyPendingOverlay();
            NotifyViewState();
        }
        catch (Exception exception)
        {
            kind = ApiFailureClassifier.Classify(exception, cancellationToken);

            if (kind != ApiFailureKind.None)
            {
                if (exception is BarberSearchApiException
                    {
                        StatusCode: HttpStatusCode.Unauthorized,
                    })
                {
                    // 401 окончателен по классификации и вдобавок гасит сессию: возврат на
                    // вкладку «Профиль» важнее любого текста в списке.
                    await EndSessionAsync();
                }
                else
                {
                    SetPageFailure(generation, DescribeFirstPageFailure(exception, kind), kind);
                }
            }
        }
        finally
        {
            if (generation == _generation)
            {
                IsFirstLoading = false;
                NotifyViewState();
            }
        }

        return kind;
    }

    /// <summary>
    /// Одна попытка цикла: перечитать первую страницу, не гася ошибку.
    /// </summary>
    /// <remarks>
    /// Условия перепроверяются на момент попытки: пока цикл ждал паузу, список могли
    /// перечитать вручную. Тогда повторять нечего, и цикл останавливается.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    private Task<ApiFailureKind> RetryFirstPageAsync(CancellationToken cancellationToken)
    {
        if (ErrorMessage is null || !_firstPageFailureKind.IsRetryable())
        {
            return Task.FromResult(ApiFailureKind.None);
        }

        return LoadFirstPageAsync(FirstPageMode.Retry, cancellationToken);
    }

    /// <summary>
    /// Показывает ошибку страницы, но не стирает уже загруженные строки.
    /// </summary>
    /// <param name="generation">Поколение ответов, к которому относится сбой.</param>
    /// <param name="message">Текст для человека.</param>
    /// <param name="kind">Вид сбоя: по нему решает цикл автоповтора.</param>
    private void SetPageFailure(int generation, string message, ApiFailureKind kind)
    {
        if (generation != _generation)
        {
            return;
        }

        IsFirstLoading = false;
        _firstPageFailureKind = kind;

        if (Items.Count == 0)
        {
            ErrorMessage = message;
        }

        NotifyViewState();

        // Сбой пришёл, пока страница видна: цикл может повторить чтение сам. Если он уже
        // работает, Start ничего не сделает — второй цикл удвоил бы запросы.
        TryStartAutoRetry();
    }

    /// <summary>
    /// Запускает цикл первой страницы, если страница видна, сбой повторяемый и ничего не грузится.
    /// </summary>
    /// <remarks>
    /// Отдельный метод нужен потому, что «видна» — сигнал страницы, а не следствие нажатия:
    /// повтор после сбоя запускается и из завершения загрузки, но только пока страница видна.
    /// </remarks>
    private void TryStartAutoRetry()
    {
        if (!_isPageVisible || !IsAuthenticated || ShowLoading)
        {
            return;
        }

        if (ErrorMessage is null || !_firstPageFailureKind.IsRetryable())
        {
            return;
        }

        _autoRetry.Start(RetryFirstPageAsync);
    }

    /// <summary>
    /// Останавливает цикл первой страницы, не трогая признак «страница видна».
    /// </summary>
    /// <remarks>
    /// Нужен кнопке «Повторить»: она останавливает фон, но страница остаётся видимой, и после
    /// ответа цикл имеет право запуститься снова. Публичный <see cref="StopAutoRetry"/>
    /// дополнительно помечает страницу скрытой — для кнопки это неверно.
    /// </remarks>
    private void StopAutoRetryLoop() => _autoRetry.Stop();

    /// <summary>
    /// Переключает строку «Пробуем снова…» вслед за состоянием цикла.
    /// </summary>
    private void OnAutoRetryStateChanged(object? sender, EventArgs e) =>
        IsAutoRetrying = _autoRetry.IsRunning;

    /// <summary>
    /// Читает следующую страницу — обычной догрузкой или тихой попыткой цикла.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Курсор приходит аргументом, а не берётся из текущего <c>_nextCursor</c>: тихая попытка
    /// обязана повторить упавший запрос, даже если список успели обновить. Успех очищает
    /// ошибку; неудача оставляет строки, причину и курсор как были.
    /// </para>
    /// <para>
    /// Оба режима поднимают <see cref="IsLoadingMore"/>: это по-прежнему одно чтение одной
    /// страницы. Поэтому догрузка, которую запустит прокрутка во время тихой попытки, просто
    /// не начнётся — второе чтение того же курсора добавило бы те же строки дважды. Попытка,
    /// которая должна начаться поверх уже идущей обычной догрузки, уступает ей и не делает
    /// запроса вовсе (см. <see cref="RetryLoadMoreAttemptAsync"/>).
    /// </para>
    /// </remarks>
    /// <param name="cursor">Курсор упавшей страницы: повтор несёт именно его.</param>
    /// <param name="mode">Обычная догрузка или тихая попытка цикла.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Вид сбоя: по нему второй цикл решает, нужна ли ещё одна попытка.</returns>
    private async Task<ApiFailureKind> LoadMorePageAsync(
        string cursor,
        LoadMoreMode mode,
        CancellationToken cancellationToken)
    {
        IsLoadingMore = true;

        if (mode == LoadMoreMode.Normal)
        {
            LoadMoreError = null;
            _loadMoreFailureKind = ApiFailureKind.None;
        }

        NotifyViewState();

        var generation = _generation;
        var kind = ApiFailureKind.None;

        // Снимок дополняется новой страницей поверх строк на момент старта: запоздавший ответ
        // не должен склеить строки уже перечитанного списка с устаревшей страницей.
        var loaded = _loadedReviews.ToList();

        try
        {
            var result = await ReadReviewsAsync(
                async ct =>
                {
                    var page = await _reviewsApi.GetMyReviewsAsync(cursor, PageSize, ct);

                    return new MyReviewsSnapshot(
                        MergeLoadedReviews(loaded, page.Items),
                        page.NextCursor);
                },
                cancellationToken);

            if (result.FromCache)
            {
                // Кэш — это уже показанный снимок, а не следующая страница: принять его за
                // догрузку значило бы продублировать строки. Поэтому офлайн даёт прежнюю сетевую
                // ошибку, а строки и курсор остаются на месте.
                kind = ApiFailureKind.Transport;

                if (generation == _generation && _nextCursor == cursor)
                {
                    SetLoadMoreFailure(cursor, NetworkErrorText, kind);
                }

                return kind;
            }

            if (generation != _generation || _nextCursor != cursor)
            {
                // Пока читали, список перечитали первой страницей или страницу уже догрузила
                // обычная догрузка: ответ устарел. Курсор, снятый на старте, и есть защита от
                // второго добавления той же страницы.
                return ApiFailureKind.None;
            }

            AppendItems(result.Value.Items);
            _loadedReviews = result.Value.Items.ToList();
            _nextCursor = result.Value.NextCursor;
            LoadMoreError = null;
            _loadMoreFailureKind = ApiFailureKind.None;
            _loadMoreRetryCursor = null;

            NotifyViewState();
        }
        catch (Exception exception)
        {
            kind = ApiFailureClassifier.Classify(exception, cancellationToken);

            if (kind != ApiFailureKind.None)
            {
                if (exception is BarberSearchApiException
                    {
                        StatusCode: HttpStatusCode.Unauthorized,
                    })
                {
                    await EndSessionAsync();
                }
                else if (generation == _generation && _nextCursor == cursor)
                {
                    SetLoadMoreFailure(cursor, DescribeLoadMoreFailure(exception, kind), kind);
                }
            }
        }
        finally
        {
            // Флаг снимается всегда, а не только при совпавшем поколении: первая страница,
            // перечитанная поверх догрузки, поколение сдвигает, но флаг не трогает — иначе
            // он остался бы поднятым навсегда и догрузка больше не запустилась бы.
            // Тихая попытка поднимала тот же флаг, поэтому снимает его тоже она.
            IsLoadingMore = false;
            NotifyViewState();
        }

        return kind;
    }

    /// <summary>
    /// Одна попытка цикла: повторить упавшую догрузку тем же курсором.
    /// </summary>
    /// <remarks>
    /// Условия перепроверяются на момент попытки: пока цикл ждал паузу, ошибку могли снять
    /// или страницу могли уже догрузить. Тогда повторять нечего, и цикл останавливается —
    /// так терминальный сбой после повторяемого не оживляет цикл.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    private Task<ApiFailureKind> RetryLoadMoreAttemptAsync(CancellationToken cancellationToken)
    {
        if (_loadMoreRetryCursor is not { } cursor
            || LoadMoreError is null
            || !_loadMoreFailureKind.IsRetryable()
            || _nextCursor != cursor
            || IsLoadingMore)
        {
            return Task.FromResult(ApiFailureKind.None);
        }

        return LoadMorePageAsync(cursor, LoadMoreMode.Retry, cancellationToken);
    }

    /// <summary>
    /// Показывает ошибку догрузки и запоминает снимок упавшего запроса.
    /// </summary>
    /// <remarks>
    /// Вид сбоя запоминается для каждого неуспеха, а не только для повторяемого: иначе
    /// «транспорт, потом 404» оставил бы в памяти старый <see cref="ApiFailureKind.Transport"/>,
    /// и «Повторить» снова запустила бы цикл на отказе, который не изменится.
    /// </remarks>
    /// <param name="cursor">Курсор упавшей страницы.</param>
    /// <param name="message">Текст для человека.</param>
    /// <param name="kind">Вид сбоя: по нему решает цикл автоповтора.</param>
    private void SetLoadMoreFailure(string cursor, string message, ApiFailureKind kind)
    {
        IsLoadingMore = false;
        LoadMoreError = message;
        _loadMoreFailureKind = kind;
        _loadMoreRetryCursor = cursor;

        NotifyViewState();

        // Сбой пришёл, пока страница видна: цикл может повторить догрузку сам. Если он уже
        // работает, Start ничего не сделает — второй цикл удвоил бы запросы.
        TryStartLoadMoreAutoRetry();
    }

    /// <summary>
    /// Запускает цикл догрузки, если страница видна, сбой повторяемый и есть снимок курсора.
    /// </summary>
    /// <remarks>
    /// Снимок — курсор на момент сбоя, а не текущий: обновление списка между попытками не
    /// должно подменить повторяемый запрос. Уступать обычной догрузке цикл умеет сам —
    /// <see cref="RetryLoadMoreAttemptAsync"/> перепроверяет условия.
    /// </remarks>
    private void TryStartLoadMoreAutoRetry()
    {
        if (!_isPageVisible || !IsAuthenticated)
        {
            return;
        }

        if (_loadMoreRetryCursor is null
            || LoadMoreError is null
            || !_loadMoreFailureKind.IsRetryable()
            || IsFirstLoading)
        {
            return;
        }

        _loadMoreAutoRetry.Start(RetryLoadMoreAttemptAsync);
    }

    /// <summary>
    /// Останавливает цикл догрузки, не трогая признак «страница видна».
    /// </summary>
    /// <remarks>
    /// Нужен кнопке «Повторить» в футере: она останавливает фон, но страница остаётся
    /// видимой, и после ответа цикл имеет право запуститься снова. Публичный
    /// <see cref="StopAutoRetry"/> дополнительно пометил бы страницу скрытой.
    /// </remarks>
    private void StopLoadMoreAutoRetryLoop() => _loadMoreAutoRetry.Stop();

    /// <summary>
    /// Переключает строку «Пробуем снова…» в футере вслед за состоянием цикла догрузки.
    /// </summary>
    private void OnLoadMoreAutoRetryStateChanged(object? sender, EventArgs e) =>
        IsLoadMoreAutoRetrying = _loadMoreAutoRetry.IsRunning;

    /// <summary>
    /// Переводит сбой чтения первой страницы в текст, не показывая английский <c>detail</c>.
    /// </summary>
    private static string DescribeFirstPageFailure(Exception exception, ApiFailureKind kind) =>
        kind == ApiFailureKind.Transport
            ? NetworkErrorText
            : exception is BarberSearchApiException apiException
                ? DescribeFailure(apiException, LoadErrorText)
                : LoadErrorText;

    /// <summary>
    /// Переводит сбой догрузки в текст, не показывая английский <c>detail</c>.
    /// </summary>
    /// <remarks>
    /// Таймаут транспорта классификатор уже считает «нет связи»: раньше он приходил
    /// отменой и получал общий текст догрузки, а человек не видел, что ответа не было.
    /// </remarks>
    private static string DescribeLoadMoreFailure(Exception exception, ApiFailureKind kind) =>
        kind == ApiFailureKind.Transport
            ? NetworkErrorText
            : exception is BarberSearchApiException apiException
                ? DescribeFailure(apiException, LoadMoreErrorText)
                : LoadMoreErrorText;

    /// <summary>
    /// Переводит сбой API в текст, не показывая английский <c>detail</c>.
    /// </summary>
    private static string DescribeFailure(BarberSearchApiException exception, string fallback) =>
        exception.StatusCode == HttpStatusCode.TooManyRequests ? TooManyRequestsText : fallback;

    /// <summary>
    /// Догружает следующую страницу, если удаление опустошило список.
    /// </summary>
    /// <remarks>
    /// Пустая страница при наличии курсора — это не конец списка: следующая страница
    /// существует, и показывать пустое состояние значило бы врать. Если курсора нет —
    /// отзывов действительно больше нет.
    /// </remarks>
    private async Task FillEmptiedPageAsync()
    {
        NotifyViewState();

        if (Items.Count == 0 && CanLoadMore)
        {
            await LoadMoreAsync();
        }
    }

    /// <summary>
    /// Ставит удаление отзыва в очередь и не убирает строку до подтверждения.
    /// </summary>
    /// <param name="item">Удаляемая строка.</param>
    /// <returns>Причина ошибки постановки либо <c>null</c>.</returns>
    private async Task<string?> EnqueueReviewDeleteAsync(MyReviewListItem item)
    {
        if (item.HasPendingOperation)
        {
            return null;
        }

        item.IsDeleting = true;

        try
        {
            var result = await _outbox!.EnqueueAsync(
                OutboxOperations.DeleteReview(item.Id, NormalizeVersion(item.UpdatedAt)));

            switch (result.Outcome)
            {
                case OutboxOperationOutcome.Enqueued:
                    await RefreshPendingAsync();

                    return null;
                case OutboxOperationOutcome.NoSession:
                    await EndSessionAsync();

                    return null;
                default:
                    return DeleteFailedText;
            }
        }
        finally
        {
            item.IsDeleting = false;
        }
    }

    /// <summary>
    /// Тихо перечитывает первую страницу после подтверждения операции очереди или delta.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Одновременно идёт не более одного чтения: повторное событие во время чтения лишь
    /// просит выполнить его ещё раз после ответа. Пока идёт другая операция экрана
    /// (первая загрузка, догрузка, свайп или цикл повтора), тихое чтение уступает ей и не
    /// создаёт второй параллельный запрос.
    /// </para>
    /// <para>
    /// Ошибка чтения не откатывает уже снятое подтверждённое состояние и не показывает
    /// человеку новую ошибку: строки и пометка офлайна остаются как были. Уже загруженные
    /// следующие страницы сохраняются: первая страница обновляет свои строки, а хвост
    /// дописывается без дублей.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task RereadFirstPageAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref _rereadActive, 1, 0) != 0)
        {
            Interlocked.Exchange(ref _rereadRequested, 1);

            return;
        }

        try
        {
            do
            {
                Interlocked.Exchange(ref _rereadRequested, 0);

                if (!IsAuthenticated || !HasLoaded)
                {
                    return;
                }

                if (IsFirstLoading
                    || IsLoadingMore
                    || IsRefreshing
                    || _autoRetry.IsRunning
                    || _loadMoreAutoRetry.IsRunning)
                {
                    continue;
                }

                await RereadFirstPageCoreAsync(cancellationToken);
            }
            while (Interlocked.Exchange(ref _rereadRequested, 0) == 1);
        }
        finally
        {
            Volatile.Write(ref _rereadActive, 0);
        }
    }

    /// <summary>
    /// Одна тихая попытка перечитать первую страницу с сохранением загруженного хвоста.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task RereadFirstPageCoreAsync(CancellationToken cancellationToken)
    {
        var generation = ++_generation;
        var loaded = _loadedReviews.ToList();
        var cursor = _nextCursor;
        var hasLoadedNextPages = loaded.Count > PageSize;

        try
        {
            var result = await ReadReviewsAsync(
                async ct =>
                {
                    var page = await _reviewsApi.GetMyReviewsAsync(cursor: null, PageSize, ct);
                    var merged = MergeFirstPage(loaded, page.Items);
                    var nextCursor = hasLoadedNextPages ? cursor : page.NextCursor;

                    return new MyReviewsSnapshot(merged, nextCursor);
                },
                cancellationToken);

            if (generation != _generation)
            {
                return;
            }

            if (result.FromCache)
            {
                // Снимок — уже показанный список, а не новая первая страница. Принимать его за
                // результат тихого чтения значило бы откатить строки и пометку офлайна.
                return;
            }

            var snapshot = result.Value;

            RebuildItems(snapshot.Items);
            _nextCursor = snapshot.NextCursor;
            SetOfflineSavedAt(null);
            IsFirstLoading = false;
            ErrorMessage = null;
            LoadMoreError = null;
            _firstPageFailureKind = ApiFailureKind.None;
            _loadMoreFailureKind = ApiFailureKind.None;
            _loadMoreRetryCursor = null;

            ApplyPendingOverlay();
            NotifyViewState();
        }
        catch (Exception exception)
        {
            var kind = ApiFailureClassifier.Classify(exception, cancellationToken);

            if (kind != ApiFailureKind.None
                && exception is BarberSearchApiException
                {
                    StatusCode: HttpStatusCode.Unauthorized,
                })
            {
                // Сессия погашена — это не ошибка чтения, а завершение входа; остальные сбои
                // тихого чтения проглатываются и оставляют текущие данные.
                await EndSessionAsync();
            }
        }
    }

    /// <summary>
    /// Строит pending-наложение из последнего снимка очереди.
    /// </summary>
    /// <remarks>
    /// Операции одной сущности идут по порядку: головная задаёт статус и причину отказа,
    /// а текст ожидающей правки берётся из самой свежей строки. Отклонённая операция и
    /// удаление показывают подтверждённые значения сервера.
    /// </remarks>
    private void ApplyPendingOverlay()
    {
        if (_outbox is null)
        {
            return;
        }

        foreach (var item in Items)
        {
            item.ClearPendingOperation();
        }

        PendingCreates.Clear();

        var groups = new Dictionary<Guid, List<OutboxOperation>>();

        foreach (var operation in _pendingOperations)
        {
            if (operation.Kind == OutboxOperationKind.ReviewCreate)
            {
                PendingCreates.Add(CreatePendingCreate(operation));

                continue;
            }

            if (operation.Kind is not (OutboxOperationKind.ReviewUpdate or OutboxOperationKind.ReviewDelete)
                || GetReviewId(operation) is not { } reviewId)
            {
                continue;
            }

            if (!groups.TryGetValue(reviewId, out var group))
            {
                group = [];
                groups[reviewId] = group;
            }

            group.Add(operation);
        }

        foreach (var (reviewId, group) in groups)
        {
            var item = Items.FirstOrDefault(candidate => candidate.Id == reviewId);

            if (item is null)
            {
                continue;
            }

            var head = group[0];
            var failed = head.Status == OutboxOperationStatus.Failed;
            var conflict = head.Status == OutboxOperationStatus.Conflict;
            var failure = failed ? DescribeReviewOperationFailure(head) : null;
            var conflictText = conflict ? OutboxText.DescribeConflict(head) : null;

            int? rating = null;
            string? text = null;

            if (!failed && !conflict)
            {
                for (var index = group.Count - 1; index >= 0; index--)
                {
                    if (group[index].Kind == OutboxOperationKind.ReviewUpdate
                        && TryDeserialize<ReviewUpdatePayload>(group[index].PayloadJson) is { } payload)
                    {
                        rating = payload.Rating;
                        text = payload.Text;

                        break;
                    }
                }
            }

            item.ShowPendingOperation(
                head.Id,
                head.Kind,
                failed,
                OutboxText.Status(head.Status),
                failure,
                rating,
                text,
                conflict,
                conflictText);
        }

        OnPropertyChanged(nameof(HasPendingCreates));
        NotifyViewState();
    }

    /// <summary>
    /// Собирает карточку ожидающего создания отзыва.
    /// </summary>
    /// <param name="operation">Операция <c>ReviewCreate</c>.</param>
    /// <returns>Карточка для верха списка.</returns>
    private static PendingReviewCreateItem CreatePendingCreate(OutboxOperation operation)
    {
        var payload = TryDeserialize<ReviewCreatePayload>(operation.PayloadJson);
        var failed = operation.Status == OutboxOperationStatus.Failed;

        return new PendingReviewCreateItem(
            operation.Id,
            payload?.Rating ?? 0,
            payload?.Text,
            OutboxText.Status(operation.Status),
            failed ? OutboxText.DescribeFailure(operation) : null);
    }

    /// <summary>
    /// Переводит отказ операции отзыва в текст, не показывая английский <c>detail</c>.
    /// </summary>
    /// <param name="operation">Отклонённая операция.</param>
    /// <returns>Причина для человека.</returns>
    private static string DescribeReviewOperationFailure(OutboxOperation operation)
    {
        if (operation.LastHttpStatus == (int)HttpStatusCode.Forbidden
            || HasCode(operation, "auth.forbidden"))
        {
            return operation.Kind switch
            {
                OutboxOperationKind.ReviewUpdate => Loc.T("Править отзыв может только его автор."),
                OutboxOperationKind.ReviewDelete => Loc.T("Удалить отзыв может только его автор."),
                _ => OutboxText.DescribeFailure(operation),
            };
        }

        if (operation.Kind == OutboxOperationKind.ReviewUpdate)
        {
            if (operation.LastHttpStatus == (int)HttpStatusCode.Conflict
                || HasCode(operation, "review.update.concurrencyConflict"))
            {
                return Loc.T("Отзыв изменился в другой вкладке — обновите список.");
            }

            if (operation.LastHttpStatus == (int)HttpStatusCode.NotFound
                || HasCode(operation, "review.notFound"))
            {
                return Loc.T("Отзыв больше не существует.");
            }

            if (HasCode(operation, "review.update.rating"))
            {
                return Loc.T("Оценка должна быть от 1 до 5.");
            }

            if (HasCode(operation, "review.update.text.tooLong"))
            {
                return Loc.T("Слишком длинный текст: максимум {0} символов.", BookingText.ReviewTextMaxLength);
            }
        }

        return OutboxText.DescribeFailure(operation);
    }

    /// <summary>
    /// Применяет подтверждённую правку к строке и снимку кэша до перечитывания.
    /// </summary>
    /// <param name="operation">Снимок операции <c>ReviewUpdate</c>.</param>
    private void ApplyConfirmedUpdate(OutboxOperation operation)
    {
        if (GetReviewId(operation) is not { } reviewId
            || TryDeserialize<ReviewUpdatePayload>(operation.PayloadJson) is not { } payload)
        {
            return;
        }

        var item = Items.FirstOrDefault(candidate => candidate.Id == reviewId);

        if (item is not null)
        {
            item.ApplyConfirmedUpdate(payload.Rating, payload.Text);
        }

        for (var index = 0; index < _loadedReviews.Count; index++)
        {
            var review = _loadedReviews[index];

            if (review.Id != reviewId)
            {
                continue;
            }

            _loadedReviews[index] = review with
            {
                Rating = payload.Rating,
                Text = payload.Text,
            };

            break;
        }
    }

    /// <summary>
    /// Убирает строку подтверждённо удалённого отзыва.
    /// </summary>
    /// <param name="operation">Снимок операции <c>ReviewDelete</c>.</param>
    private void RemoveConfirmedDelete(OutboxOperation operation)
    {
        if (GetReviewId(operation) is not { } reviewId)
        {
            return;
        }

        var item = Items.FirstOrDefault(candidate => candidate.Id == reviewId);

        if (item is not null)
        {
            RemoveItem(item);
        }
    }

    /// <summary>
    /// Вид операции — отзыв, за который отвечает этот экран.
    /// </summary>
    private static bool IsReviewOperation(OutboxOperationKind kind) =>
        kind is OutboxOperationKind.ReviewCreate
            or OutboxOperationKind.ReviewUpdate
            or OutboxOperationKind.ReviewDelete;

    /// <summary>
    /// Отказ правки из-за того, что отзыв уже изменили в другом месте.
    /// </summary>
    private static bool IsUpdateConflict(OutboxOperation operation) =>
        operation.LastHttpStatus == (int)HttpStatusCode.Conflict
        || HasCode(operation, "review.update.concurrencyConflict");

    /// <summary>
    /// Есть ли публичный код ошибки.
    /// </summary>
    private static bool HasCode(OutboxOperation operation, string code) =>
        operation.LastErrorCodes.Contains(code, StringComparer.Ordinal)
        || string.Equals(operation.LastErrorCode, code, StringComparison.Ordinal);

    /// <summary>
    /// Идентификатор отзыва из payload операции правки или удаления.
    /// </summary>
    private static Guid? GetReviewId(OutboxOperation operation) => operation.Kind switch
    {
        OutboxOperationKind.ReviewUpdate =>
            TryDeserialize<ReviewUpdatePayload>(operation.PayloadJson)?.ReviewId,
        OutboxOperationKind.ReviewDelete =>
            TryDeserialize<ReviewDeletePayload>(operation.PayloadJson)?.ReviewId,
        _ => null,
    };

    /// <summary>
    /// Читает payload операции; битый JSON не роняет экран.
    /// </summary>
    private static T? TryDeserialize<T>(string payloadJson)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(payloadJson, ApiJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Убирает строку из списка.
    /// </summary>
    private void RemoveItem(MyReviewListItem item)
    {
        Items.Remove(item);
        _loadedReviews.RemoveAll(review => review.Id == item.Id);
        NotifyViewState();
    }

    /// <summary>
    /// Дополняет список следующей страницей.
    /// </summary>
    /// <remarks>
    /// Отзыв, который уже есть в списке, не добавляется второй раз. Повтор упавшей догрузки
    /// идёт тем же курсором, и сервер может вернуть ту же строку: без этой проверки повтор
    /// добавил бы дубль и сломал порядок. Обычной догрузке проверка ничего не меняет — в норме
    /// страницы не пересекаются.
    /// </remarks>
    private void AppendItems(IReadOnlyList<MyReviewResponse> reviews)
    {
        foreach (var review in reviews)
        {
            if (Items.Any(item => item.Id == review.Id))
            {
                continue;
            }

            Items.Add(new MyReviewListItem(review));
        }

        ApplyPendingOverlay();
        NotifyViewState();
    }

    /// <summary>
    /// Читает отзывы через ридер: онлайн — из API и с записью снимка, офлайн — из кэша.
    /// </summary>
    /// <remarks>
    /// Отключённый параметр <c>offline</c> возвращает прежний прямой путь в API: экран ведёт
    /// себя ровно как до этапа, без кэша и пометки.
    /// </remarks>
    /// <typeparam name="T">Тип значения, которое экран показывает.</typeparam>
    /// <param name="fetchAsync">Запрос к API, возвращающий значение для кэша.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Значение и признак, пришло ли оно из локального кэша.</returns>
    private async Task<OfflineResult<T>> ReadReviewsAsync<T>(
        Func<CancellationToken, Task<T>> fetchAsync,
        CancellationToken cancellationToken)
    {
        if (_offline is null)
        {
            var value = await fetchAsync(cancellationToken);

            return new OfflineResult<T>(value, false, null);
        }

        return await _offline.ReadAsync(CacheKey, fetchAsync, CacheDurations.UserData, cancellationToken);
    }

    /// <summary>
    /// Перезаписывает сохранённый снимок текущими строками и курсором.
    /// </summary>
    /// <remarks>
    /// Нужен после успешного удаления: строка уже убрана из списка, и снимок должен совпасть
    /// с показанным. Ридер пишет кэш только при доступной сети; локальный сбой записи или
    /// отсутствие сети не превращают состоявшееся удаление в ошибку экрана.
    /// </remarks>
    private async Task SyncCachedSnapshotAsync()
    {
        if (_offline is null || !_session.IsAuthenticated)
        {
            return;
        }

        try
        {
            await _offline.ReadAsync(
                CacheKey,
                _ => Task.FromResult(new MyReviewsSnapshot(_loadedReviews.ToList(), _nextCursor)),
                CacheDurations.UserData,
                CancellationToken.None);
        }
        catch (Exception)
        {
            // Кэш — вспомогательная копия: удаление уже состоялось, и его результат не должен
            // зависеть от того, удалось ли перезаписать снимок.
        }
    }

    /// <summary>
    /// Пересобирает показанные строки из сырых ответов.
    /// </summary>
    /// <remarks>
    /// Нужно тихому перечитыванию: оно меняет и сырой снимок кэша, и строки списка одной
    /// операцией, не оставляя их расходящимися.
    /// </remarks>
    /// <param name="reviews">Строки в порядке списка.</param>
    private void RebuildItems(IReadOnlyList<MyReviewResponse> reviews)
    {
        Items.Clear();
        _loadedReviews.Clear();

        foreach (var review in reviews)
        {
            _loadedReviews.Add(review);
            Items.Add(new MyReviewListItem(review));
        }
    }

    /// <summary>
    /// Собирает список из новой первой страницы и уже загруженного хвоста.
    /// </summary>
    /// <remarks>
    /// Если загружена только первая страница, она заменяет список целиком. Иначе хвост
    /// сохраняется, а совпавшие с новой первой страницей строки не дублируются: тихое
    /// перечитывание не должно сбрасывать страницы, которые человек уже долистал.
    /// </remarks>
    /// <param name="loaded">Строки на момент начала чтения.</param>
    /// <param name="firstPage">Свежая первая страница сервера.</param>
    /// <returns>Список для показа и снимка кэша.</returns>
    private static List<MyReviewResponse> MergeFirstPage(
        List<MyReviewResponse> loaded,
        IReadOnlyList<MyReviewResponse> firstPage)
    {
        if (loaded.Count <= PageSize)
        {
            return firstPage.ToList();
        }

        var merged = firstPage.ToList();
        var firstPageIds = firstPage.Select(review => review.Id).ToHashSet();

        foreach (var review in loaded.Skip(PageSize))
        {
            if (!firstPageIds.Contains(review.Id))
            {
                merged.Add(review);
            }
        }

        return merged;
    }

    /// <summary>
    /// Приводит версию отзыва к значению для payload: <c>default</c> — отсутствие версии.
    /// </summary>
    /// <remarks>
    /// Старые снимки могли не содержать версии; отправлять <c>0001-01-01</c> как реальное
    /// ожидаемое время нельзя — для сервера это было бы заведомо чужим состоянием.
    /// </remarks>
    /// <param name="value">Версия из прочитанного ответа или <c>null</c>.</param>
    /// <returns>Версия либо <c>null</c> для прежнего безусловного поведения.</returns>
    private static DateTimeOffset? NormalizeVersion(DateTimeOffset? value) =>
        value is { } version && version != default ? version : null;

    /// <summary>
    /// Собирает снимок из уже загруженных строк и новой страницы без дублей.
    /// </summary>
    /// <remarks>
    /// Повтор упавшей догрузки тем же курсором может вернуть уже показанный отзыв: в снимок
    /// он попадает один раз и остаётся на своём месте в порядке списка.
    /// </remarks>
    /// <param name="loaded">Уже загруженные сырые ответы.</param>
    /// <param name="page">Строки новой страницы.</param>
    /// <returns>Склеенный список без повторов.</returns>
    private static List<MyReviewResponse> MergeLoadedReviews(
        IReadOnlyList<MyReviewResponse> loaded,
        IReadOnlyList<MyReviewResponse> page)
    {
        var merged = loaded.ToList();

        foreach (var review in page)
        {
            if (merged.All(item => item.Id != review.Id))
            {
                merged.Add(review);
            }
        }

        return merged;
    }

    /// <summary>
    /// Запоминает момент сохранения показанных данных из кэша и поднимает уведомления пометки.
    /// </summary>
    /// <remarks>
    /// Свежее чтение передаёт <c>null</c> и снимает пометку; сбой чтения её не трогает, потому
    /// что показанные строки при этом остаются прежними.
    /// </remarks>
    /// <param name="savedAt">Момент сохранения кэша либо <c>null</c>, если данные свежие.</param>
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
    /// Гасит сессию: пара мертва, страница вернёт на вкладку «Профиль».
    /// </summary>
    private async Task EndSessionAsync()
    {
        ApplySignedOutState();

        await _session.ClearAsync(CancellationToken.None);
    }

    /// <summary>
    /// Поднимает уведомления обо всех вычисляемых свойствах экрана.
    /// </summary>
    private void NotifyViewState()
    {
        OnPropertyChanged(nameof(ShowLoading));
        OnPropertyChanged(nameof(ShowError));
        OnPropertyChanged(nameof(ShowList));
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(CanLoadMore));
        OnPropertyChanged(nameof(ShowLoadMoreError));
        OnPropertyChanged(nameof(HasPendingCreates));
    }

    /// <summary>
    /// Режим загрузки первой страницы: показать индикатор, обновить молча или повторить в фоне.
    /// </summary>
    private enum FirstPageMode
    {
        Initial,

        Silent,

        /// <summary>
        /// Попытка цикла автоповтора: как <see cref="Silent"/>, но ошибка не стирается до ответа.
        /// </summary>
        /// <remarks>
        /// Иначе карточка с причиной и «Повторить» исчезала бы на каждой паузе, и человек видел
        /// бы мигание пустого экрана вместо того, что уже знает.
        /// </remarks>
        Retry,
    }

    /// <summary>
    /// Режим догрузки: обычная по прокрутке или тихая попытка цикла.
    /// </summary>
    /// <remarks>
    /// Третьего режима нет: кнопка «Повторить» в футере останавливает цикл и читает страницу
    /// обычным режимом — для неё это и есть «повторить сейчас», с индикатором и свежим ответом.
    /// </remarks>
    private enum LoadMoreMode
    {
        /// <summary>
        /// Обычная догрузка: индикатор, старая ошибка стирается, потому что её сменил жест.
        /// </summary>
        Normal,

        /// <summary>
        /// Тихая попытка цикла: причина и строки остаются, ответ решает исход.
        /// </summary>
        Retry,
    }
}

/// <summary>
/// Снимок списка «Мои отзывы» для локального кэша: загруженные строки и курсор следующей.
/// </summary>
/// <remarks>
/// Курсор лежит внутри снимка, а ключ кэша один на список: так офлайн восстанавливаются и
/// строки, и догрузка. Хранятся сырые ответы API, чтобы после восстановления карточки
/// собирались тем же <see cref="MyReviewListItem"/>, что и онлайн.
/// </remarks>
/// <param name="Items">Загруженные отзывы в порядке списка.</param>
/// <param name="NextCursor">Курсор следующей страницы либо <c>null</c>, если она последняя.</param>
public sealed record MyReviewsSnapshot(
    IReadOnlyList<MyReviewResponse> Items,
    string? NextCursor);
