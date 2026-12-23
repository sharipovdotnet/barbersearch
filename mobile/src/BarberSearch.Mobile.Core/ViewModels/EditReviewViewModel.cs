using System.Globalization;
using System.Net;
using System.Text.Json;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.Reviews.UpdateReview;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Reviews;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Offline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels;

/// <summary>
/// Экран «Изменить отзыв»: оценка, комментарий и сохранение.
/// </summary>
/// <remarks>
/// <para>
/// Строка списка приходит объектом маршрута: эндпоинта «получить отзыв по id» нет, а всё
/// нужное для формы — оценка, текст, статус — уже есть в списке. Поэтому экран ничего не
/// читает, только пишет.
/// </para>
/// <para>
/// Статус публикации экран не вычисляет: правка только оценки оставляет отзыв
/// опубликованным, правка текста возвращает его на проверку, но правило живёт на сервере.
/// Клиент показывает статус из ответа <c>PUT</c>.
/// </para>
/// </remarks>
public sealed partial class EditReviewViewModel : ObservableObject
{
    private static string RatingInvalidText => Loc.T("Оценка должна быть от 1 до 5.");
    private static string TextTooLongText => Loc.T(
        "Слишком длинный текст: максимум {0} символов.",
        BookingText.ReviewTextMaxLength);
    private static string ConflictText => Loc.T("Отзыв изменился в другой вкладке — обновите список.");
    private static string NotFoundText => Loc.T("Отзыв больше не существует.");
    private static string ForbiddenText => Loc.T("Править отзыв может только его автор.");
    private static string SaveFailedText => Loc.T("Не удалось сохранить отзыв.");
    private static string NetworkText => Loc.T("Нет связи с сервером. Проверьте подключение и повторите попытку.");
    private static string TooManyRequestsText => Loc.T("Слишком много запросов. Подождите минуту и повторите.");
    private static string ConflictUnavailableText => Loc.T("Изменение не отправлено из-за конфликта.");
    private static string ConflictSaveFailedText => Loc.T("Изменение не отправлено. Повторите попытку.");

    private static string HintsPublishedChangedText => Loc.T(
        "Изменение текста вернёт отзыв на проверку: до одобрения он не покажется на карточке мастера.");
    private static string HintsPublishedUnchangedText => Loc.T(
        "Оценку можно изменить сразу: повторная проверка нужна только для текста.");
    private static string HintsModerationText => Loc.T(
        "Отзыв на проверке: изменения появятся на карточке после одобрения.");

    private const string RatingCode = "review.update.rating";
    private const string TextTooLongCode = "review.update.text.tooLong";
    private const string ForbiddenCode = "auth.forbidden";

    private readonly IReviewsApi _reviewsApi;
    private readonly TokenSession _session;
    private readonly IOutbox? _outbox;
    private readonly IOutboxConflictResolver? _resolver;

    private MyReviewListItem? _item;
    private Guid _reviewId;
    private Guid? _conflictOperationId;
    private DateTimeOffset? _expectedUpdatedAt;
    private bool _isPublished;
    private string _originalText = string.Empty;

    /// <summary>
    /// Создаёт экран правки отзыва.
    /// </summary>
    /// <param name="reviewsApi">Правка отзыва.</param>
    /// <param name="session">Сессия — источник правды о входе.</param>
    /// <param name="outbox">
    /// Очередь исходящих операций; <c>null</c> — прежний прямой путь в API. Параметр
    /// необязательный и стоит в конце, чтобы существующие позиционные вызовы не менялись.
    /// </param>
    /// <param name="outboxSync">
    /// Движок отправки очереди; экран правки только ставит операцию, а синхронизацию просит
    /// сама очередь. Параметр необязательный.
    /// </param>
    /// <param name="resolver">
    /// Резолвер конфликтов: в режиме «Изменить» из конфликта сохранение идёт через него, а не
    /// через обычную постановку. Параметр необязательный и стоит последним, чтобы старые
    /// конструкторы и тесты не менялись.
    /// </param>
    public EditReviewViewModel(
        IReviewsApi reviewsApi,
        TokenSession session,
        IOutbox? outbox = null,
        IOutboxSync? outboxSync = null,
        IOutboxConflictResolver? resolver = null)
    {
        ArgumentNullException.ThrowIfNull(reviewsApi);
        ArgumentNullException.ThrowIfNull(session);

        _reviewsApi = reviewsApi;
        _session = session;
        _outbox = outbox;
        _resolver = resolver;
    }

