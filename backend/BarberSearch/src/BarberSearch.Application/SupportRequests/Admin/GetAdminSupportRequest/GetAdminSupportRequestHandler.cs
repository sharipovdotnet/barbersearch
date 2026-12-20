using BarberSearch.Application.Abstractions;
using BarberSearch.Contracts.SupportRequests.Admin;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.SupportRequests.Admin.GetAdminSupportRequest;

/// <summary>
/// Админская карточка обращения: переписка, контекст клиента и последние брони.
/// </summary>
/// <remarks>
/// Отсутствующее обращение — <c>404 support.request.notFound</c>. Доступ закрывает контроллер
/// политикой <c>AdminOnly</c>; ответ содержит email и имя клиента, поэтому других
/// потребителей у него быть не должно.
/// </remarks>
public sealed class GetAdminSupportRequestHandler
    : IQueryHandler<AdminSupportRequestDetailResponse, GetAdminSupportRequestQuery>
{
    private readonly ISupportRequestRepository _repository;
    private readonly AdminSupportRequestDetailBuilder _builder;

    public GetAdminSupportRequestHandler(
        ISupportRequestRepository repository,
        AdminSupportRequestDetailBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(builder);

        _repository = repository;
        _builder = builder;
    }

    /// <inheritdoc />
    public async Task<Result<AdminSupportRequestDetailResponse, Failure>> Handle(
        GetAdminSupportRequestQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var requestResult = await _repository.GetByIdAsync(query.RequestId, cancellationToken);
        if (requestResult.IsFailure)
        {
            return requestResult.Error;
        }

        return await _builder.BuildAsync(requestResult.Value, cancellationToken);
    }
}
