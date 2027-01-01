using BarberSearch.Application.Abstractions;
using BarberSearch.Application.Common;
using BarberSearch.Application.Notifications;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.Notifications.CreateTelegramLink;
using BarberSearch.Domain;
using BarberSearch.Domain.TelegramNotifications;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.TelegramNotifications.CreateClientTelegramLink;

/// <summary>
/// Обработчик выдачи клиентского кода привязки Telegram: код, хеш в настройках и ссылка на бота.
/// </summary>
/// <remarks>
/// <para>
/// Открытый код существует только в ответе; в базе лежит SHA-256, поэтому утечка таблицы
/// не даёт ссылки. Код — 33 символа <c>C…</c>, срок жизни — 10 минут
/// (<see cref="Constants.TELEGRAM_LINK_CODE_LIFETIME_MINUTES"/>).
/// </para>
/// <para>
/// Выключенный глобальный флаг канала код всё равно выдаёт (как барберский link при
/// выключенных напоминаниях): доставка до включения флага не идёт, а интерфейс сам не
/// показывает рабочую кнопку при <c>notificationsEnabled: false</c>. При уже привязанном
/// чате — <c>409 notification.telegram.alreadyLinked</c> (смена чата — только через отвязку),
/// при ненастроенном боте — <c>409 notification.telegram.notConfigured</c>.
/// </para>
/// <para>
/// Гонка первого запроса: два параллельных запроса не находят строку и оба пытаются вставить
/// настройки. Проигравший получает <c>clientTelegramSettings.add.uniqueViolation</c>,
/// перечитывает строку победителя и выдаёт в неё новый код (прежний код проигравшего не был
/// сохранён), а не отвечает <c>409</c>. Если победитель уже успел привязать чат, это штатный
/// <c>409 notification.telegram.alreadyLinked</c>.
/// </para>
/// </remarks>
public sealed class CreateClientTelegramLinkHandler
    : ICommandHandler<TelegramLinkResponse, CreateClientTelegramLinkCommand>
{
    private const string ALREADY_LINKED_MESSAGE =
        "The Telegram chat is already linked to these account settings.";

    private readonly IClientTelegramSettingsRepository _settings;
    private readonly ICurrentUser _currentUser;
    private readonly ITelegramBot _telegramBot;
    private readonly TimeProvider _timeProvider;

    public CreateClientTelegramLinkHandler(
        IClientTelegramSettingsRepository settings,
        ICurrentUser currentUser,
        ITelegramBot telegramBot,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(currentUser);
        ArgumentNullException.ThrowIfNull(telegramBot);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _settings = settings;
        _currentUser = currentUser;
        _telegramBot = telegramBot;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Выдаёт новый код привязки и ссылку <c>https://t.me/{bot}?start={code}</c>.
    /// </summary>
    public async Task<Result<TelegramLinkResponse, Failure>> Handle(
        CreateClientTelegramLinkCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var userId = _currentUser.RequireUserId();
        if (userId.IsFailure)
        {
            return userId.Error;
        }

        if (!_telegramBot.IsConfigured)
        {
            return new Failure(Error.Conflict(
                ApiErrorCodes.Notification.TelegramNotConfigured,
                "Telegram is not configured on the server."));
        }

        var existing = await _settings.FindByUserIdAsync(userId.Value, cancellationToken);
        if (existing.IsFailure)
        {
            return existing.Error;
        }

        var isNew = existing.Value is null;
        var settings = existing.Value;
        if (settings is null)
        {
            var created = ClientTelegramSettings.CreateDefault(userId.Value);
            if (created.IsFailure)
            {
                return created.Error;
            }

            settings = created.Value;
        }

        if (settings.IsTelegramLinked)
        {
            return AlreadyLinked();
        }

        var issued = IssueCode(settings);
        if (issued.IsFailure)
        {
            return issued.Error;
        }

        if (!isNew)
        {
            var updated = await _settings.UpdateAsync(settings, cancellationToken);
            if (updated.IsFailure)
            {
                return updated.Error;
            }

            return BuildResponse(issued.Value);
        }

        var saved = await _settings.AddAsync(settings, cancellationToken);
        if (saved.IsSuccess)
        {
            return BuildResponse(issued.Value);
        }

        if (!IsAddUniqueViolation(saved.Error))
        {
            return saved.Error;
        }

        // Гонка первого запроса: строку уже создал параллельный запрос. Проигравший
        // перечитывает победителя и выпускает в него новый код — код, выданный до AddAsync,
        // не сохранён и повторно не используется.
        var reread = await _settings.FindByUserIdAsync(userId.Value, cancellationToken);
        if (reread.IsFailure)
        {
            return reread.Error;
        }

        if (reread.Value is null)
        {
            return saved.Error;
        }

        settings = reread.Value;

        if (settings.IsTelegramLinked)
        {
            return AlreadyLinked();
        }

        var reissued = IssueCode(settings);
        if (reissued.IsFailure)
        {
            return reissued.Error;
        }

        var overwritten = await _settings.UpdateAsync(settings, cancellationToken);
        if (overwritten.IsFailure)
        {
            return overwritten.Error;
        }

        return BuildResponse(reissued.Value);
    }

    /// <summary>
    /// Генерирует новый клиентский код и кладёт его хеш со сроком в настройки.
    /// </summary>
    private Result<IssuedTelegramCode, Failure> IssueCode(ClientTelegramSettings settings)
    {
        var code = TelegramClientLinkCode.Generate();
        var expiresAt = _timeProvider
            .GetUtcNow()
            .AddMinutes(Constants.TELEGRAM_LINK_CODE_LIFETIME_MINUTES);

        var issued = settings.IssueTelegramCode(TelegramClientLinkCode.Hash(code), expiresAt);
        if (issued.IsFailure)
        {
            return issued.Error;
        }

        return new IssuedTelegramCode(code, expiresAt);
    }

    /// <summary>
    /// Собирает ответ по уже сохранённому коду.
    /// </summary>
    private TelegramLinkResponse BuildResponse(IssuedTelegramCode issued)
        => new(issued.Code, _telegramBot.BuildDeepLink(issued.Code), issued.ExpiresAt);

    /// <summary>
    /// Конфликт «чат уже привязан».
    /// </summary>
    private static Failure AlreadyLinked()
        => new(Error.Conflict(
            ApiErrorCodes.Notification.TelegramAlreadyLinked,
            ALREADY_LINKED_MESSAGE));

    /// <summary>
    /// Отличает гонку первичного ключа от остальных ошибок сохранения.
    /// </summary>
    private static bool IsAddUniqueViolation(Failure failure)
        => failure.Errors.Any(
            error => error.Code == ApiErrorCodes.ClientTelegramSettings.AddUniqueViolation);

    /// <summary>
    /// Выданный, но ещё не сохранённый код и его срок.
    /// </summary>
    private readonly record struct IssuedTelegramCode(string Code, DateTimeOffset ExpiresAt);
}
