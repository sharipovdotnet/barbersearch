using BarberSearch.Contracts.Common;
using Shared;

namespace BarberSearch.Application.SupportRequests;

/// <summary>
/// Единые ошибки операций поддержки, которые повторяются в нескольких обработчиках.
/// </summary>
internal static class SupportRequestFailures
{
    /// <summary>Обращение не найдено или принадлежит другому пользователю; <c>404</c>.</summary>
    public static Failure NotFound(Guid id)
        => new(Error.NotFound(
            ApiErrorCodes.Support.NotFound,
            $"Support request '{id}' was not found.",
            id));

    /// <summary>Новое сообщение в закрытое обращение; <c>409</c>.</summary>
    public static Failure Closed()
        => new(Error.Conflict(
            ApiErrorCodes.Support.Closed,
            "The support request is closed; reopen it before sending a message."));

    /// <summary>Активное обращение уже есть; <c>409</c>.</summary>
    public static Failure AlreadyActive()
        => new(Error.Conflict(
            ApiErrorCodes.Support.AlreadyActive,
            "The user already has an active support request."));

    /// <summary>Проиграна оптимистическая блокировка; <c>409 support.request.conflict</c>.</summary>
    public static Failure Conflict()
        => new(Error.Conflict(
            ApiErrorCodes.Support.Conflict,
            "The support request was modified or deleted by another request. Reload it and retry."));

    /// <summary>Неизвестный фильтр очереди; <c>400</c>.</summary>
    public static Failure InvalidStatusFilter()
        => new(Error.Validation(
            ApiErrorCodes.Support.InvalidStatus,
            "Status must be one of 'awaiting', 'waiting', 'closed' or 'all'.",
            "status"));

    /// <summary>Размер страницы вне диапазона; <c>400 support.pageSize</c>.</summary>
    public static Failure PageSize(int maxPageSize)
        => new(Error.Validation(
            ApiErrorCodes.Support.PageSizeInvalid,
            $"Page size must be between 1 and {maxPageSize}.",
            "pageSize"));

    /// <summary>
    /// Переводит проигранную оптимистическую блокировку репозитория в <c>support.request.conflict</c>.
    /// </summary>
    public static Failure MapUpdateFailure(Failure failure)
        => IsConcurrencyConflict(failure)
            ? Conflict()
            : failure;

    /// <summary>Сбой сохранения — гонка на уникальном индексе сообщений.</summary>
    public static bool IsUniqueViolation(Failure failure)
        => failure.Errors.Any(error =>
            error.Code == ApiErrorCodes.Support.UpdateUniqueViolation);

    private static bool IsConcurrencyConflict(Failure failure)
        => failure.Errors.Any(error =>
            error.Code == ApiErrorCodes.Support.UpdateConcurrencyConflict);
}
