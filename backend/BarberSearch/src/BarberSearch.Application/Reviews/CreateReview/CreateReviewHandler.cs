using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Bookings;
using BarberSearch.Application.Common;
using BarberSearch.Application.Reviews;
using BarberSearch.Contracts.Common;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.Reviews;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using Shared;

namespace BarberSearch.Application.Reviews.CreateReview;

/// <summary>
/// Обработчик команды <see cref="CreateReviewCommand"/>.
/// </summary>
/// <remarks>
/// <para>
/// Отзыв создаётся из брони: барбер берётся из неё, поэтому два репозитория — брони и отзывов.
/// Автор отзыва — клиент брони: идентификатор приходит из токена, а не из тела, поэтому
/// оставить отзыв от чужого имени нельзя. Администратор здесь не обходит проверку — иначе
/// появились бы фиктивные отзывы. Уникальность отзыва на бронь обеспечивает
/// <c>IReviewRepository.AddAsync</c> (и уникальный индекс БД).
/// </para>
/// <para>
/// С R-35 действует пре-модерация: <see cref="Review.Create"/> ставит
/// <c>IsPublished = false</c>, поэтому создание отзыва не меняет публичную сводку барбера.
/// Рейтинг пересчитывается только при публикации/скрытии или правке опубликованного отзыва;
/// здесь профиль не читается и не блокируется.
/// </para>
/// <para>
/// Необязательный ключ идемпотентности хранится на отзыве. Если ключ передан, поиск по
/// (автор, ключ) идёт <b>до</b> проверки статуса брони и второго отзыва: повтор запроса
/// после обрыва сети возвращает уже созданный отзыв, а не отказ. Тот же ключ с другим телом —
/// <c>409 review.create.idempotencyConflict</c>. Ключ необязателен, поэтому старый клиент
/// без поля получает прежние <c>201</c>/<c>409</c>. Ключ не пишется в журнал и в ответ.
/// </para>
/// </remarks>
public class CreateReviewHandler : ICommandHandler<CreateResult<Guid>, CreateReviewCommand>
{
    private readonly IBookingRepository _bookingRepository;
    private readonly IReviewRepository _reviewRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUser _currentUser;
    private readonly ILogger<CreateReviewHandler> _logger;

    public CreateReviewHandler(
        IBookingRepository bookingRepository,
        IReviewRepository reviewRepository,
        IUnitOfWork unitOfWork,
        ICurrentUser currentUser,
        ILogger<CreateReviewHandler> logger)
    {
        _bookingRepository = bookingRepository;
        _reviewRepository = reviewRepository;
        _unitOfWork = unitOfWork;
        _currentUser = currentUser;
        _logger = logger;
    }

