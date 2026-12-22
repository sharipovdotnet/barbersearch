using System.Globalization;
using System.Net;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Reviews;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Offline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels;

/// <summary>
/// Экран «Отзыв о визите»: пять звёзд, комментарий и отправка.
/// </summary>
/// <remarks>
/// <para>
/// Отзыв обязателен только в части оценки: без неё запрос не уходит, а кнопка остаётся
/// доступной — ошибка показывается после нажатия, как в вебе. Текст обрезается по краям,
/// пустой уходит как <c>null</c>, длина ограничена 2000 символами и сервером, и счётчиком.
/// </para>
/// <para>
/// Отзыв создаётся скрытым и уходит на модерацию, поэтому экран прямо говорит, что он
/// появится на карточке мастера после проверки. Ошибки разбираются по публичным кодам:
/// порядок — коды, потом <c>409</c>, потом <c>403</c>; веб проверяет <c>409</c> раньше кода
/// <c>bookingNotCompleted</c> и на нём соврал бы.
/// </para>
/// </remarks>
public sealed partial class ReviewBookingViewModel : ObservableObject
{
    private const string BookingNotCompletedCode = "review.create.bookingNotCompleted";
    private const string RatingCode = "review.rating";
    private const string TextTooLongCode = "review.text.tooLong";

    private static string RatingRequiredText => Loc.T("Поставьте оценку от 1 до 5.");
    private static string BookingNotCompletedText => Loc.T("Отзыв можно оставить только после завершённого визита.");
    private static string RatingInvalidText => Loc.T("Оценка должна быть от 1 до 5.");
    private static string TextTooLongText => Loc.T(
        "Слишком длинный текст: максимум {0} символов.",
        BookingText.ReviewTextMaxLength);
    private static string AlreadyReviewedText => Loc.T("По этой записи уже есть отзыв — второй оставить нельзя.");
    private static string ForbiddenText => Loc.T("Оставить отзыв может только клиент этой записи.");
    private static string SubmitFailedText => Loc.T("Не удалось отправить отзыв.");
    private static string NetworkErrorText => Loc.T(
        "Нет связи с сервером. Проверьте подключение и повторите попытку.");
    private static string TooManyRequestsText => Loc.T(
        "Слишком много запросов. Подождите минуту и повторите.");
    private static string SessionExpiredText => Loc.T("Сессия истекла — войдите снова.");

    private readonly IReviewsApi _reviewsApi;
    private readonly IOutbox? _outbox;

    private BookingListItem? _item;

    /// <summary>
    /// Неподтверждённая операция очереди по брони; <c>null</c> — операции по отзыву нет.
    /// </summary>
    private OutboxOperation? _pendingOperation;

    /// <summary>
    /// Создаёт экран отзыва.
    /// </summary>
    /// <param name="reviewsApi">Создание отзыва.</param>
    /// <param name="outbox">
    /// Очередь исходящих операций; <c>null</c> — прежний прямой запрос создания отзыва.
    /// Необязательный параметр стоит последним, чтобы существующие вызовы не менялись.
    /// </param>
    /// <param name="outboxSync">
    /// Движок отправки очереди. Экран отзыва не имеет собственного таймера или обновления,
    /// поэтому сам синхронизацию не запускает; параметр оставлен для единой сигнатуры экранов
    /// с очередью. Необязательный параметр.
    /// </param>
    public ReviewBookingViewModel(
        IReviewsApi reviewsApi,
        IOutbox? outbox = null,
        IOutboxSync? outboxSync = null)
    {
        ArgumentNullException.ThrowIfNull(reviewsApi);

        _reviewsApi = reviewsApi;
        _outbox = outbox;
        _ = outboxSync;
    }

    /// <summary>
    /// Отзыв отправлен: страница отмечает его в строке списка и закрывается.
    /// </summary>
    public event EventHandler? Submitted;

    /// <summary>
    /// Отзыв поставлен в очередь: страница закрывается, не отмечая отзыв подтверждённым.
    /// </summary>
    /// <remarks>
    /// Отдельное событие от <see cref="Submitted"/>: при очереди сервер ещё не ответил, поэтому
    /// <c>ApplyReviewed</c> и баннер об успехе до подтверждения не применяются.
    /// </remarks>
    public event EventHandler? Queued;

    /// <summary>
    /// Имя мастера из карточки: по кому отзыв.
    /// </summary>
    [ObservableProperty]
    private string _barberName = BookingText.BarberFallback;

    /// <summary>
    /// Момент визита: «сб, 15 ноября в 18:30».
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
    private string _text = string.Empty;

    /// <summary>
    /// Идёт отправка: кнопка неактивна, повтор игнорируется.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSubmit))]
    [NotifyPropertyChangedFor(nameof(SubmitText))]
    private bool _isSubmitting;

    /// <summary>
    /// Ошибка отправки; <c>null</c>, когда её нет.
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
    /// Подпись оценки: «4 / 5» либо «не выбрана».
    /// </summary>
    public string RatingText =>
        HasRating
            ? string.Concat(Rating.ToString(CultureInfo.InvariantCulture), " / 5")
            : Loc.T("не выбрана");

