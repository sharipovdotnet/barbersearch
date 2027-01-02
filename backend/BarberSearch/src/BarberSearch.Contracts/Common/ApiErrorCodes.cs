namespace BarberSearch.Contracts.Common;

/// <summary>
/// Реестр публичных кодов ошибок HTTP-контракта.
/// </summary>
/// <remarks>
/// <para>
/// Код ошибки — часть контракта: клиент может опираться на него в ветвлениях и ретраях.
/// Формат — <c>{aggregate}.{method?}.{detail}</c>; имя метода репозитория (<c>getById</c>,
/// <c>getPaged</c>, <c>getByEmail</c> и т. п.) в публичный код не попадает, поэтому
/// <c>method?</c> здесь означает операцию предметной области, а не метод репозитория.
/// Значения стабильны: переименование — это breaking change, а не внутренняя правка.
/// </para>
/// <para>
/// Ошибки сохранения, которые <c>RepositoryBase</c> переводит из SQLSTATE, состоят из
/// префикса операции (<c>AddPrefix</c>, <c>UpdatePrefix</c>, <c>DeletePrefix</c> и т. п.)
/// и суффикса, который возвращают фабрики <see cref="UniqueViolation"/> и соседние.
/// Полный код строится только из этих констант: например,
/// <c>ApiErrorCodes.UniqueViolation(ApiErrorCodes.Booking.AddPrefix)</c> даёт
/// <c>booking.add.uniqueViolation</c>. Явно перечислены и полные коды, которые уже
/// обрабатываются или проверяются тестами: <c>booking.add.overlap</c>,
/// <c>barberProfile.add.uniqueViolation</c> и другие.
/// </para>
/// <para>
/// Внутренние диагностические коды начинаются с <c>internal.</c> и контрактом не являются.
/// Единственный такой код — <see cref="InternalDatabaseError"/> (500); клиент не должен
/// строить на нём логику, кроме общей обработки серверной ошибки.
/// </para>
/// </remarks>
public static class ApiErrorCodes
{
    /// <summary>
    /// Непредвиденная ошибка базы данных или сохранения; <c>500</c>.
    /// </summary>
    /// <remarks>
    /// Внутренний диагностический код: детали (SQLSTATE, имя ограничения, текст сервера)
    /// остаются в сообщении для логов, но код не выдаёт операцию репозитория и не является
    /// частью публичного контракта.
    /// </remarks>
    public const string InternalDatabaseError = "internal.database";

    /// <summary>
    /// Аутентификация и авторизация.
    /// </summary>
    public static class Auth
    {
        /// <summary>
        /// Запрос не аутентифицирован: нет пользователя, claim'а <c>sub</c> или токена; <c>401</c>.
        /// </summary>
        public const string Unauthorized = "auth.unauthorized";

        /// <summary>
        /// Пользователь аутентифицирован, но не вправе управлять этим ресурсом; <c>403</c>.
        /// </summary>
        public const string Forbidden = "auth.forbidden";

        /// <summary>
        /// Вход временно заблокирован после серии неудачных попыток; <c>401</c>.
        /// </summary>
        /// <remarks>
        /// Возвращается только при верном пароле: при неверном заблокированный аккаунт отвечает
        /// так же, как обычный (<c>auth.login.invalidCredentials</c>), поэтому по коду нельзя
        /// выяснить наличие адреса. Пока задержка растёт, повторные неудачи не продлевают
        /// блокировку — иначе атакующий держал бы владельца заблокированным бесконечно.
        /// </remarks>
        public const string LockedOut = "auth.login.lockedOut";

        /// <summary>
        /// Вход закрыт: email не подтверждён, а срок подтверждения истёк; <c>401</c>.
        /// </summary>
        /// <remarks>
        /// Возвращается только при верном пароле, как и <see cref="LockedOut"/>: при неверном
        /// пароле закрытый аккаунт отвечает <c>auth.login.invalidCredentials</c>. Тот же код
        /// используют быстрый вход и (отдельным кодом <c>auth.refresh.emailVerificationExpired</c>)
        /// ротация refresh-токена. Доступ возвращается сразу после подтверждения адреса.
        /// </remarks>
        public const string EmailVerificationExpired = "auth.login.emailVerificationExpired";

        /// <summary>
        /// Регистрация без согласия на обработку персональных данных; <c>400</c>.
        /// </summary>
        /// <remarks>
        /// Часть 1 статьи 9 152-ФЗ требует доказуемости согласия: без редакции Политики
        /// сервер не создаёт аккаунт, даже если клиентская проверка галочки обойдена.
        /// </remarks>
        public const string RegisterConsentRequired = "auth.register.consentRequired";

        /// <summary>
        /// Регистрация с устаревшей или чужой редакцией Политики; <c>400</c>.
        /// </summary>
        /// <remarks>
        /// Клиент отправляет дату редакции. Если текст Политики правили и подняли версию,
        /// старая открытая форма получает отказ: согласие на прежнюю редакцию не доказательство
        /// согласия с новой. Пользователь обновляет страницу и подтверждает согласие снова.
        /// </remarks>
        public const string RegisterConsentVersion = "auth.register.consentVersion";

        /// <summary>
        /// Ссылка подтверждения email недействительна, истекла или уже использована; <c>400</c>.
        /// </summary>
        /// <remarks>
        /// Один код на все причины: неизвестный, просроченный, использованный и отозванный
        /// токен для клиента неразличимы — иначе перебором можно было бы выяснить, какие
        /// строки существуют.
        /// </remarks>
        public const string EmailVerificationInvalid = "auth.emailVerification.invalid";

        /// <summary>
        /// Письмо подтверждения уже отправлено, повторная отправка — раньше чем через 60 секунд;
        /// <c>409</c>.
        /// </summary>
        /// <remarks>
        /// Отдельный код от <see cref="EmailVerificationInvalid"/>: клиент показывает
        /// «письмо уже отправлено» и кнопку с обратным отсчётом, а не ошибку ссылки.
        /// </remarks>
        public const string EmailVerificationCooldown = "auth.emailVerification.cooldown";

        /// <summary>
        /// Отправка писем не настроена на сервере; <c>409</c>.
        /// </summary>
        /// <remarks>
        /// В маппере ошибок нет <c>503</c> и отдельного <c>ErrorType</c>, поэтому
        /// «почта не настроена» — конфликт состояния сервера, а не ошибка клиента.
        /// </remarks>
        public const string EmailVerificationUnavailable = "auth.emailVerification.unavailable";

        /// <summary>
        /// Письмо не удалось отправить (SMTP недоступен, таймаут, отказ сервера); <c>500</c>.
        /// </summary>
        /// <remarks>
        /// Сбой транспорта, а не бизнес-правило: токен к этому моменту уже сохранён, и
        /// повторная отправка возможна после кулдауна.
        /// </remarks>
        public const string EmailVerificationSendFailed = "auth.emailVerification.sendFailed";

        /// <summary>
        /// Ссылка сброса пароля недействительна, истекла или уже использована; <c>400</c>.
        /// </summary>
        /// <remarks>
        /// Один код на все причины: неизвестный, просроченный, использованный и отозванный
        /// токен для клиента неразличимы. Повторная отправка того же токена тоже даёт этот
        /// код: сброс пароля одноразовый, второго «успеха» не бывает.
        /// </remarks>
        public const string PasswordResetInvalid = "auth.passwordReset.invalid";

        /// <summary>
        /// Сброс пароля по почте не настроен на сервере; <c>409</c>.
        /// </summary>
        /// <remarks>
        /// Отказ глобальный: почта не настроена или пуст <c>App:PublicUrl</c>. В маппере
        /// ошибок нет отдельного <c>ErrorType</c> для «сервис недоступен», поэтому это
        /// конфликт состояния сервера, как у подтверждения email. Кулдауна и сбоя отправки
        /// в публичном контракте нет: для клиента они неотличимы от успеха.
        /// </remarks>
        public const string PasswordResetUnavailable = "auth.passwordReset.unavailable";

        /// <summary>
        /// Ссылка смены адреса недействительна: битая, неизвестная, просроченная,
        /// использованная или отозванная; <c>400</c>.
        /// </summary>
        /// <remarks>
        /// Один код на все причины: клиент не должен различать, существует ли строка токена.
        /// Идемпотентный повторный клик — исключение: он отвечает <c>204</c>, а не этим кодом.
        /// </remarks>
        public const string EmailChangeInvalid = "auth.emailChange.invalid";

        /// <summary>
        /// Текущий пароль неверен; <c>400</c>, <c>invalidField = "currentPassword"</c>.
        /// </summary>
        public const string EmailChangeInvalidCurrentPassword =
            "auth.emailChange.invalidCurrentPassword";

        /// <summary>
        /// Заявка на смену адреса уже отправлена, повторная — раньше чем через 60 секунд;
        /// <c>409</c>.
        /// </summary>
        public const string EmailChangeCooldown = "auth.emailChange.cooldown";

        /// <summary>
        /// Почта не настроена или пуст <c>App:PublicUrl</c>; <c>409</c>.
        /// </summary>
        /// <remarks>
        /// В маппере ошибок нет <c>503</c> и отдельного <c>ErrorType</c>, поэтому «почта не
        /// настроена» — конфликт состояния сервера, как у подтверждения email.
        /// </remarks>
        public const string EmailChangeUnavailable = "auth.emailChange.unavailable";
    }

    /// <summary>
    /// Брони.
    /// </summary>
    public static class Booking
    {
        /// <summary>
        /// Брони с указанным идентификатором нет; <c>404</c>.
        /// </summary>
        public const string NotFound = "booking.notFound";

        /// <summary>
        /// Брони с указанным ключом идемпотентности у пользователя нет; <c>404</c>.
        /// </summary>
        public const string IdempotencyKeyNotFound = "booking.idempotencyKey.notFound";

        /// <summary>
        /// Ключ идемпотентности пуст или состоит из пробелов; <c>400</c>.
        /// </summary>
        public const string IdempotencyKeyInvalid = "booking.idempotencyKey.invalid";

        /// <summary>
        /// Номер страницы меньше единицы; <c>400</c>.
        /// </summary>
        public const string PagingPageInvalid = "booking.paging.page";

        /// <summary>
        /// Размер страницы вне диапазона <c>1..200</c>; <c>400</c>.
        /// </summary>
        public const string PagingPageSizeInvalid = "booking.paging.pageSize";

        /// <summary>
        /// Лимит keyset-страницы не положительный; <c>400</c>.
        /// </summary>
        public const string PageLimitInvalid = "booking.page.limit";

        /// <summary>
        /// Конец запрошенного периода раньше его начала; <c>400</c>.
        /// </summary>
        public const string ActivePeriodInvalid = "booking.activePeriod.invalid";

        /// <summary>
        /// Конец проверяемого интервала раньше начала; <c>400</c>.
        /// </summary>
        public const string OverlapPeriodInvalid = "booking.overlap.period";

        /// <summary>
        /// Префикс кодов сохранения брони; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string AddPrefix = "booking.add";

        /// <summary>
        /// Префикс кодов обновления брони; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string UpdatePrefix = "booking.update";

        /// <summary>
        /// Повтор ключа идемпотентности при вставке; <c>409</c>.
        /// </summary>
        public const string AddUniqueViolation = AddPrefix + ".uniqueViolation";

