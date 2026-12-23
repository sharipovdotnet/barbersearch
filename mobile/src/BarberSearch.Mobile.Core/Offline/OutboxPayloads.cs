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
public sealed record ProfileUpdatePayload(
    string FirstName,
    string LastName,
    string? PhoneNumber,
    DateTimeOffset? ExpectedUpdatedAt = null);
