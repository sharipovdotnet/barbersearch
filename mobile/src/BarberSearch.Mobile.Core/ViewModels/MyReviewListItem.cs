using BarberSearch.Contracts.Reviews.GetMyReviews;
using BarberSearch.Contracts.Reviews.UpdateReview;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Offline;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BarberSearch.Mobile.Core.ViewModels;

/// <summary>
/// Строка списка «Мои отзывы»: ответ API, разложенный по текстам карточки.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="MyReviewResponse"/> несёт всё для строки — оценку, текст, статус, мастера и
/// визит, поэтому список не догружает ни карточку мастера, ни бронь. Пояс салона
/// разрешается один раз в конструкторе: <c>visit.timeZoneId</c> не меняется, а перевод
/// времени нужен при каждой смене оценки или текста.
/// </para>
/// <para>
/// Статус публикации берётся только из ответа сервера, в том числе после правки: правило
/// «правка текста возвращает на модерацию» живёт на сервере, и повторять его на клиенте
/// значило бы врать до перезагрузки кабинета.
/// </para>
/// </remarks>
public sealed partial class MyReviewListItem : ObservableObject
{
    private readonly DateTimeOffset _createdAt;

    private DateTimeOffset _updatedAt;
    private int _serverRating;
    private string? _serverText;
    private bool _serverIsPublished;

    /// <summary>
    /// Создаёт строку из ответа API.
    /// </summary>
    /// <param name="review">Отзыв из списка «мои отзывы».</param>
    public MyReviewListItem(MyReviewResponse review)
    {
        ArgumentNullException.ThrowIfNull(review);

        _createdAt = review.CreatedAt;
        _updatedAt = review.UpdatedAt;
        _serverRating = review.Rating;
        _serverText = review.Text;
        _serverIsPublished = review.IsPublished;

        Id = review.Id;
        TimeZone = SalonClock.TryResolve(review.Visit.TimeZoneId);
        VisitStartAt = review.Visit.StartAt;
        BarberId = review.Barber.Id;
        BarberName = review.Barber.DisplayName;
        VisitText = ReviewText.VisitLine(review.Visit, TimeZone);

        ApplyValues(review.Rating, review.Text, review.IsPublished);
    }

    /// <summary>
    /// Идентификатор отзыва.
    /// </summary>
    public Guid Id { get; }

    /// <summary>
    /// Профиль мастера — для перехода на его карточку.
    /// </summary>
    public Guid BarberId { get; }

    /// <summary>
    /// Имя мастера из ответа.
    /// </summary>
    public string BarberName { get; }

    /// <summary>
    /// Пояс салона визита; <c>null</c> — UTC.
    /// </summary>
    public TimeZoneInfo? TimeZone { get; }

    /// <summary>
    /// Начало визита в UTC — для формы правки, которой нужен момент без запроса.
    /// </summary>
    public DateTimeOffset VisitStartAt { get; }

    /// <summary>
    /// Когда отзыв создан.
    /// </summary>
    public DateTimeOffset CreatedAt => _createdAt;

    /// <summary>
    /// Когда отзыв последний раз менялся.
    /// </summary>
    public DateTimeOffset UpdatedAt => _updatedAt;

    /// <summary>
    /// Оценка от 1 до 5.
    /// </summary>
    [ObservableProperty]
    private int _rating;

    /// <summary>
    /// Текст отзыва; <c>null</c> — оценки без комментария.
    /// </summary>
    [ObservableProperty]
    private string? _text;

    /// <summary>
    /// Опубликован ли отзыв; <c>false</c> — «на модерации».
    /// </summary>
    [ObservableProperty]
    private bool _isPublished;

    /// <summary>
    /// Подпись статуса: «Опубликован» или «На модерации».
    /// </summary>
    [ObservableProperty]
    private string _statusText = string.Empty;

    /// <summary>
    /// Звёзды одной строкой: «★★★★☆».
    /// </summary>
    [ObservableProperty]
    private string _stars = string.Empty;

    /// <summary>
    /// Оценка числом: «5 / 5».
    /// </summary>
    [ObservableProperty]
    private string _ratingText = string.Empty;

    /// <summary>
    /// Дата отзыва в поясе салона: «15 ноября 2026».
    /// </summary>
    [ObservableProperty]
    private string _reviewDateText = string.Empty;

    /// <summary>
    /// Строка визита: момент, услуга, салон и цена.
    /// </summary>
    [ObservableProperty]
    private string _visitText = string.Empty;

    /// <summary>
    /// Тело отзыва либо «Без комментария.».
    /// </summary>
    [ObservableProperty]
    private string _bodyText = string.Empty;

    /// <summary>
    /// Идёт удаление этой строки: повторное нажатие игнорируется.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotDeleting))]
    [NotifyPropertyChangedFor(nameof(CanModify))]
    private bool _isDeleting;

    /// <summary>
    /// Кнопки строки доступны: удаление не идёт.
    /// </summary>
    public bool IsNotDeleting => !IsDeleting;