        /// <summary>
        /// Пересечение активных броней барбера; <c>409</c>.
        /// </summary>
        public const string AddOverlap = AddPrefix + ".overlap";

        /// <summary>
        /// Взаимная блокировка при конкурентной вставке; <c>409</c>.
        /// </summary>
        public const string AddDeadlock = AddPrefix + ".deadlock";

        /// <summary>
        /// Истёк <c>lock_timeout</c> ожидания advisory-блокировки; <c>409</c>.
        /// </summary>
        public const string AddLockTimeout = AddPrefix + ".lockTimeout";

        /// <summary>
        /// Строку изменил или удалил параллельный запрос; <c>409</c>.
        /// </summary>
        public const string UpdateConcurrencyConflict = UpdatePrefix + ".concurrencyConflict";

        /// <summary>
        /// Перенос пересекся с активной бронью барбера на exclusion-ограничении; <c>409</c>.
        /// </summary>
        public const string UpdateOverlap = UpdatePrefix + ".overlap";

        /// <summary>
        /// Скоуп списка записей барбера не <c>upcoming</c> и не <c>past</c>; <c>400</c>.
        /// </summary>
        /// <remarks>
        /// Свой код, а не общий код биндера: клиент различает ошибку параметра и не показывает
        /// технический текст ASP.NET Core пользователю.
        /// </remarks>
        public const string GetBarberBookingsScope = "booking.getBarberBookings.scope";

        /// <summary>
        /// Скоуп списка броней клиента не <c>all</c>, не <c>upcoming</c> и не <c>past</c>; <c>400</c>.
        /// </summary>
        /// <remarks>
        /// Отдельный код от <see cref="GetBarberBookingsScope"/>: у клиентского списка
        /// значение по умолчанию <c>all</c> и другой набор допустимых значений.
        /// </remarks>
        public const string GetBookingsScope = "booking.getBookings.scope";

        /// <summary>
        /// Заметка барбера длиннее <c>1000</c> символов; <c>400</c>.
        /// </summary>
        public const string BarberNoteTooLong = "booking.barberNote.tooLong";

        /// <summary>
        /// В запросе на изменение цены нет поля <c>price</c>; <c>400</c>.
        /// </summary>
        /// <remarks>
        /// Тело принимает <c>decimal?</c>: ноль — валидная цена, поэтому пропущенное поле
        /// нельзя толковать как <c>0</c>, иначе визит молча подешевел бы до нуля.
        /// </remarks>
        public const string PriceRequired = "booking.price.required";

        /// <summary>
        /// Цена визита отрицательная; <c>400</c>.
        /// </summary>
        public const string PriceNegative = "booking.price.negative";

        /// <summary>
        /// Цена визита больше предела <c>numeric(10,2)</c> — <c>99 999 999.99</c>; <c>400</c>.
        /// </summary>
        /// <remarks>
        /// Без собственной границы опечатка в сумме давала бы переполнение Postgres
        /// и <c>500</c> вместо понятного <c>400</c>.
        /// </remarks>
        public const string PriceTooLarge = "booking.price.tooLarge";

        /// <summary>
        /// У цены визита больше двух знаков после запятой; <c>400</c>.
        /// </summary>
        /// <remarks>
        /// <c>numeric(10,2)</c> округлил бы <c>1500.999</c> до <c>1501.00</c> молча,
        /// а payload журнала сохранил бы введённое значение — база и журнал разошлись бы.
        /// </remarks>
        public const string PricePrecision = "booking.price.precision";

        /// <summary>
        /// Цену нельзя изменить у отменённой записи или у неявки; <c>409</c>.
        /// </summary>
        public const string PriceStatus = "booking.price.status";

        /// <summary>
        /// Барбер отменяет запись без причины; <c>400</c>.
        /// </summary>
        public const string CancelReasonRequired = "booking.cancel.reasonRequired";

        /// <summary>
        /// Причина отмены длиннее <c>500</c> символов; <c>400</c>.
        /// </summary>
        public const string CancelReasonTooLong = "booking.cancel.reasonTooLong";

        /// <summary>
        /// Ключ идемпотентности отмены длиннее <c>128</c> символов; <c>400</c>.
        /// </summary>
        public const string CancelIdempotencyKeyInvalid = "booking.cancel.idempotencyKey";

        /// <summary>
        /// Бронь уже в терминальном статусе (отменена, завершена, неявка), поэтому отмена
        /// невозможна; <c>409</c>.
        /// </summary>
        /// <remarks>
        /// Значение существовало в домене (<c>Booking.Cancel</c>); константа добавлена, чтобы
        /// контроллер прикладывал актуальную бронь в <c>current</c>, не повторяя строку.
        /// </remarks>
        public const string CancelInvalidStatus = "booking.cancel.invalidStatus";

        /// <summary>
        /// Пользователь для ручной записи не найден или неактивен; <c>404</c>.
        /// </summary>
        /// <remarks>
        /// Ответ намеренно не различает «нет такого пользователя» и «пользователь
        /// заблокирован»: барберу не нужно знать причину, а лишнее различие
        /// превратило бы форму в проверку существования аккаунтов. Роль не проверяется.
        /// </remarks>
        public const string CreateCustomerNotFound = "booking.create.customerNotFound";

        /// <summary>
        /// Начало визита не совпадает ни с одним свободным слотом услуги; <c>409</c>,
        /// <c>invalidField = "startAt"</c>.
        /// </summary>
        /// <remarks>
        /// Длительность визита теперь задаёт услуга (<c>BarberService.DurationMinutes</c>),
        /// поэтому клиент выбирает только начало. Время, которого нет в
        /// <c>GET api/barbers/{id}/slots</c>, означает устаревший или подделанный запрос:
        /// записать мимо сетки нельзя, иначе в дне мастера появится щель, которую
        /// больше никто не займёт.
        /// </remarks>
        public const string CreateStartAtNotASlot = "booking.create.startAt.notASlot";

        /// <summary>
        /// Начало визита вне рабочего дня мастера: выходной, часы до открытия или после
        /// закрытия, отпуск; <c>409</c>, <c>invalidField = "startAt"</c>.
        /// </summary>
        public const string CreateStartAtOutsideSchedule = "booking.create.startAt.outsideSchedule";

        /// <summary>
        /// Начало визита пересекается с активной бронью другого клиента; <c>409</c>,
        /// <c>invalidField = "startAt"</c>.
        /// </summary>
        /// <remarks>
        /// Предварительная проверка в обработчике; последняя линия — exclusion-ограничение
        /// <c>ex_bookings_no_overlap</c> и его код <c>booking.add.overlap</c>.
        /// </remarks>
        public const string CreateStartAtOverlap = "booking.create.startAt.overlap";

        /// <summary>
        /// Текущая цена услуги не совпала с ценой, которую ожидал клиент; <c>409</c>.
        /// </summary>
        /// <remarks>
        /// Возвращается после загрузки активной услуги и до проверки слота: бронь не
        /// создаётся, а клиент показывает новую цену и предлагает записаться по ней.
        /// Повтор с тем же ключом идемпотентности возвращает уже созданную бронь до этой
        /// проверки, поэтому потерянный ответ не превращается в ложный конфликт цены.
        /// </remarks>
        public const string CreatePriceChanged = "booking.create.priceChanged";

        /// <summary>
        /// Бронь уже нельзя перенести: статус не <c>Pending</c>/<c>Confirmed</c> либо визит
        /// уже начался; <c>409</c>.
        /// </summary>
        /// <remarks>
        /// Начавшийся визит не «оживляют» переносом в будущее: для него есть завершение
        /// и неявка. Тот же код у чтения слотов переноса — двигать такую запись поздно
        /// и читать для неё сетку незачем.
        /// </remarks>
        public const string RescheduleStatus = "booking.reschedule.status";

        /// <summary>
        /// Новое начало визита не в будущем; <c>400</c>, <c>invalidField = "startAt"</c>.
        /// </summary>
        /// <remarks>
        /// В отличие от создания брони допуска нет: «на четыре минуты назад» смысла
        /// не имеет, а допуск по часам клиента здесь ничего не спасает.
        /// </remarks>
        public const string RescheduleStartAtInPast = "booking.reschedule.startAt.inPast";

        /// <summary>
        /// Новое начало визита дальше горизонта записи (<c>90</c> дней); <c>400</c>,
        /// <c>invalidField = "startAt"</c>.
        /// </summary>
        public const string RescheduleStartAtTooFar = "booking.reschedule.startAt.tooFar";

        /// <summary>
        /// Дата чтения слотов переноса отсутствует или вне окна <c>[сегодня; +90 дней]</c>;
        /// <c>400</c>.
        /// </summary>
        /// <remarks>
        /// «Сегодня» считается в поясе салона: у полуночи UTC-дата и дата салона различаются,
        /// поэтому границы окна проверяются уже после чтения контекста дня.
        /// </remarks>
        public const string RescheduleDate = "booking.reschedule.date";

        /// <summary>
        /// Новое время не является легальным стартом слота: нерабочий день, часы, отпуск,
        /// битые данные или неразрешимый пояс салона; <c>409</c>.
        /// </summary>
        public const string RescheduleSlot = "booking.reschedule.slot";

        /// <summary>
        /// Выбранное время занято другой активной бронью барбера; <c>409</c>.
        /// </summary>
        /// <remarks>
        /// Своя бронь слот не занимает: она исключается из проверки. Остаточная гонка
        /// на exclusion-ограничении возвращает <c>booking.update.overlap</c> — клиент
        /// показывает её тем же текстом «время занято».
        /// </remarks>
        public const string RescheduleOverlap = "booking.reschedule.overlap";

        /// <summary>
        /// Истёк <c>lock_timeout</c> ожидания advisory-блокировки барбера при переносе;
        /// <c>409</c>.
        /// </summary>
        /// <remarks>
        /// Механизм блокировки общий с созданием брони, но код свой: клиент различает
        /// операцию и показывает «попробуйте ещё раз».
        /// </remarks>
        public const string RescheduleLockTimeout = "booking.reschedule.lockTimeout";

        /// <summary>
        /// Ключ идемпотентности переноса длиннее <c>128</c> символов; <c>400</c>.
        /// </summary>
        /// <remarks>
        /// Пустой ключ нормализуется в <c>null</c> и означает перенос без ключа (веб,
        /// старые сборки); ошибкой является только превышение предела.
        /// </remarks>
        public const string RescheduleIdempotencyKey = "booking.reschedule.idempotencyKey";

        /// <summary>
        /// Тот же ключ идемпотентности переноса пришёл с другим временем; <c>409</c>.
        /// </summary>
        /// <remarks>
        /// Это не повтор прежнего переноса, а новое намерение с тем же ключом: два разных
        /// переноса по одному ключу недопустимы, иначе повтор после потерянного ответа
        /// применил бы чужое решение.
        /// </remarks>
        public const string RescheduleIdempotencyConflict = "booking.reschedule.idempotencyConflict";
    }

    /// <summary>
    /// Поиск клиентов барбером для ручной записи.
    /// </summary>
    /// <remarks>
    /// Отдельный префикс от <see cref="Booking"/>: это чтение подсказки в форме,
    /// а не операция над бронью, и клиент различает ошибку поиска и ошибку создания.
    /// </remarks>
    public static class BarberClient
    {
        /// <summary>
        /// Поисковая строка короче трёх символов; <c>400</c>.
        /// </summary>
        /// <remarks>
        /// Минимум защищает от запроса «все клиенты»: без него пустая строка вернула бы
        /// первые десять аккаунтов с контактами.
        /// </remarks>
        public const string SearchTooShort = "barberClient.search.tooShort";