    /// <summary>
    /// Счётчик комментария: «0 / 2000».
    /// </summary>
    public string TextCounterText => string.Concat(
        Text.Length.ToString(CultureInfo.InvariantCulture),
        " / ",
        MaxTextLength.ToString(CultureInfo.InvariantCulture));

    /// <summary>
    /// Можно ли нажать «Отправить отзыв»: кнопка остаётся доступной и без оценки, но не пока
    /// по этой брони есть операция очереди.
    /// </summary>
    public bool CanSubmit => !IsSubmitting && !HasPendingOperation;

    /// <summary>
    /// По брони есть операция очереди в любом состоянии, включая отклонённую.
    /// </summary>
    public bool HasPendingOperation => _pendingOperation is not null;

    /// <summary>
    /// Подпись состояния операции очереди: «Ожидает отправки», «Отправляется…» или «Не отправлено».
    /// </summary>
    public string PendingStatusText =>
        _pendingOperation is { } operation ? OutboxText.Status(operation.Status) : string.Empty;

    /// <summary>
    /// Причина отклонения операции очереди; <c>null</c>, пока операции нет или она не отклонена.
    /// </summary>
    public string? PendingFailureText =>
        _pendingOperation is { Status: OutboxOperationStatus.Failed } operation
            ? OutboxText.DescribeFailure(operation)
            : null;

    /// <summary>
    /// Операция очереди отклонена: показываются причина, «Повторить» и «Удалить».
    /// </summary>
    public bool HasPendingFailure => PendingFailureText is not null;

    /// <summary>
    /// Идентификатор операции очереди для ручного повтора или удаления.
    /// </summary>
    public Guid? PendingOperationId => _pendingOperation?.Id;

    /// <summary>
    /// Вид операции очереди.
    /// </summary>
    public OutboxOperationKind? PendingOperationKind => _pendingOperation?.Kind;

    /// <summary>
    /// Надпись на кнопке: во время запроса — «Отправляем…».
    /// </summary>
    public string SubmitText => IsSubmitting ? Loc.T("Отправляем…") : Loc.T("Отправить отзыв");

    /// <summary>
    /// Есть ли ошибка, которую надо показать.
    /// </summary>
    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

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
    /// Заполняет экран данными визита.
    /// </summary>
    /// <param name="item">Строка списка, по которой оставляют отзыв.</param>
    public void Initialize(BookingListItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        _item = item;
        BarberName = item.BarberName;
        MomentText = item.MomentText;
    }

    /// <summary>
    /// Ставит оценку; повторное нажатие на ту же звезду снимает её.
    /// </summary>
    /// <param name="value">Оценка от 1 до 5.</param>
    [RelayCommand]
    private void SelectRating(int value)
    {
        if (value is < 1 or > 5)
        {
            return;
        }

        Rating = Rating == value ? 0 : value;

        if (Rating > 0)
        {
            ErrorMessage = null;
        }
    }

