using BarberSearch.Contracts.Notifications.CreateTelegramLink;

namespace BarberSearch.Mobile.Core.Api.Telegram;

/// <summary>
/// Привязка Telegram-чата: состояние, одноразовый код и отвязка.
/// </summary>
/// <remarks>
/// <para>
/// Порт общий для клиента и мастера: экран и <c>TelegramLinkViewModel</c> не знают, чей это
/// кабинет, и работают с одним состоянием. У клиента это контракт
/// <c>api/v1/users/me/telegram</c> (<see cref="Account.IClientTelegramApi"/>), у мастера —
/// уже существующие настройки напоминаний и их точки привязки
/// (<see cref="Barber.IBarberNotificationsApi"/>).
/// </para>
/// <para>
/// Идентификатор чата наружу не отдаётся ни в одном ответе: экрану достаточно
/// <see cref="TelegramLinkState.TelegramLinked"/> и момента привязки.
/// </para>
/// </remarks>
public interface ITelegramLinkApi
{
    /// <summary>
    /// Читает состояние привязки Telegram.
    /// </summary>
    /// <remarks>
    /// У клиента отсутствие строки настроек — не ошибка: сервер отвечает значениями по
    /// умолчанию. <see cref="TelegramLinkState.BotConfigured"/> и
    /// <see cref="TelegramLinkState.NotificationsEnabled"/> говорят, можно ли предлагать
    /// подключение прямо сейчас.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Текущее состояние привязки.</returns>
    /// <exception cref="BarberSearchApiException">API ответил ошибкой.</exception>
    Task<TelegramLinkState> GetStateAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Выдаёт одноразовый код привязки и готовую ссылку на бота.
    /// </summary>
    /// <remarks>
    /// Уже привязанный чат — <c>409 notification.telegram.alreadyLinked</c>, ненастроенный
    /// бот — <c>409 notification.telegram.notConfigured</c>. Код живёт 10 минут, и кэшировать
    /// ответ дольше нельзя.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Код, deep link и срок действия кода.</returns>
    /// <exception cref="BarberSearchApiException">Чат уже привязан, бот не настроен или API ответил ошибкой.</exception>
    Task<TelegramLinkResponse> CreateLinkAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Отвязывает чат Telegram.
    /// </summary>
    /// <remarks>
    /// Идемпотентно: отсутствие привязки — успех. Успех — <c>204</c>.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <exception cref="BarberSearchApiException">API ответил ошибкой.</exception>
    Task UnlinkAsync(CancellationToken cancellationToken = default);
}
