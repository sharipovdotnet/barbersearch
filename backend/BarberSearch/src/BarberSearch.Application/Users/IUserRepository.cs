using BarberSearch.Application.Photos.Admin;
using BarberSearch.Application.Users.Admin;
using BarberSearch.Contracts.Admin;
using BarberSearch.Contracts.BarberClients;
using BarberSearch.Contracts.Users.Admin;
using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Domain.Users;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.Users;

/// <summary>
/// Доступ к агрегату <see cref="User"/>: чтение и запись.
/// </summary>
/// <remarks>
/// Абстракция живёт в Application, реализация — в Infrastructure (PostgreSQL).
/// Отсутствие записи — это <c>Error.NotFound</c>, а не <c>null</c>;
/// ошибки ограничений БД приходят как <c>Error.Conflict</c> / <c>Error.Validation</c>.
/// Эксплуатационные ошибки (нет соединения, таймаут) не упаковываются в <see cref="Failure"/>,
/// а выбрасываются исключением — их обрабатывает верхний слой.
/// </remarks>
public interface IUserRepository
{
    /// <summary>
    /// Пользователь по идентификатору вместе с избранными барберами.
    /// Возвращённая сущность отслеживается контекстом, поэтому её изменения достаточно
    /// передать в <see cref="UpdateAsync"/>.
    /// </summary>
    Task<Result<User, Failure>> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Узкая проекция учётных данных: активность и <c>SecurityStamp</c>, без агрегата и избранного.
    /// </summary>
    /// <remarks>
    /// Используется проверкой security stamp на каждом аутентифицированном запросе (R-11):
    /// SQL — <c>SELECT is_active, security_stamp … WHERE id = …</c> без <c>Include</c> и
    /// без отслеживания. Отсутствие записи — <c>Error.NotFound</c> с кодом
    /// <c>user.securityStamp.notFound</c>.
    /// </remarks>
    /// <param name="id">Идентификатор пользователя.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<UserSecurityStamp, Failure>> GetSecurityStampAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Текущий доступ к аватару пользователя — для раздачи файла по media-URL.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Узкое чтение двух столбцов по первичному ключу, без <c>Include</c> и без отслеживания
    /// (как <see cref="GetSecurityStampAsync"/>). Раздача сверяет <see cref="UserAvatarAccess.AvatarUrl"/>
    /// с запрошенным URL и решает по <see cref="UserAvatarAccess.IsAvatarBlocked"/> и
    /// <see cref="UserAvatarAccess.ModerationStatus"/>, отдавать ли файл, поэтому ни файл,
    /// ни агрегат здесь не нужны.
    /// </para>
    /// <para>
    /// Отсутствие пользователя — <c>Error.NotFound</c> с кодом <c>avatarMedia.notFound</c>
    /// (тот же код, что у остальных отказов раздачи); пользователь без аватара — успех
    /// с <c>null</c> в <see cref="UserAvatarAccess.AvatarUrl"/>, а не ошибка: аватар необязателен.
    /// </para>
    /// </remarks>
    /// <param name="userId">Идентификатор пользователя.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<UserAvatarAccess, Failure>> GetAvatarAccessAsync(
        Guid userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Пользователь по адресу электронной почты (вход в систему).
    /// </summary>
    Task<Result<User, Failure>> GetByEmailAsync(string email, CancellationToken cancellationToken = default);

