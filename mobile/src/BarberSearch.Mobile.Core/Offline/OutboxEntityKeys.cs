namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Ключи сущностей очереди: по ним операции выстраиваются в строгий FIFO.
/// </summary>
/// <remarks>
/// Операции одной сущности (например, отмена и отзыв по одной брони, если они когда-нибудь
/// окажутся рядом) не обгоняют друг друга, даже если первая упала с повторяемой ошибкой.
/// Разные сущности независимы. Формат ключа — часть данных очереди, а не API.
/// </remarks>
public static class OutboxEntityKeys
{
    /// <summary>Ключ карточки мастера.</summary>
    /// <param name="barberProfileId">Идентификатор профиля мастера.</param>
    /// <returns>Ключ вида <c>barber:{id}</c>.</returns>
    public static string Barber(Guid barberProfileId) => $"barber:{barberProfileId:D}";

    /// <summary>Ключ записи клиента.</summary>
    /// <param name="bookingId">Идентификатор брони.</param>
    /// <returns>Ключ вида <c>booking:{id}</c>.</returns>
    public static string Booking(Guid bookingId) => $"booking:{bookingId:D}";

    /// <summary>Ключ отзыва.</summary>
    /// <param name="reviewId">Идентификатор отзыва.</param>
    /// <returns>Ключ вида <c>review:{id}</c>.</returns>
    public static string Review(Guid reviewId) => $"review:{reviewId:D}";

    /// <summary>Ключ обращения поддержки.</summary>
    /// <param name="requestId">Идентификатор обращения.</param>
    /// <returns>Ключ вида <c>support:{id}</c>.</returns>
    public static string SupportRequest(Guid requestId) => $"support:{requestId:D}";

    /// <summary>Ключ ещё не созданного обращения поддержки.</summary>
    public const string NewSupportRequest = "support:new";

    /// <summary>Ключ собственного профиля пользователя.</summary>
    public const string Profile = "profile:self";

    /// <summary>Ключ новой офлайн-заявки на запись.</summary>
    /// <param name="requestId">Клиентский идентификатор заявки.</param>
    /// <returns>Ключ вида <c>booking-draft:{id}</c>.</returns>
    /// <remarks>
    /// У каждой новой заявки свой ключ: иначе две разные попытки записаться слились бы в одну
    /// сущность FIFO и блокировали бы друг друга. Подтверждённая запись дальше живёт под
    /// ключом <see cref="Booking"/>.
    /// </remarks>
    public static string BookingDraft(Guid requestId) => $"booking-draft:{requestId:N}";
}
