using BarberSearch.Domain.QuickSignIn;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.QuickSignIn;

/// <summary>
/// Доступ к привязкам устройств для входа по 4-значному коду.
/// </summary>
/// <remarks>
/// <para>
/// Репозиторий не открывает и не фиксирует транзакции: их держит <c>IUnitOfWork</c> обработчика,
/// а все вызовы внутри одной операции идут по тому же scoped <c>DbContext</c>. Иначе две
/// параллельные регистрации увидели бы четыре активные строки и оставили шесть.
/// </para>
/// <para>
/// Чтение с блокировкой строки (<c>FOR UPDATE</c>) нужно разблокировке: три параллельные
/// неудачи не должны дать счётчик <c>4</c>. Регистрация сериализуется advisory-блокировкой
/// пользователя, а не строкой, потому что строки может ещё не быть.
/// </para>
/// <para>
/// Своих публичных кодов ошибок у этих операций нет: единственное ограничение, которое может
/// проиграть гонку, — глобальная уникальность <c>device_id</c>, и она возвращается кодом
/// <c>quickSignIn.device.taken</c>.
/// </para>
/// </remarks>
public interface IQuickSignInDeviceRepository
{
    /// <summary>
    /// Привязка по идентификатору устройства без блокировки строки.
    /// </summary>
    /// <param name="deviceId">Идентификатор устройства.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns><c>null</c> — привязки нет.</returns>
    Task<Result<QuickSignInDevice?, Failure>> FindByDeviceIdAsync(
        Guid deviceId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Привязка по идентификатору устройства с блокировкой строки до конца транзакции
    /// (<c>SELECT … FOR UPDATE</c>).
    /// </summary>
    /// <remarks>
    /// Блокировка обязательна для разблокировки и отзыва: без неё параллельные попытки читают
    /// одно и то же значение счётчика, и три одновременные неудачи оставляют <c>1</c>.
    /// </remarks>
    /// <param name="deviceId">Идентификатор устройства.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns><c>null</c> — привязки нет.</returns>
    Task<Result<QuickSignInDevice?, Failure>> FindByDeviceIdForUpdateAsync(
        Guid deviceId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Сколько активных (не отозванных) привязок у пользователя.
    /// </summary>
    /// <param name="userId">Владелец привязок.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<int, Failure>> CountActiveByUserAsync(
        Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Добавляет привязку.
    /// </summary>
    /// <param name="device">Новая привязка.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<UnitResult<Failure>> AddAsync(
        QuickSignInDevice device, CancellationToken cancellationToken = default);

    /// <summary>
    /// Сохраняет изменения привязки.
    /// </summary>
    /// <param name="device">Отслеживаемая привязка.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<UnitResult<Failure>> UpdateAsync(
        QuickSignInDevice device, CancellationToken cancellationToken = default);

    /// <summary>
    /// Отзывает все живые привязки пользователя — при смене пароля.
    /// </summary>
    /// <remarks>
    /// Идемпотентно: пользователь без привязок — успех без изменений. Вызывается в транзакции
    /// смены пароля: ошибка отзыва откатывает и новый хеш, и отзыв refresh-токенов.
    /// </remarks>
    /// <param name="userId">Владелец привязок.</param>
    /// <param name="now">Момент отзыва в UTC.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<UnitResult<Failure>> RevokeAllForUserAsync(
        Guid userId, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Берёт транзакционную advisory-блокировку по пользователю.
    /// </summary>
    /// <remarks>
    /// Сериализует регистрации одного пользователя, чтобы проверка предела активных привязок
    /// не проиграла гонку. Блокировка живёт до конца транзакции <c>IUnitOfWork</c>, поэтому
    /// метод обязан вызываться внутри неё.
    /// </remarks>
    /// <param name="userId">Владелец привязок.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<UnitResult<Failure>> AcquireUserLockAsync(
        Guid userId, CancellationToken cancellationToken = default);
}