    /// <summary>
    /// Отзыв сохранён: страница применяет ответ к строке владельца и закрывается.
    /// </summary>
    public event EventHandler<UpdateReviewResponse>? Saved;

    /// <summary>
    /// Правка поставлена в очередь: страница закрывается, ответа сервера ещё нет.
    /// </summary>
    /// <remarks>
    /// В этом пути <see cref="Saved"/> не поднимается: статус публикации и подтверждённые
    /// значения появятся только после ответа сервера и перечитывания списка.
    /// </remarks>
    public event EventHandler? Queued;

    /// <summary>
    /// Имя мастера: по кому отзыв.
    /// </summary>
    [ObservableProperty]
    private string _barberName = BookingText.BarberFallback;

    /// <summary>
    /// Момент визита: «15 ноября 2026 в 18:30».
    /// </summary>
    [ObservableProperty]
    private string _momentText = string.Empty;

    /// <summary>
    /// Оценка от 1 до 5; ноль — не выбрана.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRating))]
    [NotifyPropertyChangedFor(nameof(Star1Selected))]
    [NotifyPropertyChangedFor(nameof(Star2Selected))]
    [NotifyPropertyChangedFor(nameof(Star3Selected))]
    [NotifyPropertyChangedFor(nameof(Star4Selected))]
    [NotifyPropertyChangedFor(nameof(Star5Selected))]
    [NotifyPropertyChangedFor(nameof(RatingText))]
    private int _rating;

    /// <summary>
    /// Комментарий к отзыву.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TextCounterText))]
    [NotifyPropertyChangedFor(nameof(StatusHint))]
    private string _text = string.Empty;

    /// <summary>
    /// Идёт сохранение: повторное нажатие игнорируется.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSave))]
    [NotifyPropertyChangedFor(nameof(SaveButtonText))]
    private bool _isSaving;

    /// <summary>
    /// Ошибка сохранения; <c>null</c>, когда её нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    /// <summary>
    /// Максимальная длина комментария.
    /// </summary>
    public int MaxTextLength { get; } = BookingText.ReviewTextMaxLength;

    /// <summary>
    /// Есть ли выбранная оценка.
    /// </summary>
    public bool HasRating => Rating > 0;

    /// <summary>
    /// Можно ли нажать «Сохранить».
    /// </summary>
    public bool CanSave => !IsSaving;

    /// <summary>
    /// Надпись на кнопке сохранения.
    /// </summary>
    public string SaveButtonText => IsSaving ? Loc.T("Сохраняем…") : Loc.T("Сохранить");

    /// <summary>
    /// Счётчик комментария: «0 / 2000».
    /// </summary>
    public string TextCounterText => string.Concat(
        Text.Length.ToString(CultureInfo.InvariantCulture),
        " / ",
        MaxTextLength.ToString(CultureInfo.InvariantCulture));

    /// <summary>
    /// Подпись оценки: «4 / 5».
    /// </summary>
    public string RatingText => string.Concat(
        Rating.ToString(CultureInfo.InvariantCulture),
        " / 5");

    /// <summary>
    /// Есть ли ошибка, которую надо показать.
    /// </summary>
    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    /// <summary>
    /// Подсказка по статусу: что произойдёт с отзывом после сохранения.
    /// </summary>
    /// <remarks>
    /// Показывается ровно одна подсказка: для отзыва на проверке — что изменения появятся
    /// после одобрения, для опубликованного — меняется ли текст. Правка одной оценки
    /// проверку не запускает.
    /// </remarks>
    public string StatusHint => !_isPublished
        ? HintsModerationText
        : IsTextChanged
            ? HintsPublishedChangedText
            : HintsPublishedUnchangedText;

    /// <summary>
    /// Первая звезда закрашена.
    /// </summary>
    public bool Star1Selected => Rating >= 1;

    /// <summary>
    /// Вторая звезда закрашена.
    /// </summary>
    public bool Star2Selected => Rating >= 2;