    /// <summary>
    /// Отправляет отзыв.
    /// </summary>
    /// <remarks>
    /// Без оценки запрос не уходит: проверка на клиенте экономит лимит запросов, а сервер
    /// всё равно ответил бы <c>review.rating</c>. Текст обрезается по краям, пустой уходит
    /// как <c>null</c>.
    /// </remarks>
    [RelayCommand]
    private async Task SubmitAsync()
    {
        if (IsSubmitting || HasPendingOperation || _item is null)
        {
            return;
        }

        if (Rating is < 1 or > 5)
        {
            ErrorMessage = RatingRequiredText;

            return;
        }

        var text = Text.Trim();

        if (text.Length > MaxTextLength)
        {
            ErrorMessage = TextTooLongText;

            return;
        }

        IsSubmitting = true;
        ErrorMessage = null;

        try
        {
            if (_outbox is not null)
            {
                await SubmitQueuedAsync(text);
            }
            else
            {
                await _reviewsApi.CreateReviewAsync(_item.Id, Rating, text.Length == 0 ? null : text);

                Submitted?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (BarberSearchApiException exception)
        {
            ErrorMessage = DescribeReviewFailure(exception);
        }
        catch (HttpRequestException)
        {
            ErrorMessage = NetworkErrorText;
        }
        catch (OperationCanceledException)
        {
            // Таймаут транспорта приходит отменой: для человека это отсутствие связи.
            ErrorMessage = NetworkErrorText;
        }
        finally
        {
            IsSubmitting = false;
        }
    }

    /// <summary>
    /// Ставит создание отзыва в очередь и закрывает экран событием <see cref="Queued"/>.
    /// </summary>
    /// <remarks>
    /// Сервер ещё не ответил, поэтому <see cref="Submitted"/> не поднимается, а
    /// <see cref="BookingListItem.ApplyReviewed"/> до подтверждения не вызывается. Без сессии
    /// показывается прежний текст истёкшей сессии, сбой хранилища — прежний текст ошибки
    /// отправки; форма при этом не очищается.
    /// </remarks>
    private async Task SubmitQueuedAsync(string text)
    {
        var result = await _outbox!.EnqueueAsync(
            OutboxOperations.CreateReview(_item!.Id, Rating, text.Length == 0 ? null : text));

        switch (result.Outcome)
        {
            case OutboxOperationOutcome.Enqueued:
                ApplyPendingOperation(result.Operation);
                Queued?.Invoke(this, EventArgs.Empty);
                break;

            case OutboxOperationOutcome.NoSession:
                ErrorMessage = SessionExpiredText;
                break;

            default:
                ErrorMessage = SubmitFailedText;
                break;
        }
    }

    /// <summary>
    /// Перечитывает состояние операции очереди по этой брони.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task RefreshPendingAsync(CancellationToken cancellationToken = default)
    {
        if (_outbox is null || _item is null)
        {
            return;
        }

        IReadOnlyList<OutboxOperation> operations;

        try
        {
            operations = await _outbox.GetOperationsAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception)
        {
            return;
        }

        var key = OutboxEntityKeys.Booking(_item.Id);
        OutboxOperation? pending = null;

        foreach (var operation in operations)
        {
            if (operation.Kind == OutboxOperationKind.ReviewCreate
                && string.Equals(operation.EntityKey, key, StringComparison.Ordinal))
            {
                pending = operation;
                break;
            }
        }

        ApplyPendingOperation(pending);
    }

    /// <summary>
    /// Реагирует на событие очереди для отзыва по этой брони.
    /// </summary>
    /// <remarks>
    /// Своего серверного чтения у экрана отзыва нет (эндпоинта «бронь по id» не существует),
    /// поэтому пересчитывается только pending-наложение. Подтверждение и перечитывание
    /// списка выполняет экран «Записи».
    /// </remarks>
    /// <param name="args">Событие очереди.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task OnOutboxChangedAsync(
        OutboxChangedEventArgs args,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);

        if (_outbox is null || _item is null)
        {
            return;
        }

        if (args.Operation.Kind != OutboxOperationKind.ReviewCreate)
        {
            return;
        }

        if (!string.Equals(
            args.Operation.EntityKey,
            OutboxEntityKeys.Booking(_item.Id),
            StringComparison.Ordinal))
        {
            return;
        }

        await RefreshPendingAsync(cancellationToken);
    }

    /// <summary>
    /// Повторяет отклонённую операцию очереди по этой брони.
    /// </summary>
    public async Task RetryPendingAsync()
    {
        if (_outbox is null || _pendingOperation is not { } operation)
        {
            return;
        }

        await _outbox.RetryAsync(operation.Id);
        await RefreshPendingAsync();
    }

    /// <summary>
    /// Удаляет неотправленную операцию очереди по этой брони.
    /// </summary>
    public async Task DeletePendingAsync()
    {
        if (_outbox is null || _pendingOperation is not { } operation)
        {
            return;
        }

        await _outbox.DeleteAsync(operation.Id);
        await RefreshPendingAsync();
    }

    /// <summary>
    /// Показывает неподтверждённую операцию очереди либо снимает её.
    /// </summary>
    private void ApplyPendingOperation(OutboxOperation? operation)
    {
        if (_pendingOperation == operation)
        {
            return;
        }

        _pendingOperation = operation;

        OnPropertyChanged(nameof(HasPendingOperation));
        OnPropertyChanged(nameof(PendingStatusText));
        OnPropertyChanged(nameof(PendingFailureText));
        OnPropertyChanged(nameof(HasPendingFailure));
        OnPropertyChanged(nameof(PendingOperationId));
        OnPropertyChanged(nameof(PendingOperationKind));
        OnPropertyChanged(nameof(CanSubmit));
    }

    /// <summary>
    /// Переводит ошибку отзыва в текст.
    /// </summary>
    /// <remarks>
    /// Порядок ветвлений: сначала публичные коды, потом <c>409</c>, потом <c>403</c>. Так
    /// <c>bookingNotCompleted</c> не подменяется общим «отзыв уже есть», а повтор на
    /// уникальном индексе всё равно получает понятное объяснение.
    /// </remarks>
    private static string DescribeReviewFailure(BarberSearchApiException exception)
    {
        if (HasCode(exception, BookingNotCompletedCode))
        {
            return BookingNotCompletedText;
        }

        if (HasCode(exception, RatingCode))
        {
            return RatingInvalidText;
        }

        if (HasCode(exception, TextTooLongCode))
        {
            return TextTooLongText;
        }

        if (exception.StatusCode == HttpStatusCode.Conflict)
        {
            return AlreadyReviewedText;
        }

        if (exception.StatusCode == HttpStatusCode.Forbidden)
        {
            return ForbiddenText;
        }

        return exception.StatusCode switch
        {
            HttpStatusCode.TooManyRequests => TooManyRequestsText,
            HttpStatusCode.Unauthorized => SessionExpiredText,
            _ => SubmitFailedText,
        };
    }

    /// <summary>
    /// Проверяет наличие публичного кода ошибки.
    /// </summary>
    private static bool HasCode(BarberSearchApiException exception, string code) =>
        exception.ErrorCodes.Contains(code, StringComparer.Ordinal);
}
