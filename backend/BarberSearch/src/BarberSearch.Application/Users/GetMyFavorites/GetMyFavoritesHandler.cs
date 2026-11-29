using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using BarberSearch.Contracts.Users.Favorites;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.Users.GetMyFavorites;

/// <summary>
/// Обработчик списка избранных барберов текущего пользователя.
/// </summary>
/// <remarks>
/// Идентификатор берётся из claim'а <c>sub</c>, а не из запроса: эндпоинт закрыт политикой
/// <c>[Authorize]</c>, но проверка остаётся и здесь, чтобы ослабление политики не сделало
/// чтение анонимным. Сам список читает репозиторий одной проекцией: агрегат <c>User</c>
/// и его коллекция избранного не загружаются, а порядок задаёт база
/// (<c>favorite_barbers.created_at DESC</c>).
/// </remarks>
public sealed class GetMyFavoritesHandler
    : IQueryHandler<MyFavoritesResponse, GetMyFavoritesQuery>
{
    private readonly IUserRepository _userRepository;
    private readonly ICurrentUser _currentUser;

    public GetMyFavoritesHandler(
        IUserRepository userRepository,
        ICurrentUser currentUser)
    {
        ArgumentNullException.ThrowIfNull(userRepository);
        ArgumentNullException.ThrowIfNull(currentUser);

        _userRepository = userRepository;
        _currentUser = currentUser;
    }

    /// <summary>
    /// Возвращает избранных барберов вызывающего пользователя.
    /// </summary>
    public async Task<Result<MyFavoritesResponse, Failure>> Handle(
        GetMyFavoritesQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var userIdResult = _currentUser.RequireUserId();
        if (userIdResult.IsFailure)
        {
            return userIdResult.Error;
        }

        var itemsResult = await _userRepository.GetMyFavoritesAsync(
            userIdResult.Value,
            cancellationToken);
        if (itemsResult.IsFailure)
        {
            return itemsResult.Error;
        }

        return new MyFavoritesResponse(itemsResult.Value);
    }
}
