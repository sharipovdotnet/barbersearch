using System.Net;
using System.Text.Json;
using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Api.Favorites;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels;

/// <summary>
/// Переключатель «в избранном» на карточке мастера.
/// </summary>
/// <remarks>
/// <para>
/// Секция, а не второй экран: карточка уже держит профиль и слоты, и переключателю нужны
/// только собственный признак, занятость и причина сбоя. Состояние отражает список
/// <c>GET api/users/me/favorites</c>, а не отдельное чтение признака — списка достаточно,
/// и второго запроса на строку нет.
/// </para>
/// <para>
/// Свой профиль не переключается: сервер ответил бы <c>400 user.addFavorite.self</c>, поэтому
/// признак «это мой профиль» приходит из <c>GET api/auth/me</c> и прячет кнопку — того же
/// ответа хватает для <c>userId</c> в записи. Если <c>/me</c> не прочитался, кнопка скрыта:
/// без идентификатора пользователя запись не собрать.
/// </para>
/// <para>
/// Записи идемпотентны по смыслу: <c>409 duplicate</c> при добавлении значит «уже в избранном»,
/// <c>404 notFound</c> при удалении — «уже убрано». Оба ответа экран считает успехом, поэтому
/// первое нажатие исправляет и состояние, прочитанное с ошибкой. Записи не повторяются
/// автоматически: после сбоя исход неизвестен, и повторное нажатие решает человек.
/// </para>
/// <para>
/// С очередью (<see cref="IOutbox"/>) тап не ходит в сеть: операция <c>FavoriteSet</c> ставится
/// локально, сердечко сразу показывает желаемое состояние, а строка статуса — «Ожидает отправки»
/// или «Отправляется…». Отклонённая операция возвращает подтверждённое состояние и даёт причину,
/// «Повторить» и «Удалить». Без очереди (<c>outbox == null</c>) остаётся прежний прямой путь.
/// </para>
/// </remarks>
public sealed partial class BarberFavoriteToggle : ObservableObject
{
    /// <summary>
    /// Собственный профиль нельзя добавить в избранное: код ответа <c>400</c>.
    /// </summary>
    private const string AddSelfCode = "user.addFavorite.self";

    private static string UpdateFailedText => Loc.T("Не удалось изменить избранное.");
    private static string SessionExpiredText => Loc.T("Сессия истекла — войдите снова.");

    private readonly IFavoritesApi _favoritesApi;
    private readonly IAccountApi _accountApi;
    private readonly TokenSession _session;
    private readonly IOfflineReader? _offline;
    private readonly IOutbox? _outbox;
    private readonly IOutboxSync? _outboxSync;

    private Guid _barberProfileId;
    private Guid _userId;
    private DateTimeOffset? _offlineSavedAt;
    private bool _confirmedFavorite;
    private bool? _queuedFavorite;
    private Guid? _failedOperationId;
    private int _confirmedVersion;
    private int _tapGeneration;
    private int _reloadInProgress;
    private readonly object _enqueueSync = new();
    private Task _enqueueTail = Task.CompletedTask;

    /// <summary>
    /// Создаёт переключатель.
    /// </summary>
    /// <param name="favoritesApi">Список и две записи избранного.</param>
    /// <param name="accountApi">Текущий пользователь: <c>userId</c> и свой профиль мастера.</param>
    /// <param name="session">Сессия — источник правды о входе.</param>
    /// <param name="offline">
    /// Локальный кэш чтений; <c>null</c> — прежнее поведение без кэша, все чтения идут в сеть.
    /// Необязательный параметр, чтобы существующие вызовы не менялись.
    /// </param>
    /// <param name="outbox">
    /// Очередь исходящих операций; <c>null</c> — прежний прямой путь к API.
    /// </param>
    /// <param name="outboxSync">
    /// Движок очереди: появление карточки с неотправленной операцией вежливо просит
    /// синхронизацию (с учётом паузы); <c>null</c> — запрос синхронизации не нужен.
    /// </param>
    /// <exception cref="ArgumentNullException">Зависимость не передана.</exception>
    public BarberFavoriteToggle(
        IFavoritesApi favoritesApi,
        IAccountApi accountApi,
        TokenSession session,
        IOfflineReader? offline = null,
        IOutbox? outbox = null,
        IOutboxSync? outboxSync = null)
    {
        ArgumentNullException.ThrowIfNull(favoritesApi);
        ArgumentNullException.ThrowIfNull(accountApi);
        ArgumentNullException.ThrowIfNull(session);

        _favoritesApi = favoritesApi;
        _accountApi = accountApi;
        _session = session;
        _offline = offline;
        _outbox = outbox;
        _outboxSync = outboxSync;
    }