        /// <summary>
        /// Поисковая строка длиннее <c>100</c> символов; <c>400</c>.
        /// </summary>
        public const string SearchTooLong = "barberClient.search.tooLong";
    }

    /// <summary>
    /// Запись расписания барбера: конфликт с существующими визитами и таймаут блокировки.
    /// </summary>
    /// <remarks>
    /// Класс назван <c>Schedule</c>, а не <c>BarberSchedule</c>: namespace
    /// <c>BarberSearch.Contracts.BarberProfiles.BarberSchedule</c> уже существует, и одноимённый
    /// вложенный тип сделал бы <c>using</c> неоднозначными. Сами коды при этом остаются
    /// <c>barberSchedule.*</c>: префикс — часть публичного контракта.
    /// </remarks>
    public static class Schedule
    {
        /// <summary>
        /// Правка расписания оставляет активную бронь вне рабочих часов / в отпуске; <c>409</c>.
        /// </summary>
        /// <remarks>
        /// Ответ несёт расширение <c>conflicts</c> со списком затронутых визитов. Без него
        /// клиент не может показать, что именно сломается, поэтому код — часть контракта.
        /// </remarks>
        public const string Conflict = "barberSchedule.conflict";

        /// <summary>
        /// График мастера выходит за часы работы салона; <c>409</c>.
        /// </summary>
        /// <remarks>
        /// Префикс <c>barberSchedule.</c> сохраняется намеренно: это ответ на запись графика
        /// мастера, а не на правку салона. Мягкий режим (<c>SoloStudio</c>, <c>Home</c>,
        /// <c>Mobile</c>) этот код не возвращает — рамка там только режет слоты.
        /// </remarks>
        public const string OutsideSalonHours = "barberSchedule.outsideSalonHours";

        /// <summary>
        /// Истёк <c>lock_timeout</c> ожидания advisory-блокировки барбера; <c>409</c>.
        /// </summary>
        /// <remarks>
        /// Отдельный код от <c>booking.add.lockTimeout</c>: у расписания своя операция и свой
        /// клиентский текст, хотя механизм блокировки общий (тот же ключ, что у брони).
        /// </remarks>
        public const string LockTimeout = "barberSchedule.lockTimeout";
    }

    /// <summary>
    /// Профили барберов.
    /// </summary>
    public static class BarberProfile
    {
        /// <summary>
        /// Профиля нет, он неактивен или не подтверждён; <c>404</c>.
        /// </summary>
        public const string NotFound = "barberProfile.notFound";

        /// <summary>
        /// Имя Telegram профиля уже подтверждено, новый код не требуется; <c>409</c>.
        /// </summary>
        /// <remarks>
        /// Повтор должен возвращать конфликт, а не выдавать ссылку: иначе интерфейс показал бы,
        /// что владение именем ещё нужно доказывать, хотя оно уже подтверждено. Снять
        /// подтверждение можно только сменой имени (домен сбрасывает флаг).
        /// </remarks>
        public const string TelegramVerificationAlreadyVerified =
            "barberProfile.telegramVerification.alreadyVerified";

        /// <summary>
        /// Идентификатор профиля в запросе пуст; <c>400</c>.
        /// </summary>
        public const string InvalidId = "barberProfile.id.invalid";

        /// <summary>
        /// Указанный салон не привязан к профилю; <c>404</c>.
        /// </summary>
        public const string FindSalonNotFound = "barberProfile.findSalon.notFound";

        /// <summary>
        /// Профиль не предоставляет указанную услугу; <c>404</c>.
        /// </summary>
        public const string ServiceNotFound = "barberProfile.service.notFound";

        /// <summary>
        /// Профиль не виден для выдачи слотов; <c>404</c>.
        /// </summary>
        public const string SlotsNotFound = "barberProfile.slots.notFound";

        /// <summary>
        /// Номер страницы меньше единицы; <c>400</c>.
        /// </summary>
        public const string PagingPageInvalid = "barberProfile.paging.page";

        /// <summary>
        /// Размер страницы вне диапазона <c>1..200</c>; <c>400</c>.
        /// </summary>
        public const string PagingPageSizeInvalid = "barberProfile.paging.pageSize";

        /// <summary>
        /// Глубина offset-выдачи <c>page * pageSize</c> больше <c>10 000</c>; <c>400</c>.
        /// </summary>
        public const string PagingDepthInvalid = "barberProfile.paging.depth";

        /// <summary>
        /// У текущего пользователя уже есть профиль барбера; <c>409</c>.
        /// </summary>
        public const string CreateAlreadyExists = "barberProfile.create.alreadyExists";

        /// <summary>
        /// Префикс кодов сохранения профиля; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string AddPrefix = "barberProfile.add";

        /// <summary>
        /// Префикс кодов обновления профиля; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string UpdatePrefix = "barberProfile.update";

        /// <summary>
        /// Префикс кодов удаления профиля; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string DeletePrefix = "barberProfile.delete";

        /// <summary>
        /// Гонка двух созданий на уникальном индексе пользователя; <c>409</c>.
        /// </summary>
        public const string AddUniqueViolation = AddPrefix + ".uniqueViolation";

        /// <summary>
        /// Пересечение с отложенным exclusion-ограничением основного салона; <c>409</c>.
        /// </summary>
        public const string UpdateOverlap = UpdatePrefix + ".overlap";

        /// <summary>
        /// Строку изменил или удалил параллельный запрос; <c>409</c>.
        /// </summary>
        public const string UpdateConcurrencyConflict = UpdatePrefix + ".concurrencyConflict";
    }

    /// <summary>
    /// Проверка фотографии портфолио: решение администратора по кадру.
    /// </summary>
    /// <remarks>
    /// Ошибки решения отделены от ошибок блокировки (<c>portfolioPhoto.block.*</c>,
    /// <c>portfolioPhoto.unblock.*</c>): блокировка — действие над опубликованным кадром,
    /// проверка — допуск нового. Причина отказа — текст администратора; она хранится
    /// на фотографии и в аудит не попадает.
    /// </remarks>
    public static class PortfolioPhoto
    {
        /// <summary>
        /// Фотографии с указанным идентификатором нет в этом профиле; <c>404</c>.
        /// </summary>
        /// <remarks>
        /// Чужой профиль в маршруте неотличим от несуществующего кадра: клиент не должен
        /// перебором выяснять, какие фотографии есть у другого барбера.
        /// </remarks>
        public const string NotFound = "portfolioPhoto.moderation.notFound";

        /// <summary>
        /// Фотография уже не ждёт проверки; <c>409</c>.
        /// </summary>
        /// <remarks>
        /// Повторное решение по проверенному кадру — не <c>204</c>: интерфейс говорит
        /// «Фото уже проверено. Обновите список.» и перечитывает очередь. Отклонённый кадр
        /// нельзя одобрить задним числом — владелец загружает новый.
        /// </remarks>
        public const string InvalidStatus = "portfolioPhoto.moderation.invalidStatus";

        /// <summary>
        /// Причина отказа пуста или состоит из пробелов; <c>400</c>,
        /// <c>invalidField = "reason"</c>.
        /// </summary>
        public const string ReasonRequired = "portfolioPhoto.moderation.reasonRequired";

        /// <summary>
        /// Причина отказа длиннее <c>500</c> символов; <c>400</c>,
        /// <c>invalidField = "reason"</c>.
        /// </summary>
        public const string ReasonTooLong = "portfolioPhoto.moderation.reasonTooLong";
    }

    /// <summary>
    /// Заявки на роль барбера: подача, своя заявка, административное решение.
    /// </summary>
    /// <remarks>
    /// Заявка не выдаёт прав: <c>Barber</c> появляется только после одобрения. Коды подачи
    /// отделены от кодов решения, потому что клиент различает «я не могу подать» и
    /// «администратор уже решил». Ошибки валидации полей живут в домене
    /// (<c>barberRequest.city</c> и т. п.) и в реестр не дублируются.
    /// </remarks>
    public static class BarberRequest
    {
        /// <summary>
        /// Заявки с указанным идентификатором нет; <c>404</c>.
        /// </summary>
        public const string NotFound = "barberRequest.notFound";

        /// <summary>
        /// Заявку подаёт не клиент (барбер или администратор); <c>403</c>.
        /// </summary>
        /// <remarks>
        /// Роль в теле запроса не принимается: право подать заявку определяется по аккаунту,
        /// иначе клиент выдал бы себе роль <c>Barber</c> в обход администратора.
        /// </remarks>
        public const string CreateForbidden = "barberRequest.create.forbidden";

        /// <summary>
        /// У пользователя уже есть заявка в статусе <c>Pending</c>; <c>409</c>.
        /// </summary>
        /// <remarks>
        /// Возвращается и при гонке двух одновременных подач: предпроверка и уникальный
        /// частичный индекс дают один и тот же публичный код, а не <c>500</c>.
        /// </remarks>
        public const string CreateAlreadyPending = "barberRequest.create.alreadyPending";

        /// <summary>
        /// Заявка уже не в статусе <c>Pending</c>, поэтому решение невозможно; <c>409</c>.
        /// </summary>
        public const string ReviewInvalidStatus = "barberRequest.review.invalidStatus";

        /// <summary>
        /// Заявитель уже не клиент, поэтому одобрение не должно менять его роль; <c>409</c>.
        /// </summary>
        /// <remarks>
        /// Защитный случай: заявку подаёт <c>Customer</c>, но пока она ждала решения, роль
        /// могли сменить административным действием. Повторно выдавать <c>Barber</c> (или
        /// понижать администратора) нельзя — заявка остаётся открытой, а решение принимает
        /// человек через административный интерфейс.
        /// </remarks>
        public const string ReviewInvalidApplicant = "barberRequest.review.invalidApplicant";

        /// <summary>
        /// Отказ без причины или с причиной из одних пробелов; <c>400</c>.
        /// </summary>
        public const string RejectionReasonRequired = "barberRequest.rejection.reasonRequired";

        /// <summary>
        /// Причина отказа длиннее <c>500</c> символов; <c>400</c>.
        /// </summary>
        public const string RejectionReasonTooLong = "barberRequest.rejection.reasonTooLong";

        /// <summary>
        /// Фильтр статуса не <c>pending</c> и не <c>all</c>; <c>400</c>.
        /// </summary>
        public const string StatusInvalid = "barberRequest.list.status";

        /// <summary>
        /// Префикс кодов проверки размера страницы; полный код — <c>barberRequest.list.pageSize</c>.
        /// </summary>
        public const string PageSizePrefix = "barberRequest.list";

        /// <summary>
        /// Лимит keyset-страницы не положительный; <c>400</c>.
        /// </summary>
        public const string PageLimitInvalid = "barberRequest.page.limit";

        /// <summary>
        /// Префикс кодов сохранения заявки; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string AddPrefix = "barberRequest.add";

        /// <summary>
        /// Префикс кодов обновления заявки; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string UpdatePrefix = "barberRequest.update";

        /// <summary>
        /// Гонка двух подач на частичном уникальном индексе; <c>409</c>.
        /// </summary>
        public const string AddUniqueViolation = AddPrefix + ".uniqueViolation";

