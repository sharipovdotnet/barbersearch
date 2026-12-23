using BarberSearch.Domain.Bookings;

namespace BarberSearch.Contracts.Bookings.GetBookings;

/// <summary>
/// Бронь в списке пользователя или администратора.
/// </summary>
/// <remarks>
/// Доменная сущность наружу не отдаётся: в ответе только поля брони и идентификаторы
/// связанных агрегатов, без навигаций и циклических графов.
/// </remarks>
/// <param name="Id">Идентификатор брони.</param>
/// <param name="UserId">
/// Идентификатор клиента; <c>null</c> — бронь создана барбером для гостя (walk-in).
/// </param>
/// <param name="BarberProfileId">Идентификатор профиля барбера.</param>
/// <param name="BarberServiceId">Идентификатор услуги барбера (<c>barber_services.id</c>).</param>
/// <param name="SalonId">Идентификатор салона.</param>
/// <param name="StartAt">Начало брони в UTC.</param>
/// <param name="EndAt">Окончание брони в UTC.</param>
/// <param name="Price">Цена брони.</param>
/// <param name="Status">Текущий статус брони.</param>
/// <param name="IdempotencyKey">Ключ идемпотентности создания.</param>
/// <param name="CustomerNote">Заметка клиента.</param>
/// <param name="BarberNote">Заметка барбера.</param>
/// <param name="CancellationReason">
/// Причина отмены, оставленная барбером; <c>null</c> — причина не указана
/// (отмена клиентом или запись старше среза).
/// </param>
/// <param name="CreatedAt">Когда бронь создана.</param>
/// <param name="HasReview">
/// По брони уже оставлен отзыв (в любом статусе модерации). Кабинет скрывает
/// «Оставить отзыв» и показывает «Отзыв отправлен»; удаление отзыва снова делает
/// флаг <c>false</c>, потому что уникальный индекс освобождается.
/// </param>
/// <param name="BarberPhoneNumber">
/// Рабочий телефон мастера из его профиля (<c>barber_profiles.phone_number</c>, канонический
/// <c>+7XXXXXXXXXX</c>) — тот же, что в публичной карточке. <c>null</c> — номер не заполнен
/// (legacy-профиль) или строка профиля удалена. Поле дублируется в закрытом списке
/// <c>GET api/bookings</c>, чтобы карточка записи показывала звонок, не дожидаясь отдельного
/// чтения карточки мастера; личный телефон аккаунта (<c>users.phone_number</c>) сюда не попадает.
/// </param>
/// <param name="UpdatedAt">
/// Версия брони — момент последнего изменения; нужна клиенту для
/// <c>expectedUpdatedAt</c> переноса. Старые снимки без поля дают <c>default</c>.
/// </param>
public record BookingResponse(
    Guid Id,
    Guid? UserId,
    Guid BarberProfileId,
    Guid BarberServiceId,
    Guid SalonId,
    DateTimeOffset StartAt,
    DateTimeOffset EndAt,
    decimal Price,
    BookingStatus Status,
    string IdempotencyKey,
    string? CustomerNote,
    string? BarberNote,
    string? CancellationReason,
    DateTimeOffset CreatedAt,
    bool HasReview,
    string? BarberPhoneNumber = null,
    DateTimeOffset UpdatedAt = default);
