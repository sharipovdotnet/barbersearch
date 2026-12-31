using BarberSearch.Domain.BarberProfiles.Enums;

namespace BarberSearch.Contracts.BarberProfiles.GetBarberProfile;

/// <summary>
/// Карточка барбера для клиента: профиль, услуги, салоны и специализации.
/// </summary>
/// <remarks>
/// Доменный агрегат наружу не сериализуется: у дочерних сущностей есть навигация
/// на профиль, и сериализация замкнула бы граф в цикл. Все вложенные коллекции —
/// отдельные response-записи без обратных ссылок.
/// </remarks>
/// <param name="Id">Идентификатор профиля барбера.</param>
/// <param name="UserId">Идентификатор пользователя-владельца профиля.</param>
/// <param name="AvatarUrl">
/// Аватар владельца профиля либо <c>null</c>, если аватар не загружен <b>или скрыт
/// администратором</b>. Публичная карточка и собственная карточка кабинета получают поле
/// одинаково: форма контракта не меняется, меняется только значение у скрытого фото.
/// </param>
/// <param name="DisplayName">Отображаемое имя мастера.</param>
/// <param name="Grade">Грейд барбера.</param>
/// <param name="Bio">Короткое описание о себе.</param>
/// <param name="YearsOfExperience">Стаж в годах.</param>
/// <param name="Languages">Языки общения.</param>
/// <param name="CertificatesAndTraining">Сертификаты и обучение.</param>
/// <param name="Rating">Средний рейтинг в шкале 1.00..5.00 либо <c>null</c>, если отзывов нет.</param>
/// <param name="ReviewsCount">Количество опубликованных отзывов.</param>
/// <param name="Achievements">Достижения мастера.</param>
/// <param name="PaymentMethods">Способы оплаты.</param>
/// <param name="CommunicationFormat">Предпочтительный формат общения.</param>
/// <param name="Goodies">Комфорт в кресле.</param>
/// <param name="LatePolicy">Правило опозданий.</param>
/// <param name="IsActive">Активен ли профиль.</param>
/// <param name="IsVerified">Подтверждён ли профиль администратором.</param>
/// <param name="Services">Активные услуги барбера с ценами и длительностью.</param>
/// <param name="Salons">Активные салоны барбера вместе с расписанием пары (барбер, салон).</param>
/// <param name="Specializations">Специализации барбера из справочника.</param>
/// <param name="AdditionalServices">Дополнительные услуги, которые барбер заполнил сам.</param>
/// <param name="Photos">
/// Фотографии портфолио. Публичный ответ содержит только видимые (<c>IsPublished &amp;&amp;
/// !IsBlocked</c>) и упорядочен по <c>SortOrder</c>, затем по <c>CreatedAt</c>; собственный
/// ответ кабинета — все фотографии с обоими флагами.
/// </param>
/// <param name="BufferMinutes">
/// Перерыв между клиентами в минутах: операционная настройка мастера, которая сдвигает
/// следующий доступный старт. В длительность визита и в <c>Booking.EndAt</c> не входит,
/// поэтому отдаётся и публичной карточкой — это не персональные данные, а параметр
/// расчёта слотов.
/// </param>
/// <param name="PhoneNumber">
/// Рабочий телефон мастера в каноническом виде <c>+7XXXXXXXXXX</c> либо <c>null</c>, если он
/// не задан (legacy-профиль). Это телефон, по которому клиент может связаться с мастером;
/// личный телефон аккаунта (<c>User.PhoneNumber</c>) сюда не попадает. Поле отдаётся и
/// публичной карточкой, поэтому клиенты могут его видеть.
/// </param>
/// <param name="TelegramUsername">
/// Имя Telegram мастера в каноническом виде либо <c>null</c>, если имя не задано. Имя
/// публичное: оно приходит и в публичной карточке, и в собственной карточке кабинета,
/// чтобы клиент мог написать мастеру. Это адрес доставки, а не доказательство владения.
/// </param>
/// <param name="IsTelegramUsernameVerified">
/// Подтверждено ли владение именем Telegram через бота: флаг сообщает, что владелец профиля
/// прошёл подтверждение. <c>false</c> и тогда, когда имени нет; смена имени сбрасывает флаг.
/// </param>
/// <param name="MaxUsername">
/// Имя MAX мастера в каноническом виде либо <c>null</c>, если имя не задано. Имя публичное:
/// оно приходит и в публичной карточке, и в собственной карточке кабинета, чтобы клиент мог
/// написать мастеру. Подтверждения владения у имени MAX нет.
/// </param>
public record BarberProfileResponse(
    Guid Id,
    Guid UserId,
    string? AvatarUrl,
    string DisplayName,
    Grade Grade,
    string? Bio,
    int YearsOfExperience,
    IReadOnlyList<Language> Languages,
    IReadOnlyList<string> CertificatesAndTraining,
    decimal? Rating,
    int ReviewsCount,
    IReadOnlyList<string> Achievements,
    IReadOnlyList<PaymentMethod> PaymentMethods,
    IReadOnlyList<string> CommunicationFormat,
    IReadOnlyList<string> Goodies,
    string LatePolicy,
    bool IsActive,
    bool IsVerified,
    IReadOnlyList<BarberProfileServiceResponse> Services,
    IReadOnlyList<BarberProfileSalonResponse> Salons,
    IReadOnlyList<BarberProfileSpecializationResponse> Specializations,
    IReadOnlyList<string> AdditionalServices,
    IReadOnlyList<BarberProfilePhotoResponse> Photos,
    int BufferMinutes,
    string? PhoneNumber,
    string? TelegramUsername,
    bool IsTelegramUsernameVerified,
    string? MaxUsername);