        /// <summary>
        /// Строку изменил или удалил параллельный запрос; <c>409</c>.
        /// </summary>
        public const string UpdateConcurrencyConflict = UpdatePrefix + ".concurrencyConflict";
    }

    /// <summary>
    /// Статистика барбера в кабинете мастера: разбор параметров периода и салона.
    /// </summary>
    /// <remarks>
    /// Ошибки чтения статистики отделены от <see cref="BarberRequest"/> и доменных кодов:
    /// это параметры конкретного эндпоинта, а не состояние заявки. Оба кода — <c>400</c>:
    /// неверный запрос, а не отсутствие ресурса, поэтому <c>404</c> у статистики нет.
    /// </remarks>
    public static class BarberStatistics
    {
        /// <summary>
        /// Период задан неверно: <c>from</c>/<c>to</c> отсутствуют, пусты, не в формате
        /// <c>yyyy-MM-dd</c>, начало позже конца или длина больше 366 дней; <c>400</c>,
        /// <c>invalidField = "from"</c>.
        /// </summary>
        /// <remarks>
        /// Один код на все случаи периода: клиенту достаточно показать ошибку у полей дат,
        /// а различать причины ему не нужно. Порядок проверок — сначала период, затем салон,
        /// поэтому при двух ошибках ответ несёт этот код.
        /// </remarks>
        public const string PeriodInvalid = "barber.statistics.period";

        /// <summary>
        /// Салон задан неверно: <c>salonId</c> не GUID, не существует или не принадлежит
        /// текущему мастеру; <c>400</c>, <c>invalidField = "salonId"</c>.
        /// </summary>
        /// <remarks>
        /// Кривой и чужой идентификатор неразличимы намеренно: ответ не должен работать
        /// oracle'ом и подтверждать существование чужих салонов.
        /// </remarks>
        public const string SalonInvalid = "barber.statistics.salon";
    }

    /// <summary>
    /// Пользователи.
    /// </summary>
    public static class User
    {
        /// <summary>
        /// Пользователя с указанным идентификатором или email нет; <c>404</c>.
        /// </summary>
        public const string NotFound = "user.notFound";

        /// <summary>
        /// Имя Telegram пользователя уже подтверждено, новый код не требуется; <c>409</c>.
        /// </summary>
        /// <remarks>
        /// Повтор должен возвращать конфликт, а не выдавать ссылку: иначе интерфейс показал бы,
        /// что владение именем ещё нужно доказывать, хотя оно уже подтверждено. Снять
        /// подтверждение можно только сменой имени (домен сбрасывает флаг).
        /// </remarks>
        public const string TelegramVerificationAlreadyVerified =
            "user.telegramVerification.alreadyVerified";

        /// <summary>
        /// Пользователя нет в узкой проекции проверки security stamp; <c>404</c>.
        /// </summary>
        public const string SecurityStampNotFound = "user.securityStamp.notFound";

        /// <summary>
        /// Email пуст или не является корректным адресом; <c>400</c>.
        /// </summary>
        public const string EmailInvalid = "user.email.invalid";

        /// <summary>
        /// Новый адрес при смене email пуст или имеет неверный синтаксис; <c>400</c>,
        /// <c>invalidField = "newEmail"</c>.
        /// </summary>
        public const string ChangeEmailNewEmail = "user.changeEmail.newEmail";

        /// <summary>
        /// Новый адрес совпадает с текущим после нормализации; <c>400</c>,
        /// <c>invalidField = "newEmail"</c>.
        /// </summary>
        public const string ChangeEmailSameEmail = "user.changeEmail.sameEmail";

        /// <summary>
        /// Адрес уже занят другим пользователем; <c>409</c>.
        /// </summary>
        /// <remarks>
        /// Возвращается и на запросе, и на подтверждении, включая проигранную гонку с
        /// уникальным индексом <c>ux_users_email</c>.
        /// </remarks>
        public const string ChangeEmailEmailTaken = "user.changeEmail.emailTaken";

        /// <summary>
        /// Номер страницы меньше единицы; <c>400</c>.
        /// </summary>
        public const string PagingPageInvalid = "user.paging.page";

        /// <summary>
        /// Размер страницы вне диапазона <c>1..200</c>; <c>400</c>.
        /// </summary>
        public const string PagingPageSizeInvalid = "user.paging.pageSize";

        /// <summary>
        /// Глубина offset-выдачи <c>page * pageSize</c> больше <c>10 000</c>; <c>400</c>.
        /// </summary>
        public const string PagingDepthInvalid = "user.paging.depth";

        /// <summary>
        /// Префикс кодов сохранения пользователя; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string AddPrefix = "user.add";

        /// <summary>
        /// Префикс кодов обновления пользователя; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string UpdatePrefix = "user.update";

        /// <summary>
        /// Префикс кодов удаления пользователя; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string DeletePrefix = "user.delete";

        /// <summary>
        /// Пользователь с таким email уже существует; <c>409</c>.
        /// </summary>
        public const string AddUniqueViolation = AddPrefix + ".uniqueViolation";

        /// <summary>
        /// Администратор пытается сменить роль себе; <c>409</c>.
        /// </summary>
        /// <remarks>
        /// Роль себе меняет другой администратор: иначе один промах в интерфейсе
        /// закрывает владельцу доступ к разделу, из которого он эту роль менял.
        /// </remarks>
        public const string RoleSelfChange = "user.role.self";

        /// <summary>
        /// Администратор пытается заблокировать собственный доступ; <c>409</c>.
        /// </summary>
        public const string DeactivationSelf = "user.deactivation.self";

        /// <summary>
        /// Операция оставила бы сервис без активного администратора; <c>409</c>.
        /// </summary>
        /// <remarks>
        /// Срабатывает и на снятие роли <c>Admin</c>, и на блокировку последнего активного
        /// администратора. Проверка выполняется под транзакционной блокировкой, поэтому два
        /// одновременных понижения не могут обнулить список администраторов.
        /// </remarks>
        public const string LastAdmin = "user.admin.last";

        /// <summary>
        /// Строку изменил или удалил параллельный запрос; <c>409</c>.
        /// </summary>
        public const string UpdateConcurrencyConflict = UpdatePrefix + ".concurrencyConflict";

        /// <summary>
        /// Аватара нет — проверять нечего; <c>409</c>.
        /// </summary>
        /// <remarks>
        /// Отдельный код от <c>user.blockAvatar.noAvatar</c>: там ошибка административного
        /// скрытия, здесь — решения о проверке. Клиент показывает разные подсказки.
        /// </remarks>
        public const string AvatarModerationNoAvatar = "user.avatarModeration.noAvatar";

        /// <summary>
        /// Аватар уже не ждёт проверки; <c>409</c>.
        /// </summary>
        /// <remarks>
        /// Повторное решение по уже проверенному кадру — не <c>204</c>: интерфейс говорит
        /// «Фото уже проверено. Обновите список.» и перечитывает очередь.
        /// </remarks>
        public const string AvatarModerationInvalidStatus = "user.avatarModeration.invalidStatus";

        /// <summary>
        /// Причина отказа пуста или состоит из пробелов; <c>400</c>,
        /// <c>invalidField = "reason"</c>.
        /// </summary>
        public const string AvatarModerationReasonRequired = "user.avatarModeration.reasonRequired";

        /// <summary>
        /// Причина отказа длиннее <c>500</c> символов; <c>400</c>,
        /// <c>invalidField = "reason"</c>.
        /// </summary>
        public const string AvatarModerationReasonTooLong = "user.avatarModeration.reasonTooLong";
    }

    /// <summary>
    /// Админский список и карточка барберов.
    /// </summary>
    /// <remarks>
    /// Отдельные коды, потому что это отдельный эндпоинт: клиент различает ошибку фильтра
    /// админского списка и ошибку публичного поиска, хотя параметры похожи.
    /// </remarks>
    public static class AdminBarber
    {
        /// <summary>
        /// Фильтр статуса не <c>all</c>, <c>pending</c> или <c>hidden</c>; <c>400</c>.
        /// </summary>
        public const string StatusInvalid = "admin.barbers.status";

        /// <summary>
        /// Поисковая строка длиннее допустимой; <c>400</c>.
        /// </summary>
        public const string SearchTooLong = "admin.barbers.search";

        /// <summary>
        /// Идентификатор профиля в запросе пуст; <c>400</c>.
        /// </summary>
        public const string InvalidId = "admin.barbers.id";

        /// <summary>
        /// Лимит keyset-страницы не положительный; <c>400</c>.
        /// </summary>
        public const string PageLimitInvalid = "admin.barbers.page.limit";

        /// <summary>
        /// Префикс кодов проверки размера страницы; полный код — <c>admin.barbers.pageSize</c>.
        /// </summary>
        public const string PageSizePrefix = "admin.barbers";
    }

    /// <summary>
    /// Админские списки и карточки фотографий: аватары пользователей и портфолио барберов.
    /// </summary>
    /// <remarks>
    /// Отдельные коды от <see cref="AdminUser"/>, <see cref="AdminBarber"/> и
    /// <see cref="AdminCatalogue"/>: экран <c>/admin/photos</c> — отдельное чтение со своим
    /// курсором, поиском и размером страницы. Ошибки решений по кадру приходят из домена
    /// (<c>user.avatarModeration.*</c>, <c>portfolioPhoto.moderation.*</c>) и здесь
    /// не дублируются.
    /// </remarks>
    public static class AdminPhotos
    {
        /// <summary>
        /// Курсор очереди не разбирается; <c>400</c>.
        /// </summary>
        /// <remarks>
        /// Один код на обе вкладки: форма курсора общая, а сообщение не раскрывает,
        /// какие части строки не сошлись.
        /// </remarks>
        public const string Cursor = "admin.photos.cursor";

        /// <summary>
        /// Поисковая строка длиннее <c>100</c> символов; <c>400</c>.
        /// </summary>
        public const string SearchTooLong = "admin.photos.search";

        /// <summary>
        /// Лимит keyset-страницы не положительный; <c>400</c>.
        /// </summary>
        public const string PageLimitInvalid = "admin.photos.page.limit";

        /// <summary>
        /// Префикс кодов проверки размера страницы; полный код — <c>admin.photos.pageSize</c>.
        /// </summary>
        public const string PageSizePrefix = "admin.photos";
    }

    /// <summary>
    /// Админский список и карточка пользователей.
    /// </summary>
    /// <remarks>
    /// Отдельные коды от <see cref="User"/>: это отдельный эндпоинт, и клиент различает
    /// ошибку фильтра админского списка и ошибку операции над пользователем.
    /// </remarks>
    public static class AdminUser
    {
        /// <summary>
        /// Пользователя с указанным идентификатором нет; <c>404</c>.
        /// </summary>
        public const string NotFound = "admin.users.notFound";

        /// <summary>
        /// Фильтр статуса не <c>all</c>, <c>active</c>, <c>blocked</c> или <c>unverified</c>; <c>400</c>.
        /// </summary>
        public const string StatusInvalid = "admin.users.status";

        /// <summary>
        /// Фильтр роли не <c>all</c>, <c>Customer</c>, <c>Barber</c> или <c>Admin</c>; <c>400</c>.
        /// </summary>
        public const string RoleInvalid = "admin.users.role";

        /// <summary>
        /// Поисковая строка длиннее допустимой; <c>400</c>.
        /// </summary>
        public const string SearchTooLong = "admin.users.search";

