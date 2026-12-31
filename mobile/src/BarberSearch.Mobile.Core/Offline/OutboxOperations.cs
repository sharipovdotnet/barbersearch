using System.Text.Json;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Mobile.Core.Api;

namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Фабрика запросов outbox: единственное место, где собираются вид, ключ сущности и payload.
/// </summary>
/// <remarks>
/// Экраны не собирают JSON руками: поле контракта и ключ сущности задаются рядом с видом
/// операции, поэтому новый экран не может перепутать формат или ключ FIFO. Ключ
/// идемпотентности здесь не задаётся — его создаёт <see cref="IOutbox"/> один раз при постановке.
/// </remarks>
public static class OutboxOperations
{
    /// <summary>
    /// Добавляет мастера в избранное или убирает его оттуда.
    /// </summary>
    /// <param name="barberProfileId">Идентификатор профиля мастера.</param>
    /// <param name="isFavorite">Желаемое состояние.</param>
    /// <returns>Запрос для <see cref="IOutbox.EnqueueAsync"/>.</returns>
    public static OutboxEnqueueRequest SetFavorite(Guid barberProfileId, bool isFavorite) =>
        new(
            OutboxOperationKind.FavoriteSet,
            OutboxEntityKeys.Barber(barberProfileId),
            Serialize(new FavoriteSetPayload(barberProfileId, isFavorite)));

    /// <summary>
    /// Отменяет запись клиента.
    /// </summary>
    /// <param name="bookingId">Идентификатор брони.</param>
    /// <returns>Запрос для <see cref="IOutbox.EnqueueAsync"/>.</returns>
    public static OutboxEnqueueRequest CancelBooking(Guid bookingId) =>
        new(
            OutboxOperationKind.BookingCancel,
            OutboxEntityKeys.Booking(bookingId),
            Serialize(new BookingCancelPayload(bookingId)));

    /// <summary>
    /// Создаёт отзыв о завершённом визите.
    /// </summary>
    /// <param name="bookingId">Идентификатор завершённой брони.</param>
    /// <param name="rating">Оценка от 1 до 5.</param>
    /// <param name="text">Комментарий либо <c>null</c>.</param>
    /// <returns>Запрос для <see cref="IOutbox.EnqueueAsync"/>.</returns>
    public static OutboxEnqueueRequest CreateReview(Guid bookingId, int rating, string? text) =>
        new(
            OutboxOperationKind.ReviewCreate,
            OutboxEntityKeys.Booking(bookingId),
            Serialize(new ReviewCreatePayload(bookingId, rating, text)));

    /// <summary>
    /// Меняет оценку и текст отзыва.
    /// </summary>
    /// <param name="reviewId">Идентификатор отзыва.</param>
    /// <param name="rating">Новая оценка от 1 до 5.</param>
    /// <param name="text">Новый комментарий либо <c>null</c>.</param>
    /// <param name="expectedUpdatedAt">Версия отзыва, которую пользователь видел, либо <c>null</c>.</param>
    /// <returns>Запрос для <see cref="IOutbox.EnqueueAsync"/>.</returns>
    public static OutboxEnqueueRequest UpdateReview(
        Guid reviewId,
        int rating,
        string? text,
        DateTimeOffset? expectedUpdatedAt = null) =>
        new(
            OutboxOperationKind.ReviewUpdate,
            OutboxEntityKeys.Review(reviewId),
            Serialize(new ReviewUpdatePayload(reviewId, rating, text, expectedUpdatedAt)));

    /// <summary>
    /// Удаляет отзыв.
    /// </summary>
    /// <param name="reviewId">Идентификатор отзыва.</param>
    /// <param name="expectedUpdatedAt">Версия отзыва, которую пользователь видел, либо <c>null</c>.</param>
    /// <returns>Запрос для <see cref="IOutbox.EnqueueAsync"/>.</returns>
    public static OutboxEnqueueRequest DeleteReview(
        Guid reviewId,
        DateTimeOffset? expectedUpdatedAt = null) =>
        new(
            OutboxOperationKind.ReviewDelete,
            OutboxEntityKeys.Review(reviewId),
            Serialize(new ReviewDeletePayload(reviewId, expectedUpdatedAt)));

    /// <summary>
    /// Отправляет сообщение в активное обращение поддержки.
    /// </summary>
    /// <param name="requestId">Идентификатор обращения.</param>
    /// <param name="body">Текст сообщения.</param>
    /// <returns>Запрос для <see cref="IOutbox.EnqueueAsync"/>.</returns>
    public static OutboxEnqueueRequest SendSupportMessage(Guid requestId, string body) =>
        new(
            OutboxOperationKind.SupportMessageSend,
            OutboxEntityKeys.SupportRequest(requestId),
            Serialize(new SupportMessageSendPayload(requestId, body)));

    /// <summary>
    /// Создаёт обращение поддержки с первым сообщением.
    /// </summary>
    /// <param name="topic">Тема обращения.</param>
    /// <param name="message">Текст первого сообщения.</param>
    /// <returns>Запрос для <see cref="IOutbox.EnqueueAsync"/>.</returns>
    public static OutboxEnqueueRequest CreateSupportRequest(SupportTopic topic, string message) =>
        new(
            OutboxOperationKind.SupportRequestCreate,
            OutboxEntityKeys.NewSupportRequest,
            Serialize(new SupportRequestCreatePayload(topic, message)));

