using BarberSearch.Contracts.SupportRequests;
using BarberSearch.Domain.SupportRequests;

namespace BarberSearch.Application.SupportRequests;

/// <summary>
/// Проекция доменного обращения в клиентские контракты.
/// </summary>
public static class SupportRequestMapper
{
    /// <summary>Предел превью последнего сообщения в списках.</summary>
    public const int PREVIEW_LENGTH = 200;

    /// <summary>Проекция обращения с лентой в клиентский ответ.</summary>
    /// <param name="request">Доменный агрегат.</param>
    public static SupportRequestDetailResponse ToDetail(SupportRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var messages = request.Messages
            .OrderBy(message => message.CreatedAt)
            .ThenBy(message => message.Id)
            .Select(ToMessage)
            .ToList();

        return new SupportRequestDetailResponse(
            request.Id,
            request.Topic,
            request.Status,
            request.HasUnreadForCustomer,
            request.CreatedAt,
            request.LastMessageAt,
            request.ClosedAt,
            messages);
    }

    /// <summary>Проекция одного сообщения в клиентский ответ.</summary>
    /// <param name="message">Доменное сообщение.</param>
    public static SupportMessageResponse ToMessage(SupportMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        return new SupportMessageResponse(
            message.Id,
            message.Sender,
            message.Body,
            message.CreatedAt);
    }

    /// <summary>
    /// Обрезает превью последнего сообщения до <see cref="PREVIEW_LENGTH"/> символов.
    /// </summary>
    /// <param name="body">Полный текст последнего сообщения.</param>
    public static string Preview(string? body)
    {
        var value = body ?? string.Empty;

        return value.Length <= PREVIEW_LENGTH ? value : value[..PREVIEW_LENGTH];
    }
}