        /// <summary>
        /// Идентификатор пользователя в запросе пуст; <c>400</c>.
        /// </summary>
        public const string InvalidId = "admin.users.id";

        /// <summary>
        /// Лимит keyset-страницы не положительный; <c>400</c>.
        /// </summary>
        public const string PageLimitInvalid = "admin.users.page.limit";

        /// <summary>
        /// Префикс кодов проверки размера страницы; полный код — <c>admin.users.pageSize</c>.
        /// </summary>
        public const string PageSizePrefix = "admin.users";
    }

    /// <summary>
    /// Админское чтение каталога: услуги, специализации и салоны.
    /// </summary>
    /// <remarks>
    /// Отдельные коды от публичных чтений справочников: это отдельный эндпоинт с фильтром
    /// статуса и поиском. Ошибки операций над строкой приходят с кодами агрегатов
    /// (<c>salon.timeZoneId.unknown</c>, <c>specialization.create.nameTaken</c> и так далее):
    /// мутации остаются на существующих контроллерах.
    /// </remarks>
    public static class AdminCatalogue
    {
        /// <summary>
        /// Фильтр статуса не <c>all</c>, не <c>active</c> и не <c>hidden</c>; <c>400</c>.
        /// </summary>
        /// <remarks>
        /// Для салонов допустим ещё <c>pending</c> — очередь модерации. Услуги и специализации
        /// модерации не имеют и отвечают на <c>pending</c> этой же ошибкой.
        /// </remarks>
        public const string StatusInvalid = "admin.catalogue.status";

        /// <summary>
        /// Поисковая строка длиннее <c>100</c> символов; <c>400</c>.
        /// </summary>
        public const string SearchTooLong = "admin.catalogue.search";
    }

    /// <summary>
    /// Админское чтение журнала изменений.
    /// </summary>
    /// <remarks>
    /// Журнал только читается, поэтому кодов мутаций здесь нет. Ошибки фильтров отделены
    /// от <see cref="AdminUser"/> и <see cref="AdminCatalogue"/>: клиент различает ошибку
    /// фильтра журнала и ошибку другого административного списка.
    /// Курсор журнала держит собственный код <c>admin.audit.cursor.invalid</c>
    /// в <c>AdminAuditCursor</c>, как и остальные курсоры.
    /// </remarks>
    public static class AdminAudit
    {
        /// <summary>
        /// Фильтр типа не <c>all</c>, <c>user</c>, <c>barber_profile</c>, <c>review</c>,
        /// <c>salon</c>, <c>hair_service</c>, <c>specialization</c> или <c>booking</c>; <c>400</c>.
        /// </summary>
        public const string EntityTypeInvalid = "admin.audit.entityType";

        /// <summary>
        /// Подстрока email автора длиннее <c>100</c> символов; <c>400</c>.
        /// </summary>
        public const string ActorTooLong = "admin.audit.actor";

        /// <summary>
        /// Дата периода не в формате <c>yyyy-MM-dd</c> или начало позже конца; <c>400</c>.
        /// </summary>
        public const string PeriodInvalid = "admin.audit.period";

        /// <summary>
        /// Лимит keyset-страницы не положительный; <c>400</c>.
        /// </summary>
        public const string PageLimitInvalid = "admin.audit.page.limit";

        /// <summary>
        /// Префикс кодов проверки размера страницы; полный код — <c>admin.audit.pageSize</c>.
        /// </summary>
        public const string PageSizePrefix = "admin.audit";
    }

    /// <summary>
    /// Админское чтение броней: список поддержки и карточка визита.
    /// </summary>
    /// <remarks>
    /// Отдельные коды от <see cref="Booking"/>: это отдельный эндпоинт, и клиент различает
    /// ошибку фильтра админского списка и ошибку операции над бронью. Мутаций здесь нет —
    /// отмена и неявка остаются на существующих действиях <c>BookingsController</c>
    /// и отвечают кодами агрегата (<c>booking.cancel.invalidStatus</c> и другими).
    /// Курсор броней держит собственный код <c>admin.bookings.cursor.invalid</c>
    /// в <c>AdminBookingCursor</c>, как и остальные курсоры.
    /// </remarks>
    public static class AdminBooking
    {
        /// <summary>
        /// Брони с указанным идентификатором нет; <c>404</c>.
        /// </summary>
        public const string NotFound = "admin.bookings.notFound";

        /// <summary>
        /// Фильтр статуса не <c>all</c> и не имя <c>BookingStatus</c>; <c>400</c>.
        /// </summary>
        /// <remarks>
        /// Числа вроде <c>0</c> отвергаются: контракт принимает только имена статусов,
        /// хотя <see cref="Enum.TryParse{TEnum}(string, bool, out TEnum)"/> принял бы и число.
        /// </remarks>
        public const string StatusInvalid = "admin.bookings.status";

        /// <summary>
        /// Поисковая строка длиннее <c>100</c> символов; <c>400</c>.
        /// </summary>
        public const string SearchTooLong = "admin.bookings.search";

        /// <summary>
        /// Лимит keyset-страницы не положительный; <c>400</c>.
        /// </summary>
        public const string PageLimitInvalid = "admin.bookings.page.limit";

        /// <summary>
        /// Префикс кодов проверки размера страницы; полный код — <c>admin.bookings.pageSize</c>.
        /// </summary>
        public const string PageSizePrefix = "admin.bookings";
    }

    /// <summary>
    /// Админская статистика сервиса.
    /// </summary>
    /// <remarks>
    /// У статистики один код ошибки: период. Даты обязательны, формат — <c>yyyy-MM-dd</c>,
    /// начало не позже конца, длина не больше 366 дней. Мутаций у раздела нет, поэтому
    /// кодов записи здесь не появляется.
    /// </remarks>
    public static class AdminStatistics
    {
        /// <summary>
        /// Период отсутствует, не в формате <c>yyyy-MM-dd</c>, начало позже конца
        /// или длиннее 366 дней; <c>400</c>.
        /// </summary>
        public const string PeriodInvalid = "admin.statistics.period";
    }

    /// <summary>
    /// Салоны.
    /// </summary>
    public static class Salon
    {
        /// <summary>
        /// Салона с указанным идентификатором нет; <c>404</c>.
        /// </summary>
        public const string NotFound = "salon.notFound";

        /// <summary>
        /// Город пуст или состоит из пробелов; <c>400</c>.
        /// </summary>
        public const string CityInvalid = "salon.city.invalid";

        /// <summary>
        /// Фильтр каталога по городу длиннее <c>100</c> символов; <c>400</c>.
        /// </summary>
        public const string DirectoryCityInvalid = "salon.directory.city";

        /// <summary>
        /// Поисковая строка каталога длиннее <c>100</c> символов; <c>400</c>.
        /// </summary>
        public const string DirectorySearchInvalid = "salon.directory.search";

        /// <summary>
        /// Номер страницы меньше единицы; <c>400</c>.
        /// </summary>
        public const string PagingPageInvalid = "salon.paging.page";

        /// <summary>
        /// Размер страницы вне диапазона <c>1..200</c>; <c>400</c>.
        /// </summary>
        public const string PagingPageSizeInvalid = "salon.paging.pageSize";

        /// <summary>
        /// Префикс кодов сохранения салона; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string AddPrefix = "salon.add";

        /// <summary>
        /// Префикс кодов обновления салона; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string UpdatePrefix = "salon.update";

        /// <summary>
        /// Префикс кодов удаления салона; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string DeletePrefix = "salon.delete";

        /// <summary>
        /// Салон с такими уникальными значениями уже существует; <c>409</c>.
        /// </summary>
        public const string AddUniqueViolation = AddPrefix + ".uniqueViolation";

        /// <summary>
        /// Строку изменил или удалил параллельный запрос; <c>409</c>.
        /// </summary>
        public const string UpdateConcurrencyConflict = UpdatePrefix + ".concurrencyConflict";

        /// <summary>
        /// Повторное решение по салону, который уже не ждёт проверки; <c>409</c>.
        /// </summary>
        public const string ReviewInvalidStatus = "salon.review.invalidStatus";

        /// <summary>
        /// Причина отказа пуста или состоит из пробелов; <c>400</c>.
        /// </summary>
        public const string RejectReasonRequired = "salon.reject.reasonRequired";

        /// <summary>
        /// Причина отказа длиннее <c>500</c> символов; <c>400</c>.
        /// </summary>
        public const string RejectReasonTooLong = "salon.reject.reasonTooLong";

        /// <summary>
        /// Попытка включить салон, который не прошёл модерацию; <c>409</c>.
        /// </summary>
        public const string ActivationNotApproved = "salon.activation.notApproved";

        /// <summary>
        /// Барбер с выключенным профилем не может быть прикреплён к салону; <c>409</c>.
        /// </summary>
        public const string BarberInactive = "salon.barbers.inactive";

        /// <summary>
        /// Email для прикрепления барбера пуст, не является адресом или длиннее предела; <c>400</c>.
        /// </summary>
        public const string BarberEmailInvalid = "salon.barbers.email.invalid";

        /// <summary>
        /// Пользователя с таким email нет; <c>404</c>.
        /// </summary>
        public const string BarberEmailNotFound = "salon.barbers.email.notFound";

        /// <summary>
        /// Пользователь с таким email существует, но его роль — не <c>Barber</c>; <c>409</c>.
        /// </summary>
        public const string BarberNotBarber = "salon.barbers.notBarber";

        /// <summary>
        /// Учётная запись пользователя с таким email выключена; <c>409</c>.
        /// </summary>
        public const string BarberAccountInactive = "salon.barbers.accountInactive";

        /// <summary>
        /// Попытка убрать владельца салона из его же салона; <c>409</c>.
        /// </summary>
        public const string BarberOwnerImmutable = "salon.barbers.owner";

        /// <summary>
        /// Поиск барбера для прикрепления короче трёх символов; <c>400</c>.
        /// </summary>
        public const string BarberSearchTooShort = "salon.barbers.search.tooShort";

        /// <summary>
        /// Поиск барбера для прикрепления длиннее ста символов; <c>400</c>.
        /// </summary>
        public const string BarberSearchTooLong = "salon.barbers.search.tooLong";
    }

    /// <summary>
    /// Справочник услуг.
    /// </summary>
    public static class HairService
    {
        /// <summary>
        /// Услуги с указанным идентификатором нет; <c>404</c>.
        /// </summary>
        public const string NotFound = "hairService.notFound";

        /// <summary>
        /// Категория услуги не определена; <c>400</c>.
        /// </summary>
        public const string CategoryInvalid = "hairService.category.invalid";

        /// <summary>
        /// Специализации, указанной при создании или правке услуги, нет в справочнике; <c>404</c>.
        /// </summary>
        /// <remarks>
        /// Ссылка на чужой агрегат проверяется в Application до вставки — в стиле остальных
        /// reference-проверок (<c>barberProfile.addService.hairServiceNotFound</c>).
        /// Внешний ключ <c>fk_hair_services_specializations_specialization_id</c> — последняя линия.
        /// </remarks>
        public const string SpecializationNotFound = "hairService.specialization.notFound";

        /// <summary>
        /// Номер страницы меньше единицы; <c>400</c>.
        /// </summary>
        public const string PagingPageInvalid = "hairService.paging.page";

        /// <summary>
        /// Размер страницы вне диапазона <c>1..200</c>; <c>400</c>.
        /// </summary>
        public const string PagingPageSizeInvalid = "hairService.paging.pageSize";