    /// <summary>
    /// Момент сохранения списка избранного, если показанное состояние прочитано из кэша;
    /// <c>null</c>, когда список свежий, не прочитан или кэша нет.
    /// </summary>
    /// <remarks>
    /// Признак «в избранном» — показываемые данные, поэтому сохранённый список обязан включать
    /// пометку карточки. Вспомогательное чтение <c>/me</c> в этот момент не входит: по нему
    /// кнопка только решает, показывать ли себя.
    /// </remarks>
    public DateTimeOffset? OfflineSavedAt => _offlineSavedAt;

    /// <summary>
    /// Происхождение показанного состояния изменилось: карточка пересобирает свою пометку.
    /// </summary>
    public event EventHandler? OfflineStateChanged;

    /// <summary>
    /// Мастер сейчас в избранном.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActionText))]
    [NotifyPropertyChangedFor(nameof(AccessibilityLabel))]
    private bool _isFavorite;

    /// <summary>
    /// Идёт чтение состояния или запись: кнопка не принимает второе нажатие.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    private bool _isBusy;

    /// <summary>
    /// Кнопку можно показать: пользователь вошёл, а профиль — не его собственный.
    /// </summary>
    [ObservableProperty]
    private bool _isAvailable;

    /// <summary>
    /// Сессия действует; скрывает кнопку после <c>401</c>.
    /// </summary>
    [ObservableProperty]
    private bool _isAuthenticated;

    /// <summary>
    /// Причина последнего сбоя записи; <c>null</c>, когда её нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorText;

    /// <summary>
    /// У мастера есть неотправленная операция: ожидает, отправляется или отклонена.
    /// </summary>
    /// <remarks>
    /// Имя из общего контракта экранов: строка статуса видна и у отклонённой операции, потому
    /// что «Не отправлено» — тоже состояние очереди, а не только ожидание.
    /// </remarks>
    [ObservableProperty]
    private bool _hasPendingOperation;

    /// <summary>
    /// Текст строки статуса; пустая строка, когда операции нет.
    /// </summary>
    [ObservableProperty]
    private string _pendingStatusText = string.Empty;

    /// <summary>
    /// Операция отклонена сервером: показываются причина и кнопки «Повторить»/«Удалить».
    /// </summary>
    [ObservableProperty]
    private bool _hasFailedOperation;

    /// <summary>
    /// Кнопка не занята — для показа иконки вместо индикатора.
    /// </summary>
    public bool IsNotBusy => !IsBusy;

    /// <summary>
    /// Есть причина сбоя для показа.
    /// </summary>
    public bool HasError => ErrorText is not null;

    /// <summary>
    /// Подпись действия по состоянию: «В избранное» или «В избранном».
    /// </summary>
    public string ActionText => IsFavorite ? Loc.T("В избранном") : Loc.T("В избранное");

    /// <summary>
    /// Подпись для экранного диктора: действие, а не состояние.
    /// </summary>
    public string AccessibilityLabel => IsFavorite
        ? Loc.T("Убрать из избранного")
        : Loc.T("Добавить в избранное");

