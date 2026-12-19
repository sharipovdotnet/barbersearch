using BarberSearch.Application.Bookings;
using BarberSearch.Application.Users;
using BarberSearch.Contracts.SupportRequests.Admin;
using BarberSearch.Domain.SupportRequests;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.SupportRequests.Admin;

/// <summary>
/// Собирает админскую карточку обращения: контекст клиента, авторов сообщений и последние брони.
/// </summary>
/// <remarks>
/// <para>
/// Вынесено из трёх обработчиков (чтение карточки, закрытие, переоткрытие), чтобы ответ был
/// одинаковым. Все чтения последовательные: <c>DbContext</c> не потокобезопасен, поэтому
/// <c>Task.WhenAll</c> здесь запрещён.
/// </para>
/// <para>
/// Контекст клиента и авторы читаются через <see cref="IUserRepository.GetAdminByIdAsync"/>:
/// это узкая админская проекция без <c>Include</c> избранного. Удалённый администратор не
/// ломает карточку — его автор становится <c>null</c> (<c>ON DELETE SET NULL</c>). Последние
/// брони читаются узким методом репозитория по <c>user_id</c>, а не поиском по email.
/// </para>
/// </remarks>
public sealed class AdminSupportRequestDetailBuilder
{
    /// <summary>Сколько последних броней показывать в карточке.</summary>
    public const int RECENT_BOOKINGS_COUNT = 3;

    private readonly IUserRepository _users;
    private readonly IBookingRepository _bookings;

    public AdminSupportRequestDetailBuilder(
        IUserRepository users,
        IBookingRepository bookings)
    {
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(bookings);

        _users = users;
        _bookings = bookings;
    }

    /// <summary>
    /// Строит админскую карточку обращения.
    /// </summary>
    /// <param name="request">Загруженное обращение с сообщениями.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task<Result<AdminSupportRequestDetailResponse, Failure>> BuildAsync(
        SupportRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var customerResult = await _users.GetAdminByIdAsync(request.UserId, cancellationToken);
        if (customerResult.IsFailure)
        {
            return customerResult.Error;
        }

        var customer = SupportRequestAdminMapper.ToDetailCustomer(customerResult.Value);
        var authors = new Dictionary<Guid, AdminSupportMessageAuthorResponse?>
        {
            [customer.Id] = new AdminSupportMessageAuthorResponse(
                customer.Id,
                customer.Email,
                customer.FullName,
                customer.Role)
        };

        // Авторы-операторы: по одному узкому чтению на каждого. Если администратора удалили,
        // пользователь не находится — сообщение остаётся с автором null.
        var operatorIds = request.Messages
            .Where(message => message.AuthorUserId is not null)
            .Select(message => message.AuthorUserId!.Value)
            .Distinct()
            .Where(id => !authors.ContainsKey(id))
            .ToList();

        foreach (var operatorId in operatorIds)
        {
            var authorResult = await _users.GetAdminByIdAsync(operatorId, cancellationToken);
            authors[operatorId] = authorResult.IsSuccess
                ? SupportRequestAdminMapper.ToAuthor(authorResult.Value)
                : null;
        }

        var bookingsResult = await _bookings.GetRecentByUserAsync(
            request.UserId,
            RECENT_BOOKINGS_COUNT,
            cancellationToken);
        if (bookingsResult.IsFailure)
        {
            return bookingsResult.Error;
        }

        var messages = request.Messages
            .OrderBy(message => message.CreatedAt)
            .ThenBy(message => message.Id)
            .Select(message => new AdminSupportMessageResponse(
                message.Id,
                message.Sender,
                message.Body,
                message.CreatedAt,
                message.AuthorUserId is { } authorId
                && authors.TryGetValue(authorId, out var author)
                    ? author
                    : null))
            .ToList();

        return new AdminSupportRequestDetailResponse(
            request.Id,
            request.Topic,
            request.Status,
            request.HasUnreadForOperator,
            request.CreatedAt,
            request.LastMessageAt,
            request.ClosedAt,
            customer,
            bookingsResult.Value,
            messages);
    }
}