        /// <summary>
        /// Префикс кодов сохранения услуги; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string AddPrefix = "hairService.add";

        /// <summary>
        /// Префикс кодов обновления услуги; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string UpdatePrefix = "hairService.update";

        /// <summary>
        /// Префикс кодов удаления услуги; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string DeletePrefix = "hairService.delete";

        /// <summary>
        /// Услуга с такими уникальными значениями уже существует; <c>409</c>.
        /// </summary>
        public const string AddUniqueViolation = AddPrefix + ".uniqueViolation";

        /// <summary>
        /// Строку изменил или удалил параллельный запрос; <c>409</c>.
        /// </summary>
        public const string UpdateConcurrencyConflict = UpdatePrefix + ".concurrencyConflict";
    }

    /// <summary>
    /// Справочник специализаций.
    /// </summary>
    public static class Specialization
    {
        /// <summary>
        /// Специализации с указанным идентификатором или именем нет; <c>404</c>.
        /// </summary>
        public const string NotFound = "specialization.notFound";

        /// <summary>
        /// Имя специализации пусто; <c>400</c>.
        /// </summary>
        public const string NameInvalid = "specialization.name.invalid";

        /// <summary>
        /// Номер страницы меньше единицы; <c>400</c>.
        /// </summary>
        public const string PagingPageInvalid = "specialization.paging.page";

        /// <summary>
        /// Размер страницы вне диапазона <c>1..200</c>; <c>400</c>.
        /// </summary>
        public const string PagingPageSizeInvalid = "specialization.paging.pageSize";

        /// <summary>
        /// Префикс кодов сохранения специализации; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string AddPrefix = "specialization.add";

        /// <summary>
        /// Префикс кодов обновления специализации; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string UpdatePrefix = "specialization.update";

        /// <summary>
        /// Префикс кодов удаления специализации; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string DeletePrefix = "specialization.delete";

        /// <summary>
        /// Специализация с таким именем уже существует; <c>409</c>.
        /// </summary>
        public const string AddUniqueViolation = AddPrefix + ".uniqueViolation";

        /// <summary>
        /// Строку изменил или удалил параллельный запрос; <c>409</c>.
        /// </summary>
        public const string UpdateConcurrencyConflict = UpdatePrefix + ".concurrencyConflict";
    }

    /// <summary>
    /// Отзывы.
    /// </summary>
    public static class Review
    {
        /// <summary>
        /// Отзыва с указанным идентификатором или бронью нет; <c>404</c>.
        /// </summary>
        public const string NotFound = "review.notFound";

        /// <summary>
        /// Номер страницы меньше единицы; <c>400</c>.
        /// </summary>
        public const string PagingPageInvalid = "review.paging.page";

        /// <summary>
        /// Размер страницы вне диапазона <c>1..200</c>; <c>400</c>.
        /// </summary>
        public const string PagingPageSizeInvalid = "review.paging.pageSize";

        /// <summary>
        /// Глубина offset-выдачи <c>page * pageSize</c> больше <c>10 000</c>; <c>400</c>.
        /// </summary>
        public const string PagingDepthInvalid = "review.paging.depth";

        /// <summary>
        /// Лимит keyset-страницы не положительный; <c>400</c>.
        /// </summary>
        public const string PageLimitInvalid = "review.page.limit";

        /// <summary>
        /// Размер страницы «мои отзывы» вне диапазона <c>1..100</c>; <c>400</c>.
        /// </summary>
        /// <remarks>
        /// Свой код, потому что это свой эндпоинт: клиент различает ошибку размера страницы
        /// в кабинете и в публичном списке, хотя параметр называется одинаково.
        /// </remarks>
        public const string GetMyReviewsPageSizeInvalid = "review.getMyReviews.pageSize";

        /// <summary>
        /// Префикс кодов сохранения отзыва; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string AddPrefix = "review.add";

        /// <summary>
        /// Префикс кодов обновления отзыва; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string UpdatePrefix = "review.update";

        /// <summary>
        /// Префикс кодов удаления отзыва; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string DeletePrefix = "review.delete";

        /// <summary>
        /// Второй отзыв на ту же бронь; <c>409</c>.
        /// </summary>
        public const string AddUniqueViolation = AddPrefix + ".uniqueViolation";

        /// <summary>
        /// Ключ идемпотентности создания отзыва длиннее <c>128</c> символов; <c>400</c>.
        /// </summary>
        public const string CreateIdempotencyKeyInvalid = "review.create.idempotencyKey";

        /// <summary>
        /// Тот же ключ идемпотентности с другим телом отзыва; <c>409</c>.
        /// </summary>
        public const string CreateIdempotencyConflict = "review.create.idempotencyConflict";

        /// <summary>
        /// Строку изменил или удалил параллельный запрос; <c>409</c>.
        /// </summary>
        public const string UpdateConcurrencyConflict = UpdatePrefix + ".concurrencyConflict";

        /// <summary>
        /// Удаляемый отзыв изменился после того, как клиент его прочитал; <c>409</c>.
        /// </summary>
        /// <remarks>
        /// Отдельный код от <see cref="UpdateConcurrencyConflict"/>: удаление — своя операция
        /// с собственным префиксом, и клиент различает конфликт правки и конфликт удаления.
        /// Вместе с кодом контроллер прикладывает актуальный снимок (<c>current</c>).
        /// </remarks>
        public const string DeleteConcurrencyConflict = DeletePrefix + ".concurrencyConflict";
    }

    /// <summary>
    /// Refresh-токены.
    /// </summary>
    public static class RefreshToken
    {
        /// <summary>
        /// Refresh-токена с указанным хешем нет; <c>404</c>.
        /// </summary>
        public const string NotFound = "refreshToken.notFound";

        /// <summary>
        /// Хеш refresh-токена пуст; <c>400</c>.
        /// </summary>
        public const string TokenHashInvalid = "refreshToken.tokenHash.invalid";

        /// <summary>
        /// Токен уже отозван параллельной ротацией; <c>409</c>.
        /// </summary>
        public const string AlreadyRotated = "refreshToken.rotate.alreadyRotated";

        /// <summary>
        /// Текущий токен не помечен отозванным перед ротацией; <c>400</c>.
        /// </summary>
        public const string RotateNotRevoked = "refreshToken.rotate.notRevoked";

        /// <summary>
        /// Префикс кодов сохранения токена; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string AddPrefix = "refreshToken.add";

        /// <summary>
        /// Префикс кодов ротации токена; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string RotatePrefix = "refreshToken.rotate";

        /// <summary>
        /// Префикс кодов отзыва токена; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string RevokePrefix = "refreshToken.revoke";

        /// <summary>
        /// Повтор хеша refresh-токена при вставке; <c>409</c>.
        /// </summary>
        public const string AddUniqueViolation = AddPrefix + ".uniqueViolation";
    }

    /// <summary>
    /// Общие коды, не принадлежащие одному агрегату.
    /// </summary>
    public static class Common
    {
        /// <summary>
        /// Лимит поиска барберов не положительный; <c>400</c>.
        /// </summary>
        public const string BarberSearchLimitInvalid = "barberSearch.search.limit";

        /// <summary>
        /// Время в фильтре поиска барберов не является временем суток в формате
        /// <c>HH:mm</c> или <c>HH:mm:ss</c>; <c>400</c>.
        /// </summary>
        /// <remarks>
        /// Отдельный код, а не framework-ошибка биндера: клиент различает кривой фильтр
        /// и серверный сбой и не показывает технический текст пользователю. Значение
        /// <c>time</c> — стенные часы салона, поэтому формат фиксирован, а не зависит
        /// от культуры запроса.
        /// </remarks>
        public const string BarberSearchTimeInvalid = "barberSearch.time.invalid";

        /// <summary>
        /// Тип заведения в фильтре поиска барберов не является известным именем enum; <c>400</c>.
        /// </summary>
        /// <remarks>
        /// Отдельный код, а не framework-ошибка биндера: клиент различает кривой фильтр
        /// и серверный сбой и не показывает технический текст пользователю.
        /// </remarks>
        public const string BarberSearchSalonTypeInvalid = "barberSearch.salonType.invalid";

        /// <summary>
        /// Геопозиция клиента в поиске барберов некорректна: передана половина пары,
        /// значение вне диапазона или не конечно; <c>400</c>.
        /// </summary>
        /// <remarks>
        /// Пара обязательна целиком: <c>latitude</c> без <c>longitude</c> (и наоборот) — ошибка,
        /// а не «сортировка не запрошена», иначе клиент молча получил бы не тот порядок.
        /// Поле в ответе — тот параметр, который нарушил правило.
        /// </remarks>
        public const string BarberSearchLocationInvalid = "barberSearch.location.invalid";

        /// <summary>
        /// У профиля барбера нет активного салона или указанный салон не активен; <c>404</c>.
        /// </summary>
        public const string BarberSlotsSalonNotFound = "barberSlots.salon.notFound";

        /// <summary>
        /// Профиль барбера не предоставляет указанную услугу для слотов; <c>404</c>.
        /// </summary>
        public const string BarberSlotsServiceNotFound = "barberSlots.service.notFound";

        /// <summary>
        /// Превышен лимит запросов; <c>429</c>.
        /// </summary>
        /// <remarks>
        /// Ответ приходит с заголовком <c>Retry-After</c> — секундами до сброса окна лимита.
        /// Клиент должен подождать и только потом повторять запрос, а не ретраить сразу:
        /// лимит записи защищает слоты и отзывы от мусорных операций.
        /// </remarks>
        public const string RateLimitExceeded = "rateLimit.exceeded";
    }

    /// <summary>
    /// Уведомления барберу: инбокс, настройки и канал Telegram.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Коды ошибок валидации полей живут в домене (<c>notification.create.*</c> и
    /// <c>notificationSettings.leadMinutes</c>/<c>notificationSettings.digestTime</c>) и в реестр
    /// не дублируются (AGENT.md §10.7): это ошибки правила, родившегося в агрегате.
    /// Здесь — коды операций Application: «не найдено», конфликт привязки и два исхода
    /// отправки в Telegram, на которые опирается обработчик доставки.
    /// </para>
    /// <para>
    /// Курсор инбокса держит собственный код <c>notification.cursor.invalid</c>
    /// в <c>BarberNotificationCursor</c>, как и остальные курсоры.
    /// </para>
    /// </remarks>
    public static class Notification
    {
        /// <summary>
        /// Уведомления с указанным идентификатором нет либо оно принадлежит другому барберу; <c>404</c>.
        /// </summary>
        /// <remarks>
        /// Ответ намеренно не различает «нет такого уведомления» и «это чужое уведомление»:
        /// проверка существования чужого инбокса была бы утечкой.
        /// </remarks>
        public const string NotFound = "notification.notFound";

        /// <summary>
        /// Телеграм-чат уже привязан к настройкам; повторная привязка не поддерживается; <c>409</c>.
        /// </summary>
        /// <remarks>
        /// Смена чата — отдельный срез: сначала нужно отвязать текущий (<c>POST .../telegram/unlink</c>).
        /// </remarks>
        public const string TelegramAlreadyLinked = "notification.telegram.alreadyLinked";