    /// <summary>
    /// Пользователь с ожидающим подтверждением имени Telegram по хешу кода.
    /// </summary>
    /// <remarks>
    /// Хеш идентифицирует ожидающее подтверждение, а не сам открытый код: в базе лежит
    /// только SHA-256. Сущность отслеживается контекстом — вызывающий подтверждает
    /// владение именем через доменный метод и сохраняет агрегат. Срок действия здесь
    /// не фильтруется: истёкший код решает домен, чтобы неверный отправитель или
    /// просроченный код не снимали ожидание до отдельного решения. <c>null</c> — строки
    /// с таким хешем нет; это штатный ответ, а не <c>404</c>.
    /// </remarks>
    /// <param name="codeHash">SHA-256 от открытого кода в нижнем регистре.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<User?, Failure>> FindByTelegramVerificationCodeHashAsync(
        string codeHash,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Страница пользователей, свежие сверху. Читается без отслеживания.
    /// </summary>
    /// <remarks>
    /// Глубина offset-выдачи ограничена: <c>page * pageSize</c> не может превышать 10 000,
    /// иначе <c>400</c> с кодом <c>user.paging.depth</c>. Проверка глубины выполняется после
    /// проверки параметров, поэтому при недопустимых <c>page</c>/<c>pageSize</c> клиент получает
    /// прежние <c>user.paging.page</c> / <c>user.paging.pageSize</c>.
    /// </remarks>
    Task<Result<IReadOnlyList<User>, Failure>> GetPagedAsync(
        int page,
        int pageSize,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Страница админского списка пользователей: фильтры статуса и роли, поиск и keyset-курсор.
    /// </summary>
    /// <remarks>
    /// Список читается без отслеживания и всегда свежими сверху (<c>created_at DESC, id</c>).
    /// <paramref name="limit"/> — уже увеличенный на единицу размер страницы: репозиторий
    /// не решает, есть ли следующая страница, а возвращает на одну строку больше.
    /// </remarks>
    /// <param name="status">Фильтр статуса.</param>
    /// <param name="role">Фильтр роли либо <c>null</c> для всех ролей.</param>
    /// <param name="search">Поиск по имени, фамилии или email; <c>null</c> — без фильтра.</param>
    /// <param name="cursor">Позиция последней строки предыдущей страницы.</param>
    /// <param name="limit">Сколько строк прочитать.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<IReadOnlyList<AdminUserResponse>, Failure>> GetAdminPageAsync(
        AdminUserStatus status,
        UserRole? role,
        string? search,
        AdminUserCursor? cursor,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Активные пользователи, подходящие под email или телефон, для ручной записи барбером.
    /// </summary>
    /// <remarks>
    /// Ищутся любые активные пользователи независимо от роли: клиента, администратора,
    /// барбера и т. д. записать можно, а заблокированного — нет. Поиск — подстрока без
    /// учёта регистра, шаблонные символы экранируются. Результат ограничен
    /// <paramref name="limit"/> и упорядочен по имени, поэтому форма не тянет весь
    /// список аккаунтов. Email и телефон — персональные данные, и наружу они уходят
    /// только через отдельный BarberOnly-эндпоинт.
    /// </remarks>
    /// <param name="search">Поисковая строка (email или телефон).</param>
    /// <param name="limit">Максимальное число строк.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<IReadOnlyList<BarberClientResponse>, Failure>> SearchClientsAsync(
        string search,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Админская карточка пользователя: контакты, доступ и привязанный профиль барбера.
    /// </summary>
    /// <remarks>
    /// Читается одним SQL-запросом с <c>LEFT JOIN</c> по профилю барбера. Отсутствие
    /// пользователя — <c>Error.NotFound</c> с кодом <c>admin.users.notFound</c>.
    /// </remarks>
    /// <param name="id">Идентификатор пользователя.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<AdminUserDetailResponse, Failure>> GetAdminByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Страница очереди «Аватары» на проверку: только <c>Pending</c>-кадры, FIFO.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Предикат ровно тот же, что у счётчика сводки:
    /// <c>AvatarModerationStatus == Pending &amp;&amp; AvatarUrl != null &amp;&amp;
    /// AvatarSubmittedAt != null</c> — кадр без файла или без метки поступления в очередь
    /// не попадает и не считается. Порядок — <c>avatar_submitted_at ASC, id ASC</c>;
    /// курсор — пара <c>(submittedAt, id)</c>.
    /// </para>
    /// <para>
    /// Поиск — подстрока без учёта регистра по имени, фамилии и email, служебные символы
    /// <c>%</c>, <c>_</c> и <c>\</c> экранируются. <paramref name="limit"/> — уже
    /// увеличенный на единицу размер страницы: репозиторий не решает, есть ли следующая
    /// страница, а возвращает на одну строку больше.
    /// </para>
    /// </remarks>
    /// <param name="cursor">Позиция последней строки предыдущей страницы.</param>
    /// <param name="search">Поиск по имени или email; <c>null</c> — без фильтра.</param>
    /// <param name="limit">Сколько строк прочитать; <c>limit &lt;= 0</c> — <c>400 admin.photos.page.limit</c>.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<IReadOnlyList<AdminAvatarPhotoResponse>, Failure>> GetAdminAvatarPhotosPageAsync(
        AdminPhotoCursor? cursor,
        string? search,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Сколько аватаров ждёт проверки.
    /// </summary>
    /// <remarks>
    /// Предикат совпадает с чтением очереди: <c>avatar_moderation_status = Pending</c>
    /// при непустых <c>avatar_url</c> и <c>avatar_submitted_at</c>. Иначе число в сводке
    /// разошлось бы с размером вкладки.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<int, Failure>> CountPendingAvatarsAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Сколько пользователей не подтвердило email.
    /// </summary>
    /// <remarks>
    /// Предикат совпадает с фильтром раздела — это контракт, а не деталь реализации:
    /// <c>is_email_verified = false</c> у всех ролей, включая заблокированных, — ровно
    /// <c>AdminUserStatus.Unverified</c> при <c>role=all</c>. Добавление роли или условия
    /// <c>is_active</c> разошлось бы с очередью «Без подтверждения».
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<int, Failure>> CountUnverifiedAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Профиль текущего пользователя для кабинета: имя, телефон, роль и подтверждения.
    /// </summary>
    /// <remarks>
    /// Узкая проекция без <c>Include(FavoriteBarbers)</c>, пароля и служебных полей:
    /// кабинету не нужен весь агрегат, а запрос выполняется на каждом входе в раздел.
    /// Отсутствие пользователя — <c>Error.NotFound</c> с кодом <c>user.notFound</c>.
    /// </remarks>
    /// <param name="id">Идентификатор пользователя.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<MyProfileResponse, Failure>> GetMyProfileAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Избранные барберы пользователя, свежие сверху.
    /// </summary>
    /// <remarks>
    /// Одно чтение без отслеживания: <c>favorite_barbers</c> соединяются с профилем, аватаром
    /// владельца и основным салоном. Агрегат <see cref="User"/> не загружается и
    /// <c>Include(FavoriteBarbers)</c> не используется; аватар маскируется тем же правилом,
    /// что в публичном поиске и карточке, а профиль не фильтруется по активности — решает
    /// клиент. Пустой список — успех, а не ошибка: избранного может не быть.
    /// </remarks>
    /// <param name="userId">Идентификатор пользователя из claim'а <c>sub</c>.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<IReadOnlyList<FavoriteBarberResponse>, Failure>> GetMyFavoritesAsync(
        Guid userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Сколько активных администраторов есть в системе.
    /// </summary>
    /// <remarks>
    /// Нужно правилу «нельзя оставить сервис без администратора». Читается внутри
    /// транзакции после <see cref="AcquireAdminLockAsync"/>: без блокировки два одновременных
    /// понижения могли бы оба увидеть двух администраторов и снять обоих.
    /// </remarks>
    Task<Result<int, Failure>> CountActiveAdminsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Берёт транзакционную блокировку на смену ролей и блокировку пользователей.
    /// </summary>
    /// <remarks>
    /// Это <c>pg_advisory_xact_lock</c> по постоянному ключу администраторов. Блокировка
    /// снимается концом транзакции, поэтому метод обязан вызываться внутри
    /// <c>IUnitOfWork.ExecuteAsync</c>. Сериализуются только редкие операции с ролями,
    /// а не все записи пользователей.
    /// </remarks>
    Task<UnitResult<Failure>> AcquireAdminLockAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Занят ли адрес электронной почты. Проверка перед регистрацией, чтобы не ловить
    /// конфликт уникального индекса.
    /// </summary>
    Task<Result<bool, Failure>> EmailExistsAsync(string email, CancellationToken cancellationToken = default);

    /// <summary>
    /// Существует ли пользователь с таким идентификатором. Лёгкая проверка без загрузки
    /// агрегата: нужна администратору при фильтрации чужого списка броней.
    /// </summary>
    /// <param name="id">Идентификатор пользователя.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<Result<bool, Failure>> ExistsAsync(Guid id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Добавляет нового пользователя. Нарушение уникальности адреса — <c>Error.Conflict</c>.
    /// </summary>
    Task<UnitResult<Failure>> AddAsync(User user, CancellationToken cancellationToken = default);

    /// <summary>
    /// Сохраняет изменения существующего пользователя.
    /// </summary>
    Task<UnitResult<Failure>> UpdateAsync(User user, CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет пользователя. Избранные барберы уходят каскадом на уровне БД.
    /// </summary>
    Task<UnitResult<Failure>> DeleteAsync(User user, CancellationToken cancellationToken = default);
}
