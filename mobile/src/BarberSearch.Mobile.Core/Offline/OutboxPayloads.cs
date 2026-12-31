using BarberSearch.Domain.SupportRequests;

namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Тело операции избранного: желаемое состояние мастера.
/// </summary>
/// <param name="BarberProfileId">Идентификатор профиля мастера.</param>
/// <param name="IsFavorite"><c>true</c> — добавить, <c>false</c> — убрать.</param>
public sealed record FavoriteSetPayload(Guid BarberProfileId, bool IsFavorite);

/// <summary>
/// Тело операции отмены записи.
/// </summary>
/// <param name="BookingId">Идентификатор брони.</param>
public sealed record BookingCancelPayload(Guid BookingId);

/// <summary>
/// Тело операции создания отзыва.
/// </summary>
/// <param name="BookingId">Завершённая бронь, к которой относится отзыв.</param>
/// <param name="Rating">Оценка от 1 до 5.</param>
/// <param name="Text">Комментарий либо <c>null</c>.</param>
public sealed record ReviewCreatePayload(Guid BookingId, int Rating, string? Text);

/// <summary>
/// Тело операции правки отзыва.
/// </summary>
/// <param name="ReviewId">Идентификатор отзыва.</param>
/// <param name="Rating">Новая оценка от 1 до 5.</param>
/// <param name="Text">Новый комментарий либо <c>null</c>.</param>
/// <param name="ExpectedUpdatedAt">
/// Версия отзыва, которую пользователь видел перед правкой, либо <c>null</c> для прежнего
/// безусловного поведения. Поле аддитивно: <c>payload_version</c> остаётся 1.
/// </param>
public sealed record ReviewUpdatePayload(
    Guid ReviewId,
    int Rating,
    string? Text,
    DateTimeOffset? ExpectedUpdatedAt = null);

/// <summary>
/// Тело операции удаления отзыва.
/// </summary>
/// <param name="ReviewId">Идентификатор отзыва.</param>
/// <param name="ExpectedUpdatedAt">
/// Версия удаляемого отзыва, которую пользователь видел, либо <c>null</c> для прежнего
/// безусловного поведения.
/// </param>
public sealed record ReviewDeletePayload(
    Guid ReviewId,
    DateTimeOffset? ExpectedUpdatedAt = null);

/// <summary>
/// Тело сообщения в обращение поддержки.
/// </summary>
/// <remarks>
/// Ключ сообщения <c>clientMessageId</c> хранится в <c>IdempotencyKey</c> строки и в payload
/// не дублируется: два места одного ключа могли бы разойтись.
/// </remarks>
/// <param name="RequestId">Идентификатор обращения.</param>
/// <param name="Body">Текст сообщения.</param>
public sealed record SupportMessageSendPayload(Guid RequestId, string Body);

/// <summary>
/// Тело создания обращения поддержки с первым сообщением.
/// </summary>
/// <remarks>
/// Ключ создания и <c>clientMessageId</c> первого сообщения — одно значение
/// <c>IdempotencyKey</c> строки; в payload оно не дублируется.
/// </remarks>
/// <param name="Topic">Тема обращения.</param>
/// <param name="Message">Текст первого сообщения.</param>
public sealed record SupportRequestCreatePayload(SupportTopic Topic, string Message);