    /// <summary>
    /// Сохраняет имя, фамилию, телефон и имена пользователя Telegram и MAX.
    /// </summary>
    /// <param name="firstName">Имя.</param>
    /// <param name="lastName">Фамилия.</param>
    /// <param name="phoneNumber">Телефон либо <c>null</c>.</param>
    /// <param name="expectedUpdatedAt">Версия профиля, которую пользователь видел, либо <c>null</c>.</param>
    /// <param name="telegramUsername">Имя Telegram: <c>null</c> — не менять, пустая строка — снять.</param>
    /// <param name="maxUsername">Имя MAX: <c>null</c> — не менять, пустая строка — снять.</param>
    /// <returns>Запрос для <see cref="IOutbox.EnqueueAsync"/>.</returns>
    public static OutboxEnqueueRequest UpdateProfile(
        string firstName,
        string lastName,
        string? phoneNumber,
        DateTimeOffset? expectedUpdatedAt = null,
        string? telegramUsername = null,
        string? maxUsername = null) =>
        new(
            OutboxOperationKind.ProfileUpdate,
            OutboxEntityKeys.Profile,
            Serialize(new ProfileUpdatePayload(
                firstName,
                lastName,
                phoneNumber,
                expectedUpdatedAt,
                telegramUsername,
                maxUsername)));

    /// <summary>
    /// Создаёт офлайн-заявку на запись с ценой выбранной услуги.
    /// </summary>
    /// <remarks>
    /// <paramref name="expectedPrice"/> — цена, которую человек видел при выборе слота:
    /// сервер сверит её в момент фактической отправки и вернёт <c>booking.create.priceChanged</c>,
    /// если прайс успел измениться. Идентификатор заявки создаётся здесь и не меняется при
    /// разрешении конфликта: ключ строки также сохраняется хранилищем.
    /// </remarks>
    /// <param name="barberProfileId">Идентификатор профиля мастера.</param>
    /// <param name="barberServiceId">Идентификатор услуги мастера.</param>
    /// <param name="hairServiceId">Идентификатор услуги справочника либо <c>null</c>.</param>
    /// <param name="salonId">Идентификатор салона.</param>
    /// <param name="slotDate">Локальная дата выбранного слота.</param>
    /// <param name="startAt">Начало выбранного слота.</param>
    /// <param name="customerNote">Заметка клиента либо <c>null</c>.</param>
    /// <param name="expectedPrice">Цена выбранной услуги либо <c>null</c>.</param>
    /// <param name="barberName">Публичное имя мастера для локальной карточки.</param>
    /// <param name="serviceName">Название услуги для локальной карточки.</param>
    /// <param name="salonName">Название салона для локальной карточки.</param>
    /// <param name="salonTimeZoneId">Пояс салона для локальной карточки.</param>
    /// <returns>Запрос для <see cref="IOutbox.EnqueueAsync"/>.</returns>
    public static OutboxEnqueueRequest CreateBooking(
        Guid barberProfileId,
        Guid barberServiceId,
        Guid? hairServiceId,
        Guid salonId,
        DateOnly slotDate,
        DateTimeOffset startAt,
        string? customerNote,
        decimal? expectedPrice,
        string? barberName = null,
        string? serviceName = null,
        string? salonName = null,
        string? salonTimeZoneId = null)
    {
        var requestId = Guid.NewGuid();

        return new(
            OutboxOperationKind.CreateBooking,
            OutboxEntityKeys.BookingDraft(requestId),
            Serialize(new CreateBookingPayload(
                requestId,
                barberProfileId,
                barberServiceId,
                hairServiceId,
                salonId,
                slotDate,
                startAt,
                customerNote,
                expectedPrice,
                barberName,
                serviceName,
                salonName,
                salonTimeZoneId)));
    }

    /// <summary>
    /// Создаёт офлайн-заявку на перенос записи.
    /// </summary>
    /// <remarks>
    /// Перенос живёт под ключом существующей записи, поэтому FIFO с отменой сохраняется:
    /// перенос не обгонит уже стоящую в очереди операцию той же брони.
    /// </remarks>
    /// <param name="bookingId">Идентификатор переносимой записи.</param>
    /// <param name="slotDate">Локальная дата нового слота.</param>
    /// <param name="startAt">Новое начало визита.</param>
    /// <param name="expectedUpdatedAt">Версия записи, которую видел клиент, либо <c>null</c>.</param>
    /// <returns>Запрос для <see cref="IOutbox.EnqueueAsync"/>.</returns>
    public static OutboxEnqueueRequest RescheduleBooking(
        Guid bookingId,
        DateOnly slotDate,
        DateTimeOffset startAt,
        DateTimeOffset? expectedUpdatedAt) =>
        new(
            OutboxOperationKind.RescheduleBooking,
            OutboxEntityKeys.Booking(bookingId),
            Serialize(new RescheduleBookingPayload(bookingId, slotDate, startAt, expectedUpdatedAt)));

    /// <summary>
    /// Пишет payload теми же настройками, что и остальные запросы API.
    /// </summary>
    /// <typeparam name="T">Тип записи payload.</typeparam>
    /// <param name="payload">Запись payload.</param>
    /// <returns>JSON строки.</returns>
    private static string Serialize<T>(T payload) =>
        JsonSerializer.Serialize(payload, ApiJson.Options);
}
