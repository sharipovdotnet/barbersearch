using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using BarberSearch.Application.Sync;
using CSharpFunctionalExtensions;
using Microsoft.Extensions.Logging;
using Shared;

namespace BarberSearch.Application.Users.RemoveUserFavorite;

/// <summary>
/// Обработчик команды <see cref="RemoveUserFavoriteCommand"/>.
/// </summary>
/// <remarks>
/// Отсутствие барбера в избранном — это <c>Error.NotFound</c>, его возвращает доменный метод.
/// </remarks>
public class RemoveUserFavoriteHandler : ICommandHandler<RemoveUserFavoriteCommand>
{
    private readonly IUserRepository _repository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUser _currentUser;
    private readonly ISyncTombstones _tombstones;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<RemoveUserFavoriteHandler> _logger;

    public RemoveUserFavoriteHandler(
        IUserRepository repository,
        IUnitOfWork unitOfWork,
        ICurrentUser currentUser,
        ISyncTombstones tombstones,
        TimeProvider timeProvider,
        ILogger<RemoveUserFavoriteHandler> logger)
    {
        _repository = repository;
        _unitOfWork = unitOfWork;
        _currentUser = currentUser;
        _tombstones = tombstones;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>
    /// Загружает пользователя, убирает барбера из избранного и сохраняет агрегат.
    /// </summary>
    public async Task<UnitResult<Failure>> Handle(
        RemoveUserFavoriteCommand command,
        CancellationToken cancellationToken)
    {
        var userResult = await _repository.GetByIdAsync(command.UserId, cancellationToken);
        if (userResult.IsFailure)
        {
            return userResult.Error;
        }

        var user = userResult.Value;

        var allowed = _currentUser.EnsureCanManage(user.Id);
        if (allowed.IsFailure)
        {
            return allowed.Error;
        }

        // Удаление и tombstone — одна транзакция: иначе клиент с прежним курсором не узнал бы
        // об удалении, а повторное добавление могло бы разойтись с очисткой tombstone.
        var result = await _unitOfWork.ExecuteAsync(async token =>
        {
            var removed = user.RemoveFavorite(command.BarberProfileId);
            if (removed.IsFailure)
            {
                return removed.Error;
            }

            await _tombstones.StageDeletionAsync(
                user.Id,
                SyncResources.Tombstoned.Favorites,
                command.BarberProfileId,
                _timeProvider.GetUtcNow(),
                token);

            return await _repository.UpdateAsync(user, token);
        }, cancellationToken);
        if (result.IsFailure)
        {
            return result;
        }

        _logger.LogInformation(
            "Barber profile {BarberProfileId} has been removed from user {UserId} favorites.",
            command.BarberProfileId,
            user.Id);

        return UnitResult.Success<Failure>();
    }
}