    /// <summary>
    /// Читает состояние для открытого профиля.
    /// </summary>
    /// <remarks>
    /// Вызывается карточкой после загрузки профиля и после смены входа. Повторный вызов
    /// перезаписывает состояние: карточка так узнаёт, что человек вошёл уже после её открытия.
    /// Ошибки чтения не показываются: состояние избранного — не данные карточки, а без списка
    /// первый тап всё равно исправит признак идемпотентным ответом сервера.
    /// При очереди поверх подтверждённого состояния накладывается неотправленная операция
    /// этого мастера: желаемое состояние и статус; отклонённая операция показывает
    /// подтверждённое состояние, причину и управление повтором/удалением.
    /// </remarks>
    /// <param name="barberProfileId">Профиль, на карточке которого стоит кнопка.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task InitializeAsync(Guid barberProfileId, CancellationToken cancellationToken = default)
    {
        Reset();

        var confirmedVersion = _confirmedVersion;

        _barberProfileId = barberProfileId;

        if (barberProfileId == Guid.Empty)
        {
            return;
        }

        await _session.EnsureLoadedAsync(cancellationToken);

        IsAuthenticated = _session.IsAuthenticated;

        if (!IsAuthenticated)
        {
            return;
        }

        IsBusy = true;

        try
        {
            var me = await ReadMeAsync(cancellationToken);

            // Свой профиль — не ошибка и не повод для запроса: сервер запретил бы добавление.
            if (me.BarberProfileId == barberProfileId)
            {
                IsAvailable = false;

                return;
            }

            _userId = me.Id;

            try
            {
                var favorites = await ReadFavoritesAsync(cancellationToken);

                if (confirmedVersion == _confirmedVersion)
                {
                    SetOfflineSavedAt(favorites.FromCache ? favorites.SavedAt : null);
                    UpdateConfirmedFavorite(
                        favorites.Value.Items.Any(item => item.BarberProfileId == barberProfileId));
                }
            }
            catch (Exception exception)
            {
                if (confirmedVersion == _confirmedVersion)
                {
                    SetOfflineSavedAt(null);
                }

                // Отмена — тихий выход, остальное оставляет признак «не в избранном»: список
                // не прочитан, но первое нажатие уточнит состояние ответом сервера.
                if (ApiFailureClassifier.Classify(exception, cancellationToken) == ApiFailureKind.None)
                {
                    return;
                }

                if (exception is BarberSearchApiException { StatusCode: HttpStatusCode.Unauthorized })
                {
                    // Токен умер между /me и списком: пара уже стёрта обработчиком, кнопка
                    // прячется вместе с сессией, а не предлагает запись без входа.
                    await EndSessionAsync();

                    return;
                }

                if (confirmedVersion == _confirmedVersion)
                {
                    UpdateConfirmedFavorite(false);
                }
            }

            await ApplyOutboxAfterReadAsync(cancellationToken);

            IsAvailable = true;
        }
        catch (Exception exception)
        {
            SetOfflineSavedAt(null);

            if (ApiFailureClassifier.Classify(exception, cancellationToken) == ApiFailureKind.None)
            {
                return;
            }

            if (exception is BarberSearchApiException { StatusCode: HttpStatusCode.Unauthorized })
            {
                await EndSessionAsync();

                return;
            }

            // Без идентификатора пользователя запись собрать не из чего: кнопка скрыта.
            IsAvailable = false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Тихо перечитывает избранное после возврата на карточку, если на ней оставался
    /// неотправленный признак.
    /// </summary>
    /// <remarks>
    /// Нужен, когда операция завершилась или была удалена, пока страница не была подписана
    /// на события очереди: карточка живёт в стеке вкладки и снимает подписку при уходе.
    /// Перечитывание одно: если запрос уже идёт, второй не запускается.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task ReconcileAsync(CancellationToken cancellationToken = default)
    {
        if (_outbox is null || !IsAuthenticated || !IsAvailable || _barberProfileId == Guid.Empty)
        {
            return;
        }

        await ReloadFavoritesSilentlyAsync(cancellationToken);
    }

    /// <summary>
    /// Применяет событие очереди к состоянию переключателя.
    /// </summary>
    /// <remarks>
    /// Событие приходит с фонового потока; переход на UI-поток — дело страницы. Для
    /// <c>Completed</c> подтверждённый эффект применяется сразу, а затем избранное тихо
    /// перечитывается; ошибка перечитывания подтверждённый эффект не откатывает.
    /// </remarks>
    /// <param name="args">Изменение очереди.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task OnOutboxChangedAsync(
        OutboxChangedEventArgs args,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (_outbox is null || _barberProfileId == Guid.Empty || !IsOwnOperation(args.Operation))
        {
            return;
        }

        switch (args.Kind)
        {
            case OutboxChangeKind.Completed:
                ApplyCompleted(args.Operation);
                await ReloadFavoritesSilentlyAsync(cancellationToken);
                break;

            case OutboxChangeKind.Deleted:
                await RefreshOutboxStateAsync(null, cancellationToken);
                break;

            default:
                await RefreshOutboxStateAsync(args.Operation, cancellationToken);
                break;
        }
    }

    /// <summary>
    /// Тихо перечитывает избранное по событию delta-синхронизации.
    /// </summary>
    /// <remarks>
    /// Событие <c>favorites</c> — логическая инвалидация, а не подтверждение операции
    /// очереди: подтверждённый признак обновляется по серверному списку, а неотправленная
    /// операция этого мастера накладывается заново, поэтому желаемое состояние и пометка
    /// «Ожидает отправки»/«Отправляется…»/«Не отправлено» переживают чтение. Другие ресурсы
    /// переключатель не интересуют; ошибка чтения не стирает показ и не показывает причину.
    /// </remarks>
    /// <param name="resource">Ресурс, изменения которого применил delta-движок.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task OnSyncAppliedAsync(
        SyncResource resource,
        CancellationToken cancellationToken = default)
    {
        if (resource != SyncResource.Favorites
            || !IsAuthenticated
            || !IsAvailable
            || IsBusy
            || _barberProfileId == Guid.Empty
            || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        try
        {
            await ReloadFavoritesSilentlyAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Отмена — не ошибка: экран закрыли или ушли с него, показ остаётся прежним.
        }
    }

    /// <summary>
    /// Пробует отклонённую операцию снова — с тем же ключом и телом.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task RetryFailedAsync(CancellationToken cancellationToken)
    {
        if (_outbox is null || _failedOperationId is not { } operationId)
        {
            return;
        }

        try
        {
            await _outbox.RetryAsync(operationId, cancellationToken);
            await RefreshOutboxStateAsync(null, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Экран закрыли — состояние уже некому показывать.
        }
        catch (Exception)
        {
            await RefreshOutboxStateAsync(null, cancellationToken);
        }
    }

    /// <summary>
    /// Убирает отклонённую операцию из очереди и возвращает подтверждённое состояние.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task DeleteFailedAsync(CancellationToken cancellationToken)
    {
        if (_outbox is null || _failedOperationId is not { } operationId)
        {
            return;
        }

        try
        {
            await _outbox.DeleteAsync(operationId, cancellationToken);
            await RefreshOutboxStateAsync(null, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Экран закрыли — состояние уже некому показывать.
        }
        catch (Exception)
        {
            await RefreshOutboxStateAsync(null, cancellationToken);
        }
    }

    /// <summary>
    /// Добавляет мастера в избранное или убирает его оттуда.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Повторное нажатие во время запроса игнорируется: <see cref="IsBusy"/> держит его до
    /// ответа, а кнопка показывает индикатор. Признак меняется только после ответа сервера,
    /// поэтому «сердечко» не обещает результат, которого ещё нет.
    /// </para>
    /// <para>
    /// <c>409</c> при добавлении и <c>404</c> при удалении — не ошибки: это ответ «уже так».
    /// Сбой <c>401</c> гасит сессию и прячет кнопку, <c>429</c> и сеть показывают причину
    /// в строке под шапкой.
    /// </para>
    /// <para>
    /// С очередью тап лишь ставит <c>FavoriteSet</c> локально: сеть не блокирует кнопку,
    /// <see cref="IsBusy"/> не держится, а повторный тап разрешён — правила очереди сами
    /// заменят ожидающее состояние или добавят новое после строки в полёте.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ToggleAsync(CancellationToken cancellationToken)
    {
        if (!IsAvailable || _barberProfileId == Guid.Empty || _userId == Guid.Empty)
        {
            return;
        }

        if (_outbox is not null)
        {
            await ToggleViaOutboxAsync(cancellationToken);

            return;
        }

        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        ErrorText = null;

        var wasFavorite = IsFavorite;

        try
        {
            if (wasFavorite)
            {
                await RemoveAsync(cancellationToken);
            }
            else
            {
                await AddAsync(cancellationToken);
            }

            UpdateConfirmedFavorite(!wasFavorite);
        }
        catch (BarberSearchApiException exception)
            when (exception.StatusCode == HttpStatusCode.Unauthorized)
        {
            // Пара мертва: обработчик мог её уже стереть, но повторная очистка безвредна.
            IsFavorite = wasFavorite;
            ErrorText = SessionExpiredText;

            await EndSessionAsync();
        }
        catch (Exception exception)
        {
            var kind = ApiFailureClassifier.Classify(exception, cancellationToken);

            if (kind == ApiFailureKind.None)
            {
                return;
            }

            if (exception is BarberSearchApiException
                {
                    StatusCode: HttpStatusCode.BadRequest,
                } apiException
                && apiException.ErrorCodes.Contains(AddSelfCode, StringComparer.Ordinal))
            {
                // Свой профиль — состояние, а не сбой: кнопка больше не предлагается.
                IsFavorite = wasFavorite;
                IsAvailable = false;

                return;
            }

            IsFavorite = wasFavorite;
            ErrorText = BarberProfileText.ReadError(exception, kind, UpdateFailedText);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Ставит переключение в очередь и показывает неподтверждённое состояние.
    /// </summary>
    /// <remarks>
    /// Сеть не участвует: <see cref="IOutbox.EnqueueAsync"/> пишет локально, а синхронизация
    /// запускается сама. Поэтому <see cref="IsBusy"/> здесь не поднимается, а повторный тап
    /// приходит в очередь как новая операция (правила слияния решает хранилище). Желаемое
    /// состояние показывается сразу; подтверждённая копия не меняется до ответа сервера.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task ToggleViaOutboxAsync(CancellationToken cancellationToken)
    {
        var desired = !IsFavorite;
        var generation = ++_tapGeneration;

        IsFavorite = desired;

        try
        {
            var result = await EnqueueInOrderAsync(
                OutboxOperations.SetFavorite(_barberProfileId, desired),
                cancellationToken);

            if (generation != _tapGeneration)
            {
                // Более поздний тап уже владеет экраном: его результат покажет итог, а строка
                // этой постановки прочитается из очереди, когда он пересчитает наложение.
                return;
            }

            switch (result.Outcome)
            {
                case OutboxOperationOutcome.Enqueued:
                    _queuedFavorite = desired;
                    await ApplyEnqueuedAsync(result.Operation, cancellationToken);
                    break;

                case OutboxOperationOutcome.NoSession:
                    // Очередь не приняла операцию: сессия уже не та, что была при чтении.
                    RestoreQueuedOrConfirmed();
                    await EndSessionAsync();
                    // Сброс сессии гасит прежнюю причину; текст «сессия истекла» ставится после
                    // него, чтобы человек видел, почему сердечко вернулось и кнопка исчезла.
                    ErrorText = SessionExpiredText;
                    break;

                default:
                    // Запись в очередь не удалась: операция не поставлена, сердечко возвращается
                    // к последнему состоянию очереди, причина — существующий текст ошибки.
                    await RefreshOutboxStateAsync(null, cancellationToken);
                    ErrorText = UpdateFailedText;
                    break;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (generation == _tapGeneration)
            {
                RestoreQueuedOrConfirmed();
            }
        }
        catch (Exception)
        {
            if (generation == _tapGeneration)
            {
                RestoreQueuedOrConfirmed();
                ErrorText = UpdateFailedText;
            }
        }
    }

    /// <summary>
    /// Ставит операции в очередь строго в порядке нажатий.
    /// </summary>
    /// <remarks>
    /// <see cref="IOutbox.EnqueueAsync"/> асинхронен, и два быстрых тапа иначе могли бы
    /// записаться в хранилище в обратном порядке — тогда «последнее нажатие» стало бы
    /// не последним. Цепочка ждёт только локальную запись, а не сеть, и не держит
    /// <see cref="IsBusy"/>; отмена одного вызова не останавливает следующие.
    /// </remarks>
    /// <param name="request">Операция избранного.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Итог постановки.</returns>
    private async Task<OutboxEnqueueResult> EnqueueInOrderAsync(
        OutboxEnqueueRequest request,
        CancellationToken cancellationToken)
    {
        Task previous;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_enqueueSync)
        {
            previous = _enqueueTail;
            _enqueueTail = completion.Task;
        }

        try
        {
            await previous;

            return await _outbox!.EnqueueAsync(request, cancellationToken);
        }
        finally
        {
            completion.SetResult();
        }
    }

    /// <summary>
    /// Пересчитывает неподтверждённое состояние по очереди после постановки операции.
    /// </summary>
    /// <param name="operation">Сохранённая или слитая операция, если её вернул сервис.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task ApplyEnqueuedAsync(
        OutboxOperation? operation,
        CancellationToken cancellationToken)
    {
        var operations = await ReadOperationsAsync(cancellationToken);

        if (operations.Count == 0
            && operation is not null
            && IsOwnOperation(operation))
        {
            // Чтение очереди best-effort: если оно не удалось, итог постановки всё равно
            // показывается по возвращённой строке.
            operations = [operation];
        }

        ApplyOperations(operations);
    }

    /// <summary>
    /// Читает операции этого мастера из очереди.
    /// </summary>
    /// <remarks>
    /// Сбой чтения не роняет экран: очередь best-effort, а сердечко остаётся подтверждённым.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Операции избранного этого мастера в порядке <c>seq</c>.</returns>
    private async Task<IReadOnlyList<OutboxOperation>> ReadOperationsAsync(
        CancellationToken cancellationToken)
    {
        if (_outbox is null || _barberProfileId == Guid.Empty)
        {
            return [];
        }

        try
        {
            return await _outbox.GetOperationsAsync(
                OutboxOperationKind.FavoriteSet,
                OutboxEntityKeys.Barber(_barberProfileId),
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return [];
        }
    }

    /// <summary>
    /// Пересчитывает наложение очереди на подтверждённое состояние.
    /// </summary>
    /// <param name="fallback">
    /// Снимок из события на случай, если чтение очереди не удалось; <c>null</c> — только чтение.
    /// </param>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task RefreshOutboxStateAsync(
        OutboxOperation? fallback,
        CancellationToken cancellationToken)
    {
        var operations = await ReadOperationsAsync(cancellationToken);

        if (operations.Count == 0 && fallback is not null && IsOwnOperation(fallback))
        {
            operations = [fallback];
        }

        ApplyOperations(operations);
    }

    /// <summary>
    /// Применяет операции мастера: ожидающие дают желаемое состояние, отклонённая голова —
    /// подтверждённое состояние, причину и управление повтором/удалением.
    /// </summary>
    /// <param name="operations">Операции в порядке <c>seq</c>.</param>
    private void ApplyOperations(IReadOnlyList<OutboxOperation> operations)
    {
        var current = operations.Where(IsOwnOperation).ToList();

        if (current.Count == 0)
        {
            ClearOperationState();
            return;
        }

        var head = current[0];

        if (head.Status == OutboxOperationStatus.Failed)
        {
            // Голова сущности отклонена: более поздние строки ждут её судьбы, а на экране
            // честно показывается последнее подтверждённое сервером состояние.
            _failedOperationId = head.Id;
            HasFailedOperation = true;
            HasPendingOperation = true;
            PendingStatusText = OutboxText.Status(head.Status);
            ErrorText = OutboxText.DescribeFailure(head);
            _queuedFavorite = null;
            IsFavorite = _confirmedFavorite;
            return;
        }

        _failedOperationId = null;
        HasFailedOperation = false;
        HasPendingOperation = true;
        PendingStatusText = OutboxText.Status(
            current.Any(operation => operation.Status == OutboxOperationStatus.InFlight)
                ? OutboxOperationStatus.InFlight
                : OutboxOperationStatus.Pending);
        ErrorText = null;

        // Показывается последнее нажатие: при слиянии это та же строка, при строке в полёте —
        // новая после неё. Голова задаёт только статус (ожидает/отправляется/отклонено).
        if (TryReadDesired(current[^1], out var desired))
        {
            _queuedFavorite = desired;
            IsFavorite = desired;
        }
    }

    /// <summary>
    /// Снимает наложение очереди и возвращает подтверждённое состояние.
    /// </summary>
    private void ClearOperationState()
    {
        _failedOperationId = null;
        _queuedFavorite = null;
        HasFailedOperation = false;
        HasPendingOperation = false;
        PendingStatusText = string.Empty;
        ErrorText = null;
        IsFavorite = _confirmedFavorite;
    }

    /// <summary>
    /// Применяет подтверждённый эффект завершённой операции до тихого перечитывания.
    /// </summary>
    /// <param name="operation">Снимок завершённой операции.</param>
    private void ApplyCompleted(OutboxOperation operation)
    {
        if (!TryReadDesired(operation, out var favorite))
        {
            return;
        }

        _confirmedFavorite = favorite;
        _confirmedVersion++;
        _queuedFavorite = null;
        _failedOperationId = null;
        HasFailedOperation = false;
        HasPendingOperation = false;
        PendingStatusText = string.Empty;
        ErrorText = null;
        IsFavorite = favorite;
    }

    /// <summary>
    /// Тихо перечитывает избранное и заново накладывает очередь.
    /// </summary>
    /// <remarks>
    /// Одновременно идёт не более одного перечитывания: второй вызов при уже идущем запросе
    /// ничего не запускает — идущий прочитает актуальное состояние. Ошибка чтения не
    /// откатывает уже применённый подтверждённый эффект и не показывает причину.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task ReloadFavoritesSilentlyAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref _reloadInProgress, 1, 0) != 0)
        {
            return;
        }

        try
        {
            var version = _confirmedVersion;

            try
            {
                var favorites = await ReadFavoritesAsync(cancellationToken);

                if (version == _confirmedVersion)
                {
                    SetOfflineSavedAt(favorites.FromCache ? favorites.SavedAt : null);
                    UpdateConfirmedFavorite(
                        favorites.Value.Items.Any(item => item.BarberProfileId == _barberProfileId));
                }
            }
            catch (Exception exception)
            {
                var kind = ApiFailureClassifier.Classify(exception, cancellationToken);

                if (kind == ApiFailureKind.None)
                {
                    return;
                }

                if (exception is BarberSearchApiException { StatusCode: HttpStatusCode.Unauthorized })
                {
                    await EndSessionAsync();

                    return;
                }

                // Тихий повтор не показывает причину: подтверждённый эффект важнее.
            }

            await RefreshOutboxStateAsync(null, cancellationToken);
        }
        finally
        {
            Volatile.Write(ref _reloadInProgress, 0);
        }
    }

    /// <summary>
    /// Накладывает очередь после чтения избранного при открытии карточки.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task ApplyOutboxAfterReadAsync(CancellationToken cancellationToken)
    {
        if (_outbox is null)
        {
            return;
        }

        var operations = await ReadOperationsAsync(cancellationToken);

        ApplyOperations(operations);

        if (operations.Count > 0)
        {
            // Карточку открыли, а неотправленная операция есть: просим движок проверить её
            // (пауза backoff уважается, принудительного прогона здесь нет).
            _outboxSync?.RequestSync(OutboxSyncTrigger.ScreenTimer);
        }
    }

    /// <summary>
    /// Событие относится к избранному этого мастера.
    /// </summary>
    /// <param name="operation">Операция из очереди.</param>
    /// <returns><c>true</c>, если это <c>FavoriteSet</c> текущего мастера.</returns>
    private bool IsOwnOperation(OutboxOperation operation) =>
        operation.Kind == OutboxOperationKind.FavoriteSet
        && string.Equals(
            operation.EntityKey,
            OutboxEntityKeys.Barber(_barberProfileId),
            StringComparison.Ordinal);

    /// <summary>
    /// Читает желаемое состояние из payload операции.
    /// </summary>
    /// <param name="operation">Операция избранного.</param>
    /// <param name="isFavorite">Желаемое состояние.</param>
    /// <returns><c>true</c>, если payload прочитан.</returns>
    private static bool TryReadDesired(OutboxOperation operation, out bool isFavorite)
    {
        try
        {
            var payload = JsonSerializer.Deserialize<FavoriteSetPayload>(
                operation.PayloadJson,
                ApiJson.Options);

            if (payload is not null)
            {
                isFavorite = payload.IsFavorite;
                return true;
            }
        }
        catch (JsonException)
        {
            // Повреждённый payload не должен ронять карточку: остаётся подтверждённое состояние.
        }

        isFavorite = false;
        return false;
    }

    /// <summary>
    /// Запоминает подтверждённое сервером состояние и версию для отсечения устаревших чтений.
    /// </summary>
    /// <param name="value">Подтверждённый признак «в избранном».</param>
    private void UpdateConfirmedFavorite(bool value)
    {
        _confirmedFavorite = value;
        _confirmedVersion++;
        IsFavorite = value;
    }

    /// <summary>
    /// Возвращает сердечко к последнему поставленному или подтверждённому состоянию.
    /// </summary>
    private void RestoreQueuedOrConfirmed() => IsFavorite = _queuedFavorite ?? _confirmedFavorite;

    /// <summary>
    /// Сбрасывает состояние после завершения сессии.
    /// </summary>
    /// <remarks>
    /// Кнопка скрывается, а не показывает «войдите»: вход в приложении живёт на вкладке
    /// «Профиль», и карточка не место для второй формы. Причина сбоя тоже гаснет — иначе
    /// она пережила бы аккаунт.
    /// </remarks>
    public void ApplySignedOutState()
    {
        _userId = Guid.Empty;
        _confirmedFavorite = false;
        _queuedFavorite = null;
        _failedOperationId = null;
        _confirmedVersion++;
        _tapGeneration++;

        SetOfflineSavedAt(null);
        IsAuthenticated = false;
        IsFavorite = false;
        IsBusy = false;
        IsAvailable = false;
        ErrorText = null;
        HasPendingOperation = false;
        PendingStatusText = string.Empty;
        HasFailedOperation = false;
    }

    /// <summary>
    /// Возвращает поля в исходное состояние перед новым чтением.
    /// </summary>
    private void Reset()
    {
        _userId = Guid.Empty;
        _confirmedFavorite = false;
        _queuedFavorite = null;
        _failedOperationId = null;
        _confirmedVersion++;
        _tapGeneration++;

        SetOfflineSavedAt(null);
        IsAuthenticated = false;
        IsFavorite = false;
        IsBusy = false;
        IsAvailable = false;
        ErrorText = null;
        HasPendingOperation = false;
        PendingStatusText = string.Empty;
        HasFailedOperation = false;
    }

    /// <summary>
    /// Запоминает происхождение показанного списка и сообщает карточке о смене пометки.
    /// </summary>
    /// <param name="savedAt">Момент сохранения из кэша либо <c>null</c> для свежего списка.</param>
    private void SetOfflineSavedAt(DateTimeOffset? savedAt)
    {
        if (_offlineSavedAt == savedAt)
        {
            return;
        }

        _offlineSavedAt = savedAt;
        OfflineStateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Читает текущего пользователя через локальный кэш.
    /// </summary>
    /// <remarks>
    /// <c>/me</c> — вспомогательное чтение: по нему кнопка узнаёт <c>userId</c> и свой профиль,
    /// а его сохранённая копия сама по себе пометку о кэше не включает.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Проекция claims текущей сессии.</returns>
    private async Task<MeResponse> ReadMeAsync(CancellationToken cancellationToken)
    {
        if (_offline is null)
        {
            return await _accountApi.GetMeAsync(cancellationToken);
        }

        var result = await _offline.ReadAsync(
            CacheKeys.User(CacheKeys.AuthMe),
            token => _accountApi.GetMeAsync(token),
            CacheDurations.UserData,
            cancellationToken);

        return result.Value;
    }

    /// <summary>
    /// Читает список избранного через локальный кэш.
    /// </summary>
    /// <remarks>
    /// Признак «в избранном» показывается человеку, поэтому сохранённый список возвращается
    /// вместе с моментом сохранения — карточка покажет его в пометке.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Список избранного и его происхождение.</returns>
    private async Task<OfflineResult<MyFavoritesResponse>> ReadFavoritesAsync(
        CancellationToken cancellationToken)
    {
        if (_offline is null)
        {
            var favorites = await _favoritesApi.GetFavoritesAsync(cancellationToken);

            return new OfflineResult<MyFavoritesResponse>(favorites, false, null);
        }

        return await _offline.ReadAsync(
            CacheKeys.User(CacheKeys.Favorites),
            token => _favoritesApi.GetFavoritesAsync(token),
            CacheDurations.UserData,
            cancellationToken);
    }

    /// <summary>
    /// Добавляет мастера; повторное добавление считается успехом.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task AddAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _favoritesApi.AddFavoriteAsync(_userId, _barberProfileId, cancellationToken);
        }
        catch (BarberSearchApiException exception)
            when (exception.StatusCode == HttpStatusCode.Conflict)
        {
            // user.addFavorite.duplicate: мастер уже в избранном — для экрана это успех.
        }
    }

    /// <summary>
    /// Убирает мастера; отсутствие в избранном считается успехом.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task RemoveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _favoritesApi.RemoveFavoriteAsync(_userId, _barberProfileId, cancellationToken);
        }
        catch (BarberSearchApiException exception)
            when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            // user.removeFavorite.notFound: мастера уже нет в избранном — тот же результат.
        }
    }

    /// <summary>
    /// Гасит сессию: пара мертва, кнопка прячется.
    /// </summary>
    private async Task EndSessionAsync()
    {
        ApplySignedOutState();

        await _session.ClearAsync(CancellationToken.None);
    }
}
