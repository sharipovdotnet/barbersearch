using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.TelegramNotifications.UnlinkClientTelegram;

/// <summary>
/// Обработчик отвязки клиентского чата Telegram.
/// </summary>
/// <remarks>
/// Отсутствие настроек — тоже успех: отвязывать нечего, а клиент не должен получать <c>404</c>
/// на идемпотентную операцию. Повторная отвязка ничего не меняет.
/// </remarks>
public sealed class UnlinkClientTelegramHandler : ICommandHandler<UnlinkClientTelegramCommand>
{
    private readonly IClientTelegramSettingsRepository _settings;
    private readonly ICurrentUser _currentUser;

    public UnlinkClientTelegramHandler(
        IClientTelegramSettingsRepository settings,
        ICurrentUser currentUser)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(currentUser);

        _settings = settings;
        _currentUser = currentUser;
    }

    /// <summary>
    /// Отвязывает чат Telegram у текущего пользователя. Повторный вызов ничего не меняет.
    /// </summary>
    public async Task<UnitResult<Failure>> Handle(
        UnlinkClientTelegramCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var userId = _currentUser.RequireUserId();
        if (userId.IsFailure)
        {
            return userId.Error;
        }

        var existing = await _settings.FindByUserIdAsync(userId.Value, cancellationToken);
        if (existing.IsFailure)
        {
            return existing.Error;
        }

        if (existing.Value is null)
        {
            return UnitResult.Success<Failure>();
        }

        var unlinked = existing.Value.UnlinkTelegram();
        if (unlinked.IsFailure)
        {
            return unlinked.Error;
        }

        return await _settings.UpdateAsync(existing.Value, cancellationToken);
    }
}
