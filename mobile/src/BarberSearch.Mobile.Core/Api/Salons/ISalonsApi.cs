using BarberSearch.Contracts.BarberProfiles.BarberSchedule;
using BarberSearch.Contracts.Salons.AddSalonBarber;
using BarberSearch.Contracts.Salons.CreateSalon;
using BarberSearch.Contracts.Salons.GetSalonBarbers;
using BarberSearch.Contracts.Salons.UpdateSalonContactInfo;
using BarberSearch.Contracts.Salons.UpdateSalonLocation;
using BarberSearch.Contracts.Salons.UpdateSalonWorkingHours;

namespace BarberSearch.Mobile.Core.Api.Salons;

/// <summary>
/// Салоны в кабинете мастера-владельца: создание, правка адреса, контактов и часов работы,
/// состав мастеров.
/// </summary>
/// <remarks>
/// <para>
/// Отдельный интерфейс, а не методы в <see cref="IBarberSearchApi"/>: публичные чтения витрины
/// ходят на клиент без авторизационного обработчика, а записи салона — от имени барбера, и
/// сервер пускает их только по профилю из токена (<c>BarberOnly</c>) и только владельцу салона.
/// Здесь ровно то, что нужно мобильному разделу «Салоны»: создать салон, поправить его данные
/// и управлять составом мастеров.
/// </para>
/// <para>
/// Салон всегда адресуется идентификатором из маршрута, а владелец берётся из claim, а не из
/// тела: подставить чужой салон запросом нельзя. Путь <c>POST api/v1/salons/own</c> повторяет
/// веб (<c>createOwnSalon</c>) — там та же семантика «салон текущего барбера».
/// </para>
/// <para>
/// Модерации, активации и отклонения салона здесь нет: это админский сценарий, в мобильном
/// кабинете мастера его не показывают. Недельное расписание мастера тоже не тут — слоты
/// считаются по паре (барбер, салон) и живут в <see cref="Barber.IBarberScheduleApi"/>;
/// здесь только рамка салона, которую задаёт владелец.
/// </para>
/// <para>
/// Все записи отвечают <c>204</c> без тела, кроме замены часов работы: её <c>PUT</c> возвращает
/// мастеров, чьи графики вышли за новую рамку, и клиент показывает их владельцу текстом.
/// Идентификатор салона или профиля остальные записи не возвращают — клиент знает его заранее,
/// а после успеха экран перечитывает данные сам. Тело уходит через
/// <see cref="ApiJson.Options"/>: сервер пишет и принимает camelCase, перечисления — строками.
/// <c>X-CSRF-TOKEN</c> не отправляется: клиент Bearer, а не cookie.
/// </para>
/// </remarks>
public interface ISalonsApi
{
    /// <summary>
    /// Создаёт салон от имени барбера из токена.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Публичный (listed) салон уходит на проверку и получает
    /// <c>SalonModerationStatus.Pending</c>; скрытое место создаётся сразу активным.
    /// Первый салон профиля сервер делает основным сам — клиент за это не отвечает.
    /// </para>
    /// <para>
    /// <c>X-CSRF-TOKEN</c> не отправляется: клиент Bearer, а не cookie.
    /// </para>
    /// </remarks>
    /// <param name="request">Данные салона; обязательность и формат проверяет домен.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Идентификатор созданного салона из ответа <c>201 Created</c>.</returns>
    /// <exception cref="BarberSearchApiException">API ответил ошибкой.</exception>
    /// <exception cref="InvalidOperationException">
    /// Ответ <c>201</c> пришёл без идентификатора — контракт нарушен.
    /// </exception>
    Task<Guid> CreateOwnAsync(
        CreateSalonRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Меняет адрес и координаты салона.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Тело заменяет адрес целиком, а не сливается с прежним: карточка отправляет все поля,
    /// включая широту и долготу. Координаты уходят как есть — интерактивной карты на телефоне
    /// нет, а <c>0, 0</c> вместо реальной точки сломало бы поиск «на карте».
    /// </para>
    /// <para>
    /// Успех — <c>204</c> без тела. Ошибки: <c>400</c> — поля отклонены доменом (например,
    /// пустой город), <c>403</c> — салон чужой, <c>404</c> — салон недоступен.
    /// </para>
    /// </remarks>
    /// <param name="salonId">Идентификатор правимого салона.</param>
    /// <param name="request">Новый адрес, город, страна, часовой пояс и координаты.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <exception cref="BarberSearchApiException">Салон чужой, поля отклонены или API ответил ошибкой.</exception>
    Task UpdateLocationAsync(
        Guid salonId,
        UpdateSalonLocationRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Меняет контактные данные салона — телефон и сайт.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Отдельный <c>PUT</c>, а не часть адреса: в вебе это две кнопки, и сервер меняет две
    /// независимые группы полей. Оба поля nullable, поэтому <c>null</c> стирает контакт, а
    /// пустая строка от него не отличается.
    /// </para>
    /// <para>
    /// Название салона здесь не меняется — это другой сценарий. Успех — <c>204</c>.
    /// </para>
    /// </remarks>
    /// <param name="salonId">Идентификатор правимого салона.</param>
    /// <param name="request">Телефон и сайт; <c>null</c> стирает контакт.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <exception cref="BarberSearchApiException">Салон чужой, поля отклонены или API ответил ошибкой.</exception>
    Task UpdateContactInfoAsync(
        Guid salonId,
        UpdateSalonContactInfoRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Читает часы работы салона — рамку, в которую должны попадать графики мастеров.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Пустой список — законный ответ «часы не заданы»: ограничений нет, и владельцу
    /// показывают форму с шаблоном, а не прячут секцию. Семь дней приходят в порядке
    /// Monday..Sunday, поэтому клиент их не сортирует. Время — локальное время салона,
    /// а не UTC: в пояс телефона его не пересчитывают.
    /// </para>
    /// <para>
    /// Чтение открыто и анонимно, как каталог, но мобильная правка вызывает его только для
    /// своего салона: рамка нужна владельцу, который её задаёт.
    /// </para>
    /// </remarks>
    /// <param name="salonId">Идентификатор салона.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Семь дней недельного шаблона; пустой список, если часы не заданы.</returns>
    /// <exception cref="BarberSearchApiException">Салон не найден или API ответил ошибкой.</exception>
    /// <exception cref="InvalidOperationException">
    /// Тело ответа не содержит <c>workingHours</c> — контракт нарушен.
    /// </exception>
    Task<IReadOnlyList<BarberScheduleDayResponse>> GetWorkingHoursAsync(
        Guid salonId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Заменяет часы работы салона целиком — ровно семь дней недели.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Сервер не отказывает графикам мастеров, вышедшим за новую рамку: он возвращает их
    /// список, и экран показывает имена и дни текстом — владелец сам решает, кого просить
    /// поправить график. Для выходного дня время пары — <see cref="TimeOnly.MinValue"/>:
    /// сервер его не смотрит.
    /// </para>
    /// <para>
    /// Ошибки: <c>400</c> — не семь дней, повтор дня или конец не позже начала, <c>403</c> —
    /// салон чужой, <c>404</c> — салон не найден. Тело ответа — <c>{ affected: [...] }</c>.
    /// </para>
    /// </remarks>
    /// <param name="salonId">Идентификатор салона.</param>
    /// <param name="request">Семь дней недельного шаблона.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Мастера, чьи графики вышли за новую рамку; пустой список — все внутри неё.</returns>
    /// <exception cref="BarberSearchApiException">
    /// Салон чужой или не найден, дни отклонены или API ответил ошибкой.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// В ответе нет поля <c>affected</c> — контракт нарушен.
    /// </exception>
    Task<IReadOnlyList<SalonHoursViolationResponse>> UpdateWorkingHoursAsync(
        Guid salonId,
        UpdateSalonWorkingHoursRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Снимает часы работы салона: рамки снова нет.
    /// </summary>
    /// <remarks>
    /// Графики мастеров не меняются, а ограничение с них снимается. Повторное снятие
    /// успешно: ноль строк и есть «не задано». Успех — <c>204</c> без тела.
    /// </remarks>
    /// <param name="salonId">Идентификатор салона.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <exception cref="BarberSearchApiException">Салон чужой или не найден, API ответил ошибкой.</exception>
    Task ClearWorkingHoursAsync(
        Guid salonId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Читает мастеров, прикреплённых к салону.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Ответ — все привязки, включая выключенные профили и неподтверждённых мастеров:
    /// владелец управляет составом и до публикации, поэтому фильтра по статусу нет. Порядок —
    /// серверный, пагинации нет: это список экрана, а не пейджер.
    /// </para>
    /// <para>
    /// Пустой массив — законный ответ «в салоне ещё нет мастеров», и клиент отдаёт пустой
    /// список; <c>null</c> в теле считается потерей контракта и падает исключением.
    /// <see cref="SalonBarberResponse.UserId"/> нужен экрану, чтобы отличить владельца салона:
    /// владение — это связь <c>Salon.OwnerUserId</c>, а не признак в привязке.
    /// </para>
    /// </remarks>
    /// <param name="salonId">Идентификатор салона.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Прикреплённые мастера в порядке сервера; пустой список, если их нет.</returns>
    /// <exception cref="BarberSearchApiException">Салон чужой или API ответил ошибкой.</exception>
    /// <exception cref="InvalidOperationException">Тело ответа не JSON-массив — контракт нарушен.</exception>
    Task<IReadOnlyList<SalonBarberResponse>> GetBarbersAsync(
        Guid salonId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Ищет активных мастеров, ещё не прикреплённых к салону, по имени или email.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Это подсказка формы, а не список: сервер возвращает не больше десяти строк и не
    /// пагинирует. Уже прикреплённые профили не приходят — иначе мастер попал бы в кандидаты
    /// к самому себе.
    /// </para>
    /// <para>
    /// Параметр <c>search</c> добавляется только для непустой строки; <c>null</c>, пустая и
    /// пробельная строка уходят запросом без параметра, и короткий запрос сервер не увидит.
    /// Значение не обрезается: строку готовит экран, а <see cref="Uri.EscapeDataString"/>
    /// защищает пробелы и знаки вроде <c>&amp;</c>. Строка короче трёх или длиннее ста
    /// символов — <c>400</c> с кодом <c>salon.barbers.search.tooShort</c> /
    /// <c>salon.barbers.search.tooLong</c>; экран показывает подсказку, а не ошибку.
    /// </para>
    /// </remarks>
    /// <param name="salonId">Идентификатор салона.</param>
    /// <param name="search">Имя или email мастера; <c>null</c> или пробелы — без параметра.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Найденные кандидаты в порядке сервера; пустой список, если никто не подошёл.</returns>
    /// <exception cref="BarberSearchApiException">Салон чужой, строка поиска отклонена или API ответил ошибкой.</exception>
    /// <exception cref="InvalidOperationException">Тело ответа не JSON-массив — контракт нарушен.</exception>
    Task<IReadOnlyList<SalonBarberResponse>> SearchBarberCandidatesAsync(
        Guid salonId,
        string? search,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Прикрепляет мастера к салону, создавая привязку «барбер — салон».
    /// </summary>
    /// <remarks>
    /// <para>
    /// Прикрепляется именно профиль мастера: салон берётся из маршрута, поэтому подменить его
    /// телом нельзя. Профиль должен существовать (<c>404</c>) и быть активным (<c>409</c>
    /// <c>salon.barbers.inactive</c>); повторная привязка — <c>409</c>
    /// <c>barberProfile.addSalon.duplicate</c>. Первый салон профиля сервер делает основным сам.
    /// </para>
    /// <para>
    /// Успех — <c>204</c>, идентификатор привязки не возвращается: экран перечитывает состав.
    /// </para>
    /// </remarks>
    /// <param name="salonId">Идентификатор салона.</param>
    /// <param name="barberProfileId">Профиль прикрепляемого мастера.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <exception cref="BarberSearchApiException">
    /// Салон чужой, профиль не найден, уже привязан или выключен.
    /// </exception>
    Task AddBarberAsync(
        Guid salonId,
        Guid barberProfileId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Прикрепляет мастера к салону по email учётной записи.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Отдельный маршрут от <see cref="AddBarberAsync"/>: поиск кандидатов отдаёт только
    /// пользователей с уже существующим профилем мастера, а здесь сервер находит учётную
    /// запись по email и, если профиля ещё нет, создаёт минимальный профиль сам. Поэтому
    /// владелец может добавить мастера, который прошёл модерацию роли, но не заполнил
    /// публичную карточку.
    /// </para>
    /// <para>
    /// Успех — <c>204</c> без тела: клиент перечитывает состав. Ошибки: <c>400</c>
    /// <c>salon.barbers.email.invalid</c> — сервер не признал адрес; <c>404</c>
    /// <c>salon.notFound</c> — салон недоступен; <c>404</c>
    /// <c>salon.barbers.email.notFound</c> — учётной записи нет; <c>409</c>
    /// <c>salon.barbers.notBarber</c> — пользователь не мастер; <c>409</c>
    /// <c>salon.barbers.accountInactive</c> — учётная запись выключена; <c>409</c>
    /// <c>salon.barbers.inactive</c> — выключен профиль мастера; <c>409</c>
    /// <c>barberProfile.addSalon.duplicate</c> — уже работает в салоне; <c>403</c>
    /// <c>auth.forbidden</c> — салон чужой.
    /// </para>
    /// </remarks>
    /// <param name="salonId">Идентификатор салона.</param>
    /// <param name="email">Почта учётной записи мастера; строку готовит экран.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <exception cref="BarberSearchApiException">
    /// Салон чужой или не найден, адрес отклонён, пользователь не найден или не мастер.
    /// </exception>
    Task AddBarberByEmailAsync(
        Guid salonId,
        string email,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Открепляет мастера от салона: убирает привязку и расписание пары.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Мастер адресуется двумя идентификаторами: салон из маршрута, профиль из хвоста пути.
    /// Владельца салона убрать нельзя — <c>409</c> <c>salon.barbers.owner</c>: иначе салон
    /// остался бы без ответственного. Отсутствующая привязка — <c>404</c>
    /// <c>barberProfile.removeSalon.notFound</c>.
    /// </para>
    /// <para>
    /// Расписание пары (барбер, салон) уходит вместе с привязкой, а прошлые записи клиентов
    /// остаются историей. Успех — <c>204</c>.
    /// </para>
    /// </remarks>
    /// <param name="salonId">Идентификатор салона.</param>
    /// <param name="barberProfileId">Профиль открепляемого мастера.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <exception cref="BarberSearchApiException">
    /// Салон чужой, привязка не найдена или мастер — владелец салона.
    /// </exception>
    Task RemoveBarberAsync(
        Guid salonId,
        Guid barberProfileId,
        CancellationToken cancellationToken = default);
}