    /// <summary>
    /// Третья звезда закрашена.
    /// </summary>
    public bool Star3Selected => Rating >= 3;

    /// <summary>
    /// Четвёртая звезда закрашена.
    /// </summary>
    public bool Star4Selected => Rating >= 4;

    /// <summary>
    /// Пятая звезда закрашена.
    /// </summary>
    public bool Star5Selected => Rating >= 5;

    /// <summary>
    /// Последний отправленный текст; <c>null</c> — без комментария.
    /// </summary>
    public string? NormalizedText { get; private set; }

    /// <summary>
    /// Изменён ли текст относительно исходного.
    /// </summary>
    private bool IsTextChanged => Text.Trim() != _originalText.Trim();

    /// <summary>
    /// Заполняет экран данными строки списка.
    /// </summary>
    /// <param name="item">Строка «Моих отзывов».</param>
    public void Initialize(MyReviewListItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        _item = item;
        _reviewId = item.Id;
        _conflictOperationId = null;
        _expectedUpdatedAt = NormalizeVersion(item.UpdatedAt);
        _isPublished = item.IsPublished;
        _originalText = item.Text ?? string.Empty;

        BarberName = item.BarberName;
        MomentText = ReviewText.VisitMoment(item.VisitStartAt, item.TimeZone);
        Rating = item.Rating;
        Text = _originalText;

        OnPropertyChanged(nameof(StatusHint));
    }

    /// <summary>
    /// Заполняет экран из конфликтной операции очереди — режим «Изменить» из конфликта.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Берётся только операция <c>ReviewUpdate</c> в статусе <c>Conflict</c>: для удаления и
    /// уже решённых операций форма «Изменить» не предусмотрена. Оценка и текст приходят из
    /// payload пользователя, подписи мастера и визита — из серверного снимка <c>current</c>,
    /// если он есть. Без подходящей операции экран показывает понятную ошибку и возвращает
    /// <c>false</c>.
    /// </para>
    /// <para>
    /// Чтение очереди best-effort: сбой хранилища не бросает наружу, а показывается ошибкой.
    /// </para>
    /// </remarks>
    /// <param name="operationId">Идентификатор конфликтной операции.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns><c>true</c>, если форма заполнена и готова к сохранению через резолвер.</returns>
    public async Task<bool> InitializeConflictAsync(
        Guid operationId,
        CancellationToken cancellationToken = default)
    {
        if (_outbox is null)
        {
            ErrorMessage = ConflictUnavailableText;

            return false;
        }

        IReadOnlyList<OutboxOperation> operations;

        try
        {
            operations = await _outbox.GetOperationsAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception)
        {
            ErrorMessage = ConflictSaveFailedText;

            return false;
        }

        var operation = operations.FirstOrDefault(candidate => candidate.Id == operationId);

        if (operation is null
            || operation.Status != OutboxOperationStatus.Conflict
            || operation.Kind != OutboxOperationKind.ReviewUpdate)
        {
            ErrorMessage = ConflictUnavailableText;

            return false;
        }

        var payload = TryDeserialize<ReviewUpdatePayload>(operation.PayloadJson);

        if (payload is null || payload.ReviewId == Guid.Empty)
        {
            ErrorMessage = ConflictUnavailableText;

            return false;
        }

        _item = null;
        _reviewId = payload.ReviewId;
        _conflictOperationId = operation.Id;
        _expectedUpdatedAt = NormalizeVersion(operation.Conflict?.CurrentUpdatedAt)
            ?? NormalizeVersion(payload.ExpectedUpdatedAt);
        _originalText = payload.Text ?? string.Empty;
        _isPublished = false;

        var server = TryDeserialize<MyReviewResponse>(operation.Conflict?.CurrentJson);

        if (server is not null)
        {
            _isPublished = server.IsPublished;
            BarberName = server.Barber.DisplayName;
            MomentText = ReviewText.VisitMoment(
                server.Visit.StartAt,
                SalonClock.TryResolve(server.Visit.TimeZoneId));
        }
        else
        {
            BarberName = BookingText.BarberFallback;
            MomentText = string.Empty;
        }

        Rating = payload.Rating;
        Text = _originalText;
        ErrorMessage = null;

        OnPropertyChanged(nameof(StatusHint));

        return true;
    }

