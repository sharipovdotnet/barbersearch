using BarberSearch.Domain.TelegramNotifications;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.TelegramNotifications;

/// <summary>
/// Доступ к агрегату <see cref="ClientTelegramSettings"/>: чтение, создание и сохранение.
/// </summary>
/// <remarks>
/// Ключ агрегата — <c>user_id</c>, поэтому «получить настройки пользователя» возвращает либо
/// строку, либо <c>null</c>: отсутствие настроек — нормальное состояние, строка создаётся
/// Application при первом запросе кода привязки, а не при чтении статуса.
/// </remarks>
public interface IClientTelegramSettingsRepository
{
    /// <summary>
    /// Настройки клиента или <c>null</c>, если их ещё нет. Сущность отслеживается контекстом.
    /// </summary>
    /// <param name="userId">Владелец настроек.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<ClientTelegramSettings?, Failure>> FindByUserIdAsync(
        Guid userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Настройки по хешу одноразового кода привязки — вход вебхука бота.
    /// </summary>
    /// <remarks>
    /// Возвращает <c>null</c>, если код неизвестен или уже истёк: срок сравнивается с текущим
    /// моментом внутри реализации, чтобы вебхук не делал вторую проверку.
    /// </remarks>
    /// <param name="codeHash">SHA-256 кода в hex, нижний регистр.</param>
    /// <param name="now">Текущий момент UTC.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<ClientTelegramSettings?, Failure>> FindByTelegramLinkCodeHashAsync(
        string codeHash,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Добавляет настройки по умолчанию.
    /// </summary>
    /// <param name="settings">Новые настройки.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<UnitResult<Failure>> AddAsync(
        ClientTelegramSettings settings,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Сохраняет изменения настроек (привязка чата, код привязки).
    /// </summary>
    /// <param name="settings">Отслеживаемая сущность.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<UnitResult<Failure>> UpdateAsync(
        ClientTelegramSettings settings,
        CancellationToken cancellationToken = default);
}
