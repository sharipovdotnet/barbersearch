using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using BarberSearch.Application.Notifications;
using BarberSearch.Contracts.Notifications;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.TelegramNotifications.GetClientTelegramSettings;

/// <summary>
/// Обработчик чтения настроек клиентского Telegram-канала.
/// </summary>
/// <remarks>
/// <para>
/// Строка <c>client_telegram_settings</c> при чтении не создаётся: клиент видит значения по
/// умолчанию (<c>telegramLinked: false</c>), а строка появляется при первом запросе кода
/// привязки. Идентификатор чата наружу не отдаётся — только факт привязки и её момент.
/// </para>
/// <para>
/// <c>botConfigured</c> и <c>notificationsEnabled</c> — состояние сервера, а не настройка
/// пользователя: первое приходит из <see cref="ITelegramBot.IsConfigured"/>, второе — из
/// глобального флага <see cref="TelegramNotificationsOptions.Enabled"/>.
/// </para>
/// </remarks>
public sealed class GetClientTelegramSettingsHandler
    : IQueryHandler<ClientTelegramSettingsResponse, GetClientTelegramSettingsQuery>
{
    private readonly IClientTelegramSettingsRepository _settings;
    private readonly ICurrentUser _currentUser;
    private readonly ITelegramBot _telegramBot;
    private readonly TelegramNotificationsOptions _options;

    public GetClientTelegramSettingsHandler(
        IClientTelegramSettingsRepository settings,
        ICurrentUser currentUser,
        ITelegramBot telegramBot,
        TelegramNotificationsOptions options)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(currentUser);
        ArgumentNullException.ThrowIfNull(telegramBot);
        ArgumentNullException.ThrowIfNull(options);

        _settings = settings;
        _currentUser = currentUser;
        _telegramBot = telegramBot;
        _options = options;
    }

    /// <summary>
    /// Возвращает состояние канала текущего пользователя; строку настроек не создаёт.
    /// </summary>
    public async Task<Result<ClientTelegramSettingsResponse, Failure>> Handle(
        GetClientTelegramSettingsQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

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

        var settings = existing.Value;

        return new ClientTelegramSettingsResponse(
            settings?.IsTelegramLinked ?? false,
            settings?.TelegramLinkedAt,
            _telegramBot.IsConfigured,
            _options.Enabled);
    }
}