    /// <summary>
    /// Ставит оценку.
    /// </summary>
    /// <param name="value">Оценка от 1 до 5.</param>
    [RelayCommand]
    private void SelectRating(int value)
    {
        if (value is < 1 or > 5)
        {
            return;
        }

        Rating = value;
        ErrorMessage = null;
    }

    /// <summary>
    /// Сохраняет правку.
    /// </summary>
    /// <remarks>
    /// Текст обрезается по краям, пустой уходит как <c>null</c>. Ошибки разбираются в порядке
    /// веба: <c>409</c>/<c>concurrencyConflict</c>, <c>404</c>, <c>403</c>, затем коды оценки
    /// и длины текста.
    /// </remarks>
    [RelayCommand]
    private async Task SaveAsync()
    {
        if (IsSaving || (_item is null && _conflictOperationId is null))
        {
            return;
        }

        if (Rating is < 1 or > 5)
        {
            ErrorMessage = RatingInvalidText;

            return;
        }

        var text = Text.Trim();

        if (text.Length > MaxTextLength)
        {
            ErrorMessage = TextTooLongText;

            return;
        }

        var normalizedText = text.Length == 0 ? null : text;

        IsSaving = true;
        ErrorMessage = null;

        try
        {
            if (_conflictOperationId is { } conflictOperationId)
            {
                await SaveConflictAsync(conflictOperationId, normalizedText);

                return;
            }

            if (_outbox is not null)
            {
                await SaveToOutboxAsync(_reviewId, normalizedText);

                return;
            }

            var response = await _reviewsApi.UpdateReviewAsync(
                _reviewId,
                Rating,
                normalizedText,
                expectedUpdatedAt: _expectedUpdatedAt);

            NormalizedText = normalizedText;
            _expectedUpdatedAt = NormalizeVersion(response.UpdatedAt);
            Saved?.Invoke(this, response);
        }
        catch (BarberSearchApiException exception) when (exception.StatusCode == HttpStatusCode.Unauthorized)
        {
            await EndSessionAsync();
        }
        catch (BarberSearchApiException exception)
        {
            ErrorMessage = DescribeFailure(exception);
        }
        catch (HttpRequestException)
        {
            ErrorMessage = NetworkText;
        }
        catch (OperationCanceledException)
        {
            // Таймаут транспорта приходит отменой: для человека это отсутствие связи.
            ErrorMessage = NetworkText;
        }
        finally
        {
            IsSaving = false;
        }
    }

    /// <summary>
    /// Ставит правку в очередь и сообщает странице, что экран можно закрыть.
    /// </summary>
    /// <param name="reviewId">Идентификатор отзыва.</param>
    /// <param name="text">Текст для отправки; <c>null</c> — без комментария.</param>
    private async Task SaveToOutboxAsync(Guid reviewId, string? text)
    {
        var result = await _outbox!.EnqueueAsync(
            OutboxOperations.UpdateReview(reviewId, Rating, text, _expectedUpdatedAt));

        switch (result.Outcome)
        {
            case OutboxOperationOutcome.Enqueued:
                NormalizedText = text;
                Queued?.Invoke(this, EventArgs.Empty);

                break;
            case OutboxOperationOutcome.NoSession:
                await EndSessionAsync();
                break;
            default:
                ErrorMessage = SaveFailedText;

                break;
        }
    }