    /// <summary>
    /// По строке есть операция очереди: подтверждённое состояние менять нельзя.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanModify))]
    private bool _hasPendingOperation;

    /// <summary>
    /// Операция очереди по строке отклонена сервером и ждёт решения человека.
    /// </summary>
    [ObservableProperty]
    private bool _hasPendingFailure;

    /// <summary>
    /// Операция очереди по строке попала в конфликт: нужно решение человека.
    /// </summary>
    /// <remarks>
    /// Отдельно от <see cref="HasPendingFailure"/>: у конфликта нет кнопок этапа 2 «Повторить»
    /// и «Удалить», вместо них строка показывает «Нужно решить» и «Решить».
    /// </remarks>
    [ObservableProperty]
    private bool _hasPendingConflict;

    /// <summary>
    /// Пояснение конфликта по строке для показа; <c>null</c>, когда конфликта нет.
    /// </summary>
    [ObservableProperty]
    private string? _pendingConflictText;

    /// <summary>
    /// Причина отказа операции по строке для показа; <c>null</c>, когда отказа нет.
    /// </summary>
    [ObservableProperty]
    private string? _pendingFailureText;

    /// <summary>
    /// Статус операции очереди по строке: «Ожидает отправки», «Отправляется…», «Не отправлено»
    /// или «Нужно решить».
    /// </summary>
    [ObservableProperty]
    private string _pendingStatusText = string.Empty;

    /// <summary>
    /// Идентификатор головной операции очереди по строке; по нему работают «Повторить»/«Удалить».
    /// </summary>
    [ObservableProperty]
    private Guid? _pendingOperationId;

    /// <summary>
    /// Вид головной операции очереди по строке.
    /// </summary>
    [ObservableProperty]
    private OutboxOperationKind? _pendingOperationKind;

    /// <summary>
    /// «Изменить»/«Удалить» отзыва доступны: нет удаления и нет операции очереди.
    /// </summary>
    public bool CanModify => !IsDeleting && !HasPendingOperation;

    /// <summary>
    /// Показывает операцию очереди поверх строки.
    /// </summary>
    /// <remarks>
    /// Ожидающая правка показывает новые оценку и текст, но статус публикации всегда остаётся
    /// серверным. Отклонённая операция и удаление показывают подтверждённые значения сервера:
    /// неподтверждённый текст не должен выглядеть применённым.
    /// </remarks>
    /// <param name="operationId">Идентификатор головной операции.</param>
    /// <param name="kind">Вид головной операции.</param>
    /// <param name="isFailed">Операция отклонена сервером.</param>
    /// <param name="statusText">Текст статуса очереди.</param>
    /// <param name="failureText">Причина отказа; <c>null</c>, когда её нет.</param>
    /// <param name="rating">Новая оценка ожидающей правки; <c>null</c> — показать серверную.</param>
    /// <param name="text">Новый текст ожидающей правки; <c>null</c> — показать серверный/пустой.</param>
    /// <param name="isConflict">
    /// Операция в статусе <c>Conflict</c>: показывать серверные значения и признак решения.
    /// </param>
    /// <param name="conflictText">Пояснение конфликта; <c>null</c>, когда конфликта нет.</param>
    public void ShowPendingOperation(
        Guid operationId,
        OutboxOperationKind kind,
        bool isFailed,
        string statusText,
        string? failureText,
        int? rating,
        string? text,
        bool isConflict = false,
        string? conflictText = null)
    {
        PendingOperationId = operationId;
        PendingOperationKind = kind;
        PendingStatusText = statusText;
        HasPendingFailure = isFailed && !isConflict;
        PendingFailureText = isFailed && !isConflict ? failureText : null;
        HasPendingConflict = isConflict;
        PendingConflictText = isConflict ? conflictText : null;
        HasPendingOperation = true;

        if (!isFailed && !isConflict && rating is { } pendingRating)
        {
            ApplyValues(pendingRating, text, _serverIsPublished);
        }
        else
        {
            ApplyValues(_serverRating, _serverText, _serverIsPublished);
        }
    }

    /// <summary>
    /// Снимает операцию очереди и возвращает подтверждённые значения сервера.
    /// </summary>
    public void ClearPendingOperation()
    {
        if (!HasPendingOperation
            && !HasPendingFailure
            && !HasPendingConflict
            && PendingOperationId is null
            && string.IsNullOrEmpty(PendingStatusText)
            && string.IsNullOrEmpty(PendingConflictText))
        {
            return;
        }

        PendingOperationId = null;
        PendingOperationKind = null;
        PendingStatusText = string.Empty;
        HasPendingFailure = false;
        PendingFailureText = null;
        HasPendingConflict = false;
        PendingConflictText = null;
        HasPendingOperation = false;

        ApplyValues(_serverRating, _serverText, _serverIsPublished);
    }