        /// <summary>
        /// Бот Telegram не настроен на сервере (нет токена или имени); <c>409</c>.
        /// </summary>
        /// <remarks>
        /// Защитный код: интерфейс не показывает рабочую кнопку «Подключить» при
        /// <c>botConfigured: false</c>. Если запрос всё же пришёл, сервер отвечает конфликтом,
        /// а не выдаёт ссылку на несуществующего бота.
        /// </remarks>
        public const string TelegramNotConfigured = "notification.telegram.notConfigured";

        /// <summary>
        /// Telegram отклонил чат (бот заблокирован, чат не найден); повторы бессмысленны.
        /// </summary>
        /// <remarks>
        /// Возвращает реализация <c>ITelegramSender</c> на <c>400</c>/<c>403</c> Bot API.
        /// Обработчик доставки переводит уведомление в <c>Skipped</c> и вызывает
        /// <c>UnlinkTelegram()</c>, чтобы не долбить мёртвый чат.
        /// </remarks>
        public const string TelegramChatUnavailable = "notification.telegram.chatUnavailable";

        /// <summary>
        /// Временная ошибка отправки (сеть, таймаут, <c>429</c>, <c>5xx</c>); попытка повторяется.
        /// </summary>
        public const string TelegramSendFailed = "notification.telegram.send";

        /// <summary>
        /// Ошибка исходящего запроса polling (<c>getUpdates</c>/<c>deleteWebhook</c>): сеть,
        /// таймаут или HTTP-ответ Bot API. Воркер логирует код и повторяет запрос с backoff.
        /// </summary>
        public const string TelegramPollingFailed = "notification.telegram.polling";

        /// <summary>
        /// Bot API ответил <c>409</c> на <c>getUpdates</c>: вебхук всё ещё зарегистрирован.
        /// Воркер повторно снимает вебхук через <c>deleteWebhook</c>, не удаляя очередь.
        /// </summary>
        public const string TelegramWebhookConflict = "notification.telegram.webhookConflict";

        /// <summary>
        /// Префикс кодов проверки размера страницы инбокса; полный код — <c>notification.list.pageSize</c>.
        /// </summary>
        public const string PageSizePrefix = "notification.list";

        /// <summary>
        /// Префикс кодов сохранения уведомления; к нему добавляется суффикс из фабрик.
        /// </summary>
        /// <remarks>
        /// Вставка идёт <c>ON CONFLICT DO NOTHING</c>, поэтому уникальность здесь не ошибка,
        /// а штатный ответ «строка уже есть». Префикс нужен для остальных ошибок сохранения
        /// (CHECK, NOT NULL) и для единообразия с другими репозиториями.
        /// </remarks>
        public const string UpdatePrefix = "notification.update";
    }

    /// <summary>
    /// Настройки напоминаний барбера.
    /// </summary>
    /// <remarks>
    /// Коды операций сохранения настроек. Ошибки правил (<c>notificationSettings.leadMinutes</c>
    /// и <c>notificationSettings.digestTime</c>) родились в домене и здесь не дублируются.
    /// </remarks>
    public static class NotificationSettings
    {
        /// <summary>
        /// Префикс кодов создания настроек; гонка первого чтения даёт
        /// <c>notificationSettings.add.uniqueViolation</c>.
        /// </summary>
        public const string AddPrefix = "notificationSettings.add";

        /// <summary>
        /// Гонка двух первых чтений: строку уже создал параллельный запрос; <c>409</c>.
        /// </summary>
        public const string AddUniqueViolation = AddPrefix + ".uniqueViolation";

        /// <summary>
        /// Префикс кодов обновления настроек; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string UpdatePrefix = "notificationSettings.update";
    }

    /// <summary>
    /// Настройки клиентского Telegram-чата.
    /// </summary>
    /// <remarks>
    /// Коды операций сохранения настроек. Ошибки правил (<c>clientTelegramSettings.*</c>)
    /// родились в домене и здесь не дублируются. Гонка первого запроса кода приходит как
    /// <c>clientTelegramSettings.add.uniqueViolation</c>; обработчик перечитывает уже
    /// созданную строку и выдаёт новый код, а не отдаёт <c>409</c> клиенту.
    /// </remarks>
    public static class ClientTelegramSettings
    {
        /// <summary>
        /// Префикс кодов создания настроек; гонка первого запроса кода даёт
        /// <c>clientTelegramSettings.add.uniqueViolation</c>.
        /// </summary>
        public const string AddPrefix = "clientTelegramSettings.add";

        /// <summary>
        /// Гонка двух первых запросов кода: строку уже создал параллельный запрос; <c>409</c>.
        /// </summary>
        public const string AddUniqueViolation = AddPrefix + ".uniqueViolation";

        /// <summary>
        /// Префикс кодов обновления настроек; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string UpdatePrefix = "clientTelegramSettings.update";
    }

    /// <summary>
    /// Push-уведомления клиенту: доставка через FCM и регистрация устройств.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Коды ошибок валидации токена и платформы живут в домене
    /// (<c>pushDeviceToken.token.invalid</c>, <c>pushDeviceToken.token.tooLong</c>,
    /// <c>pushDeviceToken.platform.unknown</c>, <c>pushNotification.create.*</c>) и здесь
    /// не дублируются (AGENT.md §10.7).
    /// </para>
    /// <para>
    /// Три кода доставки — служебные: клиентских ответов у push-очереди нет, они попадают
    /// в <c>PushNotification.LastError</c> и в журнал. Регистрация устройства отвечает
    /// <c>204</c> и этих кодов не возвращает.
    /// </para>
    /// </remarks>
    public static class Push
    {
        /// <summary>
        /// Временная ошибка отправки (сеть, таймаут, <c>429</c>, <c>5xx</c>); попытка
        /// повторяется.
        /// </summary>
        public const string Send = "push.send";

        /// <summary>
        /// Проблема с credentials (<c>401/403</c>) или транспорт не настроен; попытка
        /// повторяется.
        /// </summary>
        /// <remarks>
        /// Отдельный код от <see cref="Send"/>: по нему видно, что дело не в устройстве
        /// и не в сети, а в сервисном аккаунте, — это подсказка эксплуатации.
        /// </remarks>
        public const string Unavailable = "push.unavailable";

        /// <summary>
        /// FCM отверг токен как мёртвый (<c>UNREGISTERED</c> либо документированное сообщение
        /// о недействительном registration token); строка токена удаляется, повторять нечего.
        /// </summary>
        /// <remarks>
        /// Не любой <c>404</c> и не любой <c>400 INVALID_ARGUMENT</c>: те же коды FCM отдаёт
        /// на неверный проект и кривое тело запроса, и удалять устройства по ошибке
        /// конфигурации нельзя.
        /// </remarks>
        public const string TokenUnregistered = "push.tokenUnregistered";

        /// <summary>
        /// Префикс кодов сохранения напоминания; к нему добавляется суффикс из фабрик.
        /// </summary>
        /// <remarks>
        /// Вставка идёт <c>ON CONFLICT DO NOTHING</c> по <c>booking_id</c>, поэтому
        /// уникальность здесь не ошибка, а штатный ответ «строка уже есть».
        /// </remarks>
        public const string NotificationAddPrefix = "pushNotification.add";

        /// <summary>
        /// Префикс кодов обновления напоминания; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string NotificationUpdatePrefix = "pushNotification.update";

        /// <summary>
        /// Префикс кодов upsert устройства; к нему добавляется суффикс из фабрик.
        /// </summary>
        public const string DeviceTokenUpdatePrefix = "pushDeviceToken.update";
    }

    /// <summary>
    /// Подсказки города и адреса: валидация запроса и недоступность провайдера.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Оба эндпоинта проксируют подсказки от внешнего провайдера, поэтому ошибки делятся на
    /// две группы: ошибки ввода (<c>Error.Validation</c>, <c>400</c>, с <c>invalidField</c>)
    /// и недоступность (<c>Error.Conflict</c>, <c>409</c>). Коды валидации родились в
    /// Application (<c>AddressSuggestionQueryValidator</c>) и перечислены здесь, потому что
    /// клиент ветвится по ним.
    /// </para>
    /// <para>
    /// Ключ провайдера, запрос и адрес в тексты ошибок не попадают: клиенту достаточно кода.
    /// </para>
    /// </remarks>
    public static class AddressSuggestions
    {
        /// <summary>
        /// Запрос короче минимальной длины (у города и адреса пороги разные); <c>400</c>,
        /// <c>invalidField = "query"</c>.
        /// </summary>
        public const string QueryTooShort = "addressSuggestions.query.tooShort";

        /// <summary>
        /// Запрос длиннее <c>120</c> символов; <c>400</c>, <c>invalidField = "query"</c>.
        /// </summary>
        public const string QueryTooLong = "addressSuggestions.query.tooLong";

        /// <summary>
        /// Свободный текст города длиннее <c>100</c> символов; <c>400</c>,
        /// <c>invalidField = "city"</c>.
        /// </summary>
        public const string CityTooLong = "addressSuggestions.city.tooLong";

        /// <summary>
        /// <c>cityProviderId</c> длиннее <c>64</c> символов или содержит пробелы; <c>400</c>,
        /// <c>invalidField = "cityProviderId"</c>.
        /// </summary>
        /// <remarks>
        /// Это непрозрачный токен провайдера, а не <c>Guid</c>: формат не проверяется, поэтому
        /// второй провайдер с другими идентификаторами не потребует правки контракта.
        /// </remarks>
        public const string CityProviderIdInvalid = "addressSuggestions.cityProviderId";

        /// <summary>
        /// Подсказки выключены, ключ пуст или провайдер ответил ошибкой; <c>409</c>.
        /// </summary>
        /// <remarks>
        /// В <c>Shared.ErrorType</c> нет варианта «недоступно», а расширять его ради <c>503</c>
        /// нельзя. Тем же словом <c>unavailable</c> отвечают почта (<c>409</c>,
        /// <see cref="Auth.EmailVerificationUnavailable"/>) и push
        /// (<see cref="Push.Unavailable"/>), поэтому «провайдер недоступен» — конфликт состояния
        /// сервера, а не ошибка клиента.
        /// </remarks>
        public const string Unavailable = "addressSuggestions.unavailable";
    }

    /// <summary>
    /// Вход по 4-значному коду: регистрация привязки устройства, разблокировка и её снятие.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Неизвестная привязка, чужой ключ устройства и неверный код дают один и тот же ответ
    /// <see cref="Invalid"/>: иначе по ответу можно было бы перечислять устройства. Расширение
    /// <c>attemptsLeft</c> приходит только тогда, когда ключ устройства совпал и остался
    /// неверным лишь код, — до этого сервер не подтверждает существование привязки.
    /// </para>
    /// <para>
    /// <see cref="DeviceKeyFormat"/> и <see cref="DeviceTaken"/> — единственные коды сверх
    /// контракта мобильного клиента: без первого битый base64 давал бы <c>500</c>, без второго
    /// занятый чужим устройством <c>deviceId</c> пришлось бы называть лимитом. Ни один из них
    /// не ломает уже отгруженный клиент: любой <c>400</c>/<c>409</c> вне известного набора
    /// он показывает как общий отказ.
    /// </para>
    /// </remarks>
    public static class QuickSignIn
    {
        /// <summary>
        /// Код не соответствует формату: ровно 4 ASCII-цифры; <c>400</c>,
        /// <c>invalidField = "pin"</c>.
        /// </summary>
        /// <remarks>
        /// Проверяется до хеширования: PBKDF2 не должен тратиться на заведомо кривой ввод.
        /// </remarks>
        public const string PinFormat = "quickSignIn.pin.format";