    /// <summary>
    /// Сохраняет правку конфликтной операции через резолвер: payload собирается заново,
    /// а ожидаемую версию принудительно подставляет резолвер из серверного снимка.
    /// </summary>
    /// <remarks>
    /// Обычная постановка в очередь здесь не используется: строка уже лежит в <c>Conflict</c>,
    /// и повторное действие не должно создавать вторую операцию. Ошибка резолвера или
    /// хранилища показывается на форме и не роняет экран.
    /// </remarks>
    /// <param name="operationId">Идентификатор конфликтной операции.</param>
    /// <param name="text">Текст для отправки; <c>null</c> — без комментария.</param>
    private async Task SaveConflictAsync(Guid operationId, string? text)
    {
        if (_resolver is null)
        {
            ErrorMessage = ConflictSaveFailedText;

            return;
        }

        var payload = OutboxOperations.UpdateReview(
            _reviewId,
            Rating,
            text,
            _expectedUpdatedAt);

        bool resolved;

        try
        {
            resolved = await _resolver.EditAndRetryAsync(operationId, payload.PayloadJson);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            ErrorMessage = ConflictSaveFailedText;

            return;
        }

        if (!resolved)
        {
            ErrorMessage = ConflictSaveFailedText;

            return;
        }

        NormalizedText = text;
        Queued?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Принимает событие очереди: экран правки не показывает pending-состояние.
    /// </summary>
    /// <remarks>
    /// Отложенная строка и статусы живут в списке «Мои отзывы»; правка закрывается сразу
    /// после постановки, а её результат владелец пересчитывает при возврате.
    /// </remarks>
    /// <param name="e">Что изменилось в очереди.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Завершённая задача.</returns>
    public Task OnOutboxChangedAsync(
        OutboxChangedEventArgs e,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(e);

        if (_outbox is null || _item is null)
        {
            return Task.CompletedTask;
        }

        if (e.Operation.Kind is not (OutboxOperationKind.ReviewUpdate or OutboxOperationKind.ReviewDelete))
        {
            return Task.CompletedTask;
        }

        if (!string.Equals(
            e.Operation.EntityKey,
            OutboxEntityKeys.Review(_item.Id),
            StringComparison.Ordinal))
        {
            return Task.CompletedTask;
        }

        // Собственная операция этого экрана: pending-состояние и тихое перечитывание
        // ведёт список «Мои отзывы», а форма закрывается сразу после постановки в очередь.
        return Task.CompletedTask;
    }

    /// <summary>
    /// Переводит отказ правки в текст по статусу и публичным кодам.
    /// </summary>
    private static string DescribeFailure(BarberSearchApiException exception)
    {
        if (exception.StatusCode == HttpStatusCode.Conflict
            || HasCode(exception, ApiErrorCodes.Review.UpdateConcurrencyConflict))
        {
            return ConflictText;
        }

        if (exception.StatusCode == HttpStatusCode.NotFound
            || HasCode(exception, ApiErrorCodes.Review.NotFound))
        {
            return NotFoundText;
        }

        if (exception.StatusCode == HttpStatusCode.Forbidden
            || HasCode(exception, ForbiddenCode))
        {
            return ForbiddenText;
        }

        if (HasCode(exception, RatingCode))
        {
            return RatingInvalidText;
        }

        if (HasCode(exception, TextTooLongCode))
        {
            return TextTooLongText;
        }

        return exception.StatusCode switch
        {
            HttpStatusCode.TooManyRequests => TooManyRequestsText,
            _ => SaveFailedText,
        };
    }

    /// <summary>
    /// Проверяет наличие публичного кода ошибки.
    /// </summary>
    private static bool HasCode(BarberSearchApiException exception, string code) =>
        exception.ErrorCodes.Contains(code, StringComparer.Ordinal);

    /// <summary>
    /// Приводит версию к значению для payload: <c>default</c> — отсутствие версии.
    /// </summary>
    /// <remarks>
    /// Старый снимок без версии не должен отправлять <c>0001-01-01</c> как реальное ожидаемое
    /// время: для сервера это было бы заведомо чужим состоянием.
    /// </remarks>
    /// <param name="value">Версия из ответа, снимка или конфликта.</param>
    /// <returns>Версия либо <c>null</c> для прежнего безусловного поведения.</returns>
    private static DateTimeOffset? NormalizeVersion(DateTimeOffset? value) =>
        value is { } version && version != default ? version : null;

    /// <summary>
    /// Разбирает JSON настроек API; битый JSON — отсутствие значения, а не исключение.
    /// </summary>
    /// <typeparam name="T">Тип записи.</typeparam>
    /// <param name="json">JSON либо <c>null</c>.</param>
    /// <returns>Значение либо <c>null</c>.</returns>
    private static T? TryDeserialize<T>(string? json)
        where T : class
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(json, ApiJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Гасит сессию: пара мертва, страница вернёт на вкладку «Профиль».
    /// </summary>
    private async Task EndSessionAsync()
    {
        await _session.ClearAsync(CancellationToken.None);
    }
}