/// <summary>
/// Тело сохранения личных данных профиля.
/// </summary>
/// <remarks>
/// Аватар в payload не входит: движок перед отправкой читает актуальный <c>avatarUrl</c>
/// с сервера, чтобы отложенное сохранение не стёрло фото, загруженное с другого устройства.
/// </remarks>
/// <param name="FirstName">Имя.</param>
/// <param name="LastName">Фамилия.</param>
/// <param name="PhoneNumber">Телефон либо <c>null</c>.</param>
/// <param name="ExpectedUpdatedAt">
/// Версия профиля из прочитанного ответа либо <c>null</c> для прежнего безусловного
/// поведения. Preflight <c>GET users/me</c> подставляет <c>avatarUrl</c>, но версию берёт
/// из этого поля, а не из preflight-ответа.
/// </param>
/// <param name="TelegramUsername">
/// Имя пользователя Telegram: <c>null</c> — не менять, пустая строка — снять, иначе
/// каноническое значение.
/// </param>
/// <param name="MaxUsername">
/// Имя пользователя MAX: <c>null</c> — не менять, пустая строка — снять, иначе
/// каноническое значение.
/// </param>
public sealed record ProfileUpdatePayload(
    string FirstName,
    string LastName,
    string? PhoneNumber,
    DateTimeOffset? ExpectedUpdatedAt = null,
    string? TelegramUsername = null,
    string? MaxUsername = null);

/// <summary>
/// Тело офлайн-создания записи.
/// </summary>
/// <remarks>
/// <para>
/// <paramref name="RequestId"/> и <paramref name="EntityKey"/> строки задают отдельную
/// сущность FIFO для каждой новой заявки: две разные заявки не должны сливаться. В серверный
/// запрос уходят только поля, которые есть в <c>CreateBookingRequest</c>; <paramref name="SlotDate"/>,
/// <paramref name="HairServiceId"/> и снимок названий нужны лишь локально — для инвалидации
/// кэша слотов и pending-карточки. Названия необязательны: старый payload без них показывает
/// разумную подпись, а не сырой идентификатор.
/// </para>
/// </remarks>
/// <param name="RequestId">Клиентский идентификатор заявки для ключа сущности и инвалидации.</param>
/// <param name="BarberProfileId">Идентификатор профиля мастера.</param>
/// <param name="BarberServiceId">Идентификатор строки услуги мастера.</param>
/// <param name="HairServiceId">Идентификатор услуги справочника либо <c>null</c>.</param>
/// <param name="SalonId">Идентификатор салона.</param>
/// <param name="SlotDate">Локальная дата слота в поясе салона.</param>
/// <param name="StartAt">Начало выбранного слота (UTC-инстант).</param>
/// <param name="CustomerNote">Нормализованная заметка клиента либо <c>null</c>.</param>
/// <param name="ExpectedPrice">Цена услуги, которую видел клиент, либо <c>null</c>.</param>
/// <param name="BarberName">Публичное имя мастера для pending-карточки либо <c>null</c>.</param>
/// <param name="ServiceName">Название услуги для pending-карточки либо <c>null</c>.</param>
/// <param name="SalonName">Название салона для pending-карточки либо <c>null</c>.</param>
/// <param name="SalonTimeZoneId">Пояс салона для отображения либо <c>null</c>.</param>
public sealed record CreateBookingPayload(
    Guid RequestId,
    Guid BarberProfileId,
    Guid BarberServiceId,
    Guid? HairServiceId,
    Guid SalonId,
    DateOnly SlotDate,
    DateTimeOffset StartAt,
    string? CustomerNote,
    decimal? ExpectedPrice,
    string? BarberName = null,
    string? ServiceName = null,
    string? SalonName = null,
    string? SalonTimeZoneId = null);

/// <summary>
/// Тело офлайн-переноса записи.
/// </summary>
/// <remarks>
/// Ключ идемпотентности в payload не дублируется: он живёт в строке outbox и уходит в
/// серверный запрос оттуда. <paramref name="SlotDate"/> — локальная дата выбранного слота,
/// нужная для инвалидации кэша слотов переноса.
/// </remarks>
/// <param name="BookingId">Идентификатор переносимой записи.</param>
/// <param name="SlotDate">Локальная дата нового слота в поясе салона.</param>
/// <param name="StartAt">Новое начало визита (UTC-инстант).</param>
/// <param name="ExpectedUpdatedAt">Версия записи, которую видел клиент, либо <c>null</c>.</param>
public sealed record RescheduleBookingPayload(
    Guid BookingId,
    DateOnly SlotDate,
    DateTimeOffset StartAt,
    DateTimeOffset? ExpectedUpdatedAt);