        /// <summary>
        /// Ключ устройства не является base64 или после декодирования не равен 32 байтам;
        /// <c>400</c>, <c>invalidField = "deviceKey"</c>.
        /// </summary>
        public const string DeviceKeyFormat = "quickSignIn.deviceKey.format";

        /// <summary>
        /// Неверный код, неизвестная привязка или чужой (битый) ключ устройства — один ответ
        /// без различения причины; <c>400</c>.
        /// </summary>
        /// <remarks>
        /// Расширение <c>attemptsLeft</c> кладётся только при совпавшем ключе и неверном коде:
        /// иначе ответ выдавал бы, существует ли привязка.
        /// </remarks>
        public const string Invalid = "quickSignIn.invalid";

        /// <summary>
        /// Привязка отозвана: три неудачи подряд, смена пароля или явный отзыв; <c>410</c>.
        /// </summary>
        /// <remarks>
        /// <c>410</c>, а не <c>409</c>/<c>404</c>: привязка существовала и больше не действует,
        /// и клиент по этому коду стирает её со своего диска.
        /// </remarks>
        public const string Revoked = "quickSignIn.revoked";

        /// <summary>
        /// У пользователя уже 5 активных привязок; <c>409</c>.
        /// </summary>
        /// <remarks>
        /// Повторная регистрация живой привязки слот не занимает, отозванная — занимает.
        /// </remarks>
        public const string DeviceLimit = "quickSignIn.device.limit";

        /// <summary>
        /// <c>deviceId</c> уже принадлежит другому пользователю; <c>409</c>.
        /// </summary>
        /// <remarks>
        /// Отдельный код, а не <see cref="DeviceLimit"/>: чужой <c>deviceId</c> — не про предел
        /// числа устройств, и пользователю нужно другое объяснение.
        /// </remarks>
        public const string DeviceTaken = "quickSignIn.device.taken";
    }

    /// <summary>
    /// Обращения в поддержку: клиентский чат и очередь операторов.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Единый префикс <c>support.</c> для клиентских и админских чтений: админских кодов
    /// <c>admin.support.*</c> нет, чтобы клиент ветвился по одной семье. Коды валидации полей
    /// (<c>support.topic.invalid</c>, <c>support.message.empty</c>, <c>support.message.tooLong</c>,
    /// <c>support.message.clientMessageId.invalid</c>) родились в домене и продублированы здесь
    /// как публичный контракт: имена закреплены тестами.
    /// </para>
    /// <para>
    /// <c>support.request.invalidStatus</c> используется дважды: как <c>400</c> для неизвестного
    /// фильтра очереди <c>status</c> и как <c>409</c> для недопустимого перехода закрытия или
    /// переоткрытия. Статус определяет <c>ErrorType</c>, а не код.
    /// </para>
    /// <para>
    /// Проигранная оптимистическая блокировка <c>xmin</c> — <c>409 support.request.conflict</c>,
    /// а не <c>500</c>: строка обращения изменена параллельным запросом.
    /// </para>
    /// </remarks>
    public static class Support
    {
        /// <summary>Тема обращения не является значением <c>SupportTopic</c>; <c>400</c>.</summary>
        public const string TopicInvalid = "support.topic.invalid";

        /// <summary>Текст сообщения пуст или состоит из пробелов; <c>400</c>.</summary>
        public const string MessageEmpty = "support.message.empty";

        /// <summary>Текст сообщения длиннее 2000 символов; <c>400</c>.</summary>
        public const string MessageTooLong = "support.message.tooLong";

        /// <summary>
        /// <c>clientMessageId</c> пуст, состоит из пробелов или длиннее 64 символов; <c>400</c>.
        /// </summary>
        public const string ClientMessageIdInvalid =
            "support.message.clientMessageId.invalid";

        /// <summary>Размер страницы вне диапазона <c>1..100</c>; <c>400</c>.</summary>
        public const string PageSizeInvalid = "support.pageSize";

        /// <summary>Лимит keyset-страницы не положительный; <c>400</c>.</summary>
        public const string PageLimitInvalid = "support.page.limit";

        /// <summary>Курсор не разбирается или принадлежит другому фильтру; <c>400</c>.</summary>
        public const string CursorInvalid = "support.cursor.invalid";

        /// <summary>
        /// Обращения нет либо оно чужое; <c>404</c>. Чужое и несуществующее неразличимы.
        /// </summary>
        public const string NotFound = "support.request.notFound";

        /// <summary>У пользователя уже есть активное обращение; <c>409</c>.</summary>
        public const string AlreadyActive = "support.request.alreadyActive";

        /// <summary>
        /// Ключ идемпотентности создания обращения длиннее <c>128</c> символов; <c>400</c>.
        /// </summary>
        public const string RequestIdempotencyKeyInvalid = "support.request.idempotencyKey";

        /// <summary>
        /// Тот же ключ идемпотентности с другим телом обращения; <c>409</c>.
        /// </summary>
        public const string RequestIdempotencyConflict = "support.request.idempotencyConflict";

        /// <summary>Обращение закрыто, новые сообщения запрещены обеим сторонам; <c>409</c>.</summary>
        public const string Closed = "support.request.closed";

        /// <summary>
        /// Недопустимый статус: неизвестный фильтр очереди (<c>400</c>) либо закрытие уже
        /// закрытого / переоткрытие активного обращения (<c>409</c>).
        /// </summary>
        public const string InvalidStatus = "support.request.invalidStatus";

        /// <summary>
        /// Строку изменил или удалил параллельный запрос (<c>xmin</c>); <c>409</c>.
        /// </summary>
        public const string Conflict = "support.request.conflict";

        /// <summary>Префикс кодов создания обращения; к нему добавляется суффикс из фабрик.</summary>
        public const string AddPrefix = "support.add";

        /// <summary>Префикс кодов обновления обращения; к нему добавляется суффикс из фабрик.</summary>
        public const string UpdatePrefix = "support.update";

        /// <summary>
        /// Гонка двух созданий на частичном уникальном индексе активного обращения; <c>409</c>.
        /// </summary>
        public const string AddUniqueViolation = AddPrefix + ".uniqueViolation";

        /// <summary>
        /// Гонка двух сообщений с одним <c>clientMessageId</c>; <c>409</c> до перечитывания
        /// существующего сообщения обработчиком.
        /// </summary>
        public const string UpdateUniqueViolation = UpdatePrefix + ".uniqueViolation";

        /// <summary>Проигранная оптимистическая блокировка обновления; <c>409</c>.</summary>
        public const string UpdateConcurrencyConflict = UpdatePrefix + ".concurrencyConflict";
    }

    /// <summary>
    /// Delta-синхронизация пользовательских данных: курсор, лимит страницы и сброс.
    /// </summary>
    /// <remarks>
    /// Ошибки delta — обычный <c>ProblemDetails</c> с <c>errorCodes</c>, без расширения
    /// <c>current</c>. <c>sync.cursor.reset</c> — не ошибка данных: клиент начинает полную
    /// синхронизацию нового поколения, не стирая старые строки до её завершения.
    /// </remarks>
    public static class Sync
    {
        /// <summary>
        /// Курсор не декодируется: не base64url, не JSON, неверный формат или поля; <c>400</c>.
        /// </summary>
        /// <remarks>
        /// Отдельный код от сброса: битый курсор — ошибка клиента или транспорта, а не
        /// смена эпохи. Клиент в обоих случаях начинает полную синхронизацию, но различает их в логах.
        /// </remarks>
        public const string CursorInvalid = "sync.cursor.invalid";

        /// <summary>
        /// Курсор относится к другому пользователю, ресурсу или эпохе либо имеет неизвестную
        /// версию формата; <c>409</c>.
        /// </summary>
        /// <remarks>
        /// Сервер не возвращает данные: чужим курсором нельзя открыть чужие строки, а после
        /// смены <c>Sync:CurrentEpoch</c> клиент обязан сделать полную синхронизацию.
        /// </remarks>
        public const string CursorReset = "sync.cursor.reset";

        /// <summary>
        /// Лимит страницы вне диапазона <c>1..200</c>; <c>400</c>.
        /// </summary>
        public const string LimitInvalid = "sync.limit.invalid";
    }

    /// <summary>
    /// Суффикс нарушения уникальности; <c>409</c>.
    /// </summary>
    /// <param name="codePrefix">Префикс операции, например <c>booking.add</c>.</param>
    /// <returns>Полный публичный код, например <c>booking.add.uniqueViolation</c>.</returns>
    public static string UniqueViolation(string codePrefix) => codePrefix + ".uniqueViolation";

    /// <summary>
    /// Суффикс пересечения периодов (exclusion-ограничение); <c>409</c>.
    /// </summary>
    /// <param name="codePrefix">Префикс операции, например <c>booking.add</c>.</param>
    /// <returns>Полный публичный код, например <c>booking.add.overlap</c>.</returns>
    public static string Overlap(string codePrefix) => codePrefix + ".overlap";

    /// <summary>
    /// Суффикс взаимной блокировки транзакций; <c>409</c>.
    /// </summary>
    /// <param name="codePrefix">Префикс операции, например <c>booking.add</c>.</param>
    /// <returns>Полный публичный код, например <c>booking.add.deadlock</c>.</returns>
    public static string Deadlock(string codePrefix) => codePrefix + ".deadlock";

    /// <summary>
    /// Суффикс истёкшего <c>lock_timeout</c>; <c>409</c>.
    /// </summary>
    /// <param name="codePrefix">Префикс операции, например <c>booking.add</c>.</param>
    /// <returns>Полный публичный код, например <c>booking.add.lockTimeout</c>.</returns>
    public static string LockTimeout(string codePrefix) => codePrefix + ".lockTimeout";

    /// <summary>
    /// Суффикс нарушения внешнего ключа; <c>409</c>.
    /// </summary>
    /// <param name="codePrefix">Префикс операции, например <c>booking.add</c>.</param>
    /// <returns>Полный публичный код, например <c>booking.add.foreignKeyViolation</c>.</returns>
    public static string ForeignKeyViolation(string codePrefix)
        => codePrefix + ".foreignKeyViolation";

    /// <summary>
    /// Суффикс нарушения check-ограничения; <c>400</c>.
    /// </summary>
    /// <param name="codePrefix">Префикс операции, например <c>booking.add</c>.</param>
    /// <returns>Полный публичный код, например <c>booking.add.checkViolation</c>.</returns>
    public static string CheckViolation(string codePrefix) => codePrefix + ".checkViolation";

    /// <summary>
    /// Суффикс нарушения NOT NULL; <c>400</c>.
    /// </summary>
    /// <param name="codePrefix">Префикс операции, например <c>booking.add</c>.</param>
    /// <returns>Полный публичный код, например <c>booking.add.notNullViolation</c>.</returns>
    public static string NotNullViolation(string codePrefix) => codePrefix + ".notNullViolation";

    /// <summary>
    /// Суффикс проигранной оптимистической блокировки; <c>409</c>.
    /// </summary>
    /// <param name="codePrefix">Префикс операции, например <c>booking.update</c>.</param>
    /// <returns>Полный публичный код, например <c>booking.update.concurrencyConflict</c>.</returns>
    public static string ConcurrencyConflict(string codePrefix)
        => codePrefix + ".concurrencyConflict";
}