    /// <summary>
    /// Создаёт скрытый отзыв по завершённой брони и возвращает его идентификатор с признаком
    /// того, создан ли отзыв этим запросом.
    /// </summary>
    public async Task<Result<CreateResult<Guid>, Failure>> Handle(
        CreateReviewCommand command,
        CancellationToken cancellationToken)
    {
        var userIdResult = _currentUser.RequireUserId();
        if (userIdResult.IsFailure)
        {
            return userIdResult.Error;
        }

        var currentUserId = userIdResult.Value;

        // Ключ нормализуется и проверяется до обращения к репозиторию: слишком длинный ключ —
        // 400 review.create.idempotencyKey, а не ошибка инфраструктуры или брони.
        var idempotencyKey = Review.NormalizeIdempotencyKey(command.IdempotencyKey);
        if (Review.ValidateIdempotencyKey(idempotencyKey) is { } idempotencyKeyError)
        {
            return new Failure(idempotencyKeyError);
        }

        Failure? addFailure = null;

        var result = await _unitOfWork.ExecuteAsync(
            async token =>
            {
                // Повтор по ключу проверяется раньше статуса брони и второго отзыва: иначе
                // уже созданный отзыв нельзя было бы получить повторным запросом.
                if (idempotencyKey is not null)
                {
                    var existingResult = await _reviewRepository.GetByIdempotencyKeyAsync(
                        currentUserId,
                        idempotencyKey,
                        token);
                    if (existingResult.IsSuccess)
                    {
                        return ExistingReviewResult(existingResult.Value, command);
                    }

                    if (!existingResult.Error.Errors.Any(error => error.Type == ErrorType.NOT_FOUND))
                    {
                        return Result.Failure<CreateResult<Guid>, Failure>(existingResult.Error);
                    }
                }

                var bookingResult = await _bookingRepository.GetByIdAsync(command.BookingId, token);
                if (bookingResult.IsFailure)
                {
                    return Result.Failure<CreateResult<Guid>, Failure>(bookingResult.Error);
                }

                var booking = bookingResult.Value;

                // Сначала владение, потом состояние: чужой не должен узнать статус брони по коду ошибки.
                // У гостевой брони (walk-in) автора нет, поэтому отзыв по ней не оставляет никто:
                // явная проверка nullable UserId до Review.Create, который принимает Guid.
                if (booking.UserId is not { } bookingUserId || bookingUserId != currentUserId)
                {
                    return Result.Failure<CreateResult<Guid>, Failure>(new Failure(Error.Forbidden(
                        ApiErrorCodes.Auth.Forbidden,
                        "A review can only be created by the client of the booking.")));
                }

                if (booking.Status != BookingStatus.Completed)
                {
                    return Result.Failure<CreateResult<Guid>, Failure>(new Failure(Error.Conflict(
                        "review.create.bookingNotCompleted",
                        "A review can only be created for a completed booking.")));
                }

                var review = Review.Create(
                    booking,
                    bookingUserId,
                    command.Rating,
                    command.Text,
                    idempotencyKey);
                if (review.IsFailure)
                {
                    return Result.Failure<CreateResult<Guid>, Failure>(review.Error);
                }

                var added = await _reviewRepository.AddAsync(review.Value, token);
                if (added.IsFailure)
                {
                    addFailure = added.Error;

                    return Result.Failure<CreateResult<Guid>, Failure>(added.Error);
                }

                return Result.Success<CreateResult<Guid>, Failure>(
                    new CreateResult<Guid>(review.Value.Id, IsNew: true));
            },
            cancellationToken);

        // Транзакция уже откатилась. Если вставка проиграла гонку по ключу идемпотентности,
        // перечитываем отзыв победителя вне транзакции и возвращаем его (или конфликт тела).
        if (result.IsFailure && idempotencyKey is not null && addFailure is not null)
        {
            var isUniqueViolation = addFailure.Errors.Any(error =>
                error.Code == ApiErrorCodes.Review.AddUniqueViolation);

            if (isUniqueViolation)
            {
                var raced = await _reviewRepository.GetByIdempotencyKeyAsync(
                    currentUserId,
                    idempotencyKey,
                    cancellationToken);
                if (raced.IsSuccess)
                {
                    result = ExistingReviewResult(raced.Value, command);
                }
            }
        }

        if (result.IsSuccess)
        {
            if (result.Value.IsNew)
            {
                _logger.LogInformation(
                    "Review {ReviewId} has been created and awaits moderation.",
                    result.Value.Value);
            }
            else
            {
                _logger.LogInformation(
                    "Review {ReviewId} has been returned by idempotency key.",
                    result.Value.Value);
            }
        }

        return result;
    }

    /// <summary>
    /// Возвращает результат для уже существующего отзыва с тем же ключом: совпадающее тело —
    /// идемпотентный повтор, другое тело — <c>409 review.create.idempotencyConflict</c>.
    /// </summary>
    private static Result<CreateResult<Guid>, Failure> ExistingReviewResult(
        Review existing,
        CreateReviewCommand command)
    {
        var samePayload = existing.BookingId == command.BookingId
            && existing.Rating == command.Rating
            && string.Equals(existing.Text, command.Text, StringComparison.Ordinal);

        if (samePayload)
        {
            return new CreateResult<Guid>(existing.Id, IsNew: false);
        }

        return new Failure(Error.Conflict(
            ApiErrorCodes.Review.CreateIdempotencyConflict,
            "A review with this idempotency key already exists with a different payload."));
    }
}