    /// <summary>
    /// Применяет результат правки: новую оценку, текст и статус из ответа.
    /// </summary>
    /// <remarks>
    /// Дата создания не меняется — строка остаётся на своём месте в списке. Дата правки
    /// берётся из ответа, а статус публикации — только из него: сервер знает, вернулся
    /// ли отзыв на проверку.
    /// </remarks>
    /// <param name="response">Ответ <c>PUT</c> с новым статусом и временем правки.</param>
    /// <param name="rating">Оценка, которую отправили.</param>
    /// <param name="text">Текст, который отправили; <c>null</c> — без комментария.</param>
    public void ApplyUpdated(UpdateReviewResponse response, int rating, string? text)
    {
        ArgumentNullException.ThrowIfNull(response);

        _updatedAt = response.UpdatedAt;
        _serverRating = rating;
        _serverText = text;
        _serverIsPublished = response.IsPublished;

        ApplyValues(rating, text, response.IsPublished);
        OnPropertyChanged(nameof(UpdatedAt));
    }

    /// <summary>
    /// Применяет подтверждённую сервером правку до тихого перечитывания списка.
    /// </summary>
    /// <remarks>
    /// Подтверждение пришло событием очереди, поэтому статус публикации и дата правки
    /// остаются прежними до перечитывания: новый статус знает только сервер. Значения
    /// оценки и текста уже подтверждены и не откатываются, если перечитать список не вышло.
    /// </remarks>
    /// <param name="rating">Новая оценка от 1 до 5.</param>
    /// <param name="text">Новый текст; <c>null</c> — без комментария.</param>
    public void ApplyConfirmedUpdate(int rating, string? text)
    {
        _serverRating = rating;
        _serverText = text;

        ApplyValues(rating, text, _serverIsPublished);
    }

    /// <summary>
    /// Раскладывает значения по наблюдаемым свойствам.
    /// </summary>
    private void ApplyValues(int rating, string? text, bool isPublished)
    {
        Rating = rating;
        Text = text;
        IsPublished = isPublished;
        StatusText = ReviewText.Status(isPublished);
        Stars = ReviewText.Stars(rating);
        RatingText = ReviewText.Rating(rating);
        ReviewDateText = ReviewText.ReviewDate(_createdAt, TimeZone);
        BodyText = ReviewText.Body(text);
    }
}

/// <summary>
/// Карточка ожидающего создания отзыва вверху списка «Мои отзывы».
/// </summary>
/// <remarks>
/// Операция <c>ReviewCreate</c> несёт только оценку, текст и бронь. Мастер и визит для неё
/// неизвестны: список не додумывает их из брони, иначе карточка выглядела бы серверной.
/// </remarks>
public sealed class PendingReviewCreateItem
{
    /// <summary>
    /// Создаёт карточку из операции очереди.
    /// </summary>
    /// <param name="operationId">Идентификатор операции.</param>
    /// <param name="rating">Оценка от 1 до 5.</param>
    /// <param name="text">Текст отзыва; <c>null</c> — оценки без комментария.</param>
    /// <param name="pendingStatusText">Статус операции для человека.</param>
    /// <param name="pendingFailureText">Причина отказа; <c>null</c>, когда её нет.</param>
    public PendingReviewCreateItem(
        Guid operationId,
        int rating,
        string? text,
        string pendingStatusText,
        string? pendingFailureText)
    {
        OperationId = operationId;
        Rating = rating;
        Text = text;
        Stars = ReviewText.Stars(rating);
        RatingText = ReviewText.Rating(rating);
        BodyText = ReviewText.Body(text);
        PendingStatusText = pendingStatusText;
        PendingFailureText = pendingFailureText;
        HasPendingFailure = pendingFailureText is not null;
    }

    /// <summary>
    /// Идентификатор операции очереди.
    /// </summary>
    public Guid OperationId { get; }

    /// <summary>
    /// Оценка от 1 до 5.
    /// </summary>
    public int Rating { get; }

    /// <summary>
    /// Текст отзыва; <c>null</c> — оценки без комментария.
    /// </summary>
    public string? Text { get; }

    /// <summary>
    /// Звёзды одной строкой: «★★★★☆».
    /// </summary>
    public string Stars { get; }

    /// <summary>
    /// Оценка числом: «5 / 5».
    /// </summary>
    public string RatingText { get; }

    /// <summary>
    /// Тело отзыва либо «Без комментария.».
    /// </summary>
    public string BodyText { get; }

    /// <summary>
    /// Карточка показывает операцию очереди: статус у неё есть всегда, пока строка жива.
    /// </summary>
    public bool HasPendingOperation => !string.IsNullOrEmpty(PendingStatusText);

    /// <summary>
    /// Статус операции: «Ожидает отправки», «Отправляется…» или «Не отправлено».
    /// </summary>
    public string PendingStatusText { get; }

    /// <summary>
    /// Операция отклонена сервером.
    /// </summary>
    public bool HasPendingFailure { get; }

    /// <summary>
    /// Причина отказа для показа; <c>null</c>, когда отказа нет.
    /// </summary>
    public string? PendingFailureText { get; }
}
