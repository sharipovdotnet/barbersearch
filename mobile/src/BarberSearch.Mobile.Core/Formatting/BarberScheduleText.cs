using System.Globalization;
using System.Net;
using BarberSearch.Contracts.BarberProfiles.BarberSchedule;
using BarberSearch.Domain.Bookings;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Localization;

namespace BarberSearch.Mobile.Core.Formatting;

/// <summary>
/// Результат неудачной записи расписания: текст для человека и признак конфликта.
/// </summary>
/// <remarks>
/// <para>
/// Конфликт — не ошибка: сервер отказался сохранять правку только потому, что активные визиты
/// выйдут за новые часы. Экрану нужно не сообщение, а диалог подтверждения, поэтому одной
/// строки мало: вместе с текстом возвращается <see cref="IsConflict"/>, по которому экран
/// решает, показать причину или спросить «Всё равно сохранить?».
/// </para>
/// <para>
/// Пустой <see cref="Message"/> не бывает: если конфликтов в ответе нет, текст говорит, что
/// записи изменились, — молчаливая неудача хуже неточной формулировки.
/// </para>
/// </remarks>
/// <param name="Message">Текст причины для человека.</param>
/// <param name="IsConflict">
/// Сервер ответил <c>409</c>: правку можно повторить с <c>force</c>.
/// </param>
public sealed record ScheduleWriteFailure(string Message, bool IsConflict);

/// <summary>
/// Тексты раздела «Расписание»: дни недели, даты, интервалы и ошибки записи.
/// </summary>
/// <remarks>
/// <para>
/// Формулировки повторяют веб (<c>frontend/src/lib/barber-schedule.ts</c>,
/// <c>barber-week-schedule.tsx</c>, <c>barber-schedule-exceptions.tsx</c>,
/// <c>barber-time-offs.tsx</c>), но собраны в Core: страница не форматирует строки сама.
/// </para>
/// <para>
/// Время недели и исключений — локальное время салона, его нельзя пересчитывать в пояс
/// телефона. Поэтому <see cref="TimeRange"/> печатает <see cref="TimeOnly"/> как есть, а
/// <see cref="TimeOffRange"/> переводит UTC-инстанты отпуска в пояс салона.
/// </para>
/// <para>
/// Сообщения сервера (<c>detail</c>) человеку не показываются: они английские и написаны для
/// разработчика. Экран выбирает русскую строку по публичному коду ошибки, а незнакомый ответ
/// сводит к подписи раздела.
/// </para>
/// </remarks>
public static class BarberScheduleText
{
    /// <summary>
    /// Максимальная длина пометки исключения или отпуска — та же, что проверяет сервер.
    /// </summary>
    public const int ReasonMaxLength = 500;

    /// <summary>
    /// Длина недели: рамку образует только полный набор дней.
    /// </summary>
    private const int WeekLength = 7;

    /// <summary>
    /// Русские подписи дней недели; порядок задаётся вызывающим кодом, а не словарём.
    /// </summary>
    private static readonly Dictionary<DayOfWeek, string> Weekdays = new()
    {
        [DayOfWeek.Monday] = "Понедельник",
        [DayOfWeek.Tuesday] = "Вторник",
        [DayOfWeek.Wednesday] = "Среда",
        [DayOfWeek.Thursday] = "Четверг",
        [DayOfWeek.Friday] = "Пятница",
        [DayOfWeek.Saturday] = "Суббота",
        [DayOfWeek.Sunday] = "Воскресенье",
    };

    /// <summary>
    /// Короткие подписи дней для строки рамки: «пн», «вт»…
    /// </summary>
    /// <remarks>
    /// Строчные, как в вебе: рамка — это одна строка внутри подписи, а не заголовок дня.
    /// Литералы русские, как и остальные тексты этого среза; культура здесь ничего не решает.
    /// </remarks>
    private static readonly Dictionary<DayOfWeek, string> ShortWeekdays = new()
    {
        [DayOfWeek.Monday] = "пн",
        [DayOfWeek.Tuesday] = "вт",
        [DayOfWeek.Wednesday] = "ср",
        [DayOfWeek.Thursday] = "чт",
        [DayOfWeek.Friday] = "пт",
        [DayOfWeek.Saturday] = "сб",
        [DayOfWeek.Sunday] = "вс",
    };

    /// <summary>
    /// Причина транспортного сбоя — одна на чтение и запись.
    /// </summary>
    private static string NetworkValue =>
        Loc.T("Нет связи с сервером. Проверьте подключение и повторите попытку.");

    /// <summary>
    /// Ответ <c>429</c>: сервер просит подождать.
    /// </summary>
    private static string RateLimitValue =>
        Loc.T("Слишком много запросов. Подождите минуту и повторите.");

    /// <summary>
    /// Ответ <c>401</c>: токен истёк, нужен повторный вход.
    /// </summary>
    private static string SessionExpiredValue =>
        Loc.T("Сессия истекла — войдите снова.");

    /// <summary>
    /// Ответ <c>403</c>: расписание чужого профиля.
    /// </summary>
    private static string ForbiddenValue =>
        Loc.T("Расписание доступно только владельцу профиля.");

    /// <summary>
    /// Ответ <c>404</c>: профиль или салон исчезли.
    /// </summary>
    private static string NotFoundValue =>
        Loc.T("Профиль или салон не найдены. Обновите страницу.");

    /// <summary>
    /// <c>409</c> без разобранных конфликтов: записи успели измениться.
    /// </summary>
    /// <remarks>
    /// Единственный случай, когда конфликт есть, а показать его нечем: сервер отказал, но
    /// расширение <c>conflicts</c> пустое или нечитаемое. Повторять вслепую нельзя — человек
    /// должен перечитать расписание.
    /// </remarks>
    private static string StaleConflictsValue =>
        Loc.T("Расписание не сохранено: записи изменились, обновите страницу.");

    /// <summary>
    /// Подпись дня недели: «Понедельник»… «Воскресенье».
    /// </summary>
    /// <param name="dayOfWeek">День недели из ответа API.</param>
    /// <returns>Русская подпись; неизвестное значение показывается как есть.</returns>
    public static string Weekday(DayOfWeek dayOfWeek) =>
        Loc.T(Weekdays.TryGetValue(dayOfWeek, out var text) ? text : dayOfWeek.ToString());

    /// <summary>
    /// Календарная дата: «15 ноября 2026».
    /// </summary>
    /// <remarks>
    /// Год обязателен: исключения и отпуска живут на горизонте месяцев, и без года «15 ноября»
    /// ничего не говорит. «г.» не добавляется — это часть стандартного длинного формата, а не
    /// культура.
    /// </remarks>
    /// <param name="date">Локальная дата салона.</param>
    /// <returns>День, полный месяц и год.</returns>
    public static string Date(DateOnly date) => date.ToString("d MMMM yyyy", Loc.Culture);

    /// <summary>
    /// Часы работы: «10:00–20:00».
    /// </summary>
    /// <param name="start">Начало рабочего дня.</param>
    /// <param name="end">Окончание рабочего дня.</param>
    /// <returns>Время через среднее тире, как в макете.</returns>
    public static string TimeRange(TimeOnly start, TimeOnly end) => string.Concat(
        start.ToString("HH:mm", CultureInfo.InvariantCulture),
        "–",
        end.ToString("HH:mm", CultureInfo.InvariantCulture));

    /// <summary>
    /// Часы салона в порядке недели; пустой список — «часы не заданы».
    /// </summary>
    /// <remarks>
    /// <para>
    /// Рамка существует только при полной неделе: сервер присылает либо семь разных дней, либо
    /// <c>null</c>. Шесть дней, повтор дня или неизвестное значение дали бы частичную рамку,
    /// которая молча ограничивала бы мастера, поэтому такой ответ сводится к пустому списку —
    /// ровно как <c>parseSalonWorkingHours</c> в вебе.
    /// </para>
    /// <para>
    /// Порядок — понедельник первый: строка рамки не должна зависеть от порядка ответа.
    /// </para>
    /// </remarks>
    /// <param name="hours">Часы салона из ответа API; <c>null</c> — не заданы.</param>
    /// <returns>Семь дней, понедельник первый, или пустой список.</returns>
    public static IReadOnlyList<BarberScheduleDayResponse> SalonWorkingHours(
        IReadOnlyList<BarberScheduleDayResponse>? hours)
    {
        if (hours is null || hours.Count != WeekLength)
        {
            return [];
        }

        var byDay = new Dictionary<DayOfWeek, BarberScheduleDayResponse>(WeekLength);

        foreach (var day in hours)
        {
            if (day is null || WeekIndex(day.DayOfWeek) < 0 || byDay.ContainsKey(day.DayOfWeek))
            {
                return [];
            }

            byDay[day.DayOfWeek] = day;
        }

        return byDay.Count == WeekLength
            ? [.. hours.OrderBy(day => WeekIndex(day.DayOfWeek))]
            : [];
    }

    /// <summary>
    /// Рамка часов салона одной строкой: «Салон: пн–пт 10:00–20:00, вс — закрыт».
    /// </summary>
    /// <remarks>
    /// Одинаковые подряд идущие дни сворачиваются в интервал, поэтому неделя читается как
    /// расписание, а не как семь повторов. Выходной день показывает «закрыт», а не часы:
    /// время выходного на сервере — <c>00:00</c>, и печатать его нельзя.
    /// </remarks>
    /// <param name="workingHours">Часы салона; <c>null</c> или неполная неделя — не заданы.</param>
    /// <returns>Строка рамки или «Часы салона не заданы».</returns>
    public static string SalonFrame(IReadOnlyList<BarberScheduleDayResponse>? workingHours)
    {
        var hours = SalonWorkingHours(workingHours);

        if (hours.Count != WeekLength)
        {
            return "Часы салона не заданы";
        }

        var groups = new List<string>(WeekLength);
        var index = 0;

        while (index < hours.Count)
        {
            var first = hours[index];
            var end = index + 1;

            while (end < hours.Count && HasSameSalonHours(first, hours[end]))
            {
                end++;
            }

            groups.Add(SalonFrameGroup(hours, index, end));
            index = end;
        }

        return string.Concat("Салон: ", string.Join(", ", groups));
    }

    /// <summary>
    /// День мастера выходит за часы работы салона.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Правило то же, что у серверного <c>SalonHoursGuard</c>: касание границ — норма, выходной
    /// салона при рабочем дне мастера — нарушение, выходной мастера — нет: в закрытый день он
    /// и так не принимает.
    /// </para>
    /// <para>
    /// Выходной салона важнее времён: показывать «открывается» и «закрывается» в день, когда
    /// салон не работает, нечего.
    /// </para>
    /// </remarks>
    /// <param name="day">День мастера из редактора.</param>
    /// <param name="salonDay">Тот же день в часах салона; <c>null</c> — рамки нет.</param>
    /// <returns><c>true</c>, если день за рамкой.</returns>
    public static bool IsOutsideSalonHours(
        BarberScheduleDayResponse? day,
        BarberScheduleDayResponse? salonDay)
    {
        if (day is null || salonDay is null || day.IsDayOff)
        {
            return false;
        }

        return salonDay.IsDayOff
            || day.StartTime < salonDay.StartTime
            || day.EndTime > salonDay.EndTime;
    }

    /// <summary>
    /// Почему день мастера выходит за часы салона; пустая строка — день внутри рамки.
    /// </summary>
    /// <remarks>
    /// Как в вебе, причин может быть две — раннее открытие и позднее закрытие. Они печатаются
    /// двумя строками: на узком экране подпись переносится, и человеку видно обе границы сразу,
    /// а не по одной после каждой правки. Время — только <c>HH:mm</c> в инвариантной культуре:
    /// часовой пояс салона тут не пересчитывается, а культура телефона не должна менять вид.
    /// </remarks>
    /// <param name="day">День мастера из редактора.</param>
    /// <param name="salonDay">Тот же день в часах салона; <c>null</c> — рамки нет.</param>
    /// <returns>Причина или пустая строка.</returns>
    public static string SalonWarning(
        BarberScheduleDayResponse? day,
        BarberScheduleDayResponse? salonDay)
    {
        if (day is null || salonDay is null || !IsOutsideSalonHours(day, salonDay))
        {
            return string.Empty;
        }

        if (salonDay.IsDayOff)
        {
            return "Салон в этот день не работает";
        }

        var warnings = new List<string>(2);

        if (day.StartTime < salonDay.StartTime)
        {
            warnings.Add(string.Concat(
                "Салон открывается в ",
                Clock(salonDay.StartTime)));
        }

        if (day.EndTime > salonDay.EndTime)
        {
            warnings.Add(string.Concat(
                "Салон закрывается в ",
                Clock(salonDay.EndTime)));
        }

        return string.Join('\n', warnings);
    }

    /// <summary>
    /// Период отпуска: «15–17 ноября 2026» или «15 ноября — 2 декабря 2026».
    /// </summary>
    /// <remarks>
    /// <para>
    /// Верхняя граница периода исключающая: сервер хранит отпуск как «с 00:00 первого дня по
    /// 00:00 дня после последнего». Поэтому последний день — это <paramref name="end"/> минус
    /// секунда, а не сам <paramref name="end"/>: иначе недельный отпуск показался бы
    /// восьмидневным.
    /// </para>
    /// <para>
    /// Один месяц не повторяет месяц дважды, разные месяцы одного года не повторяют год, а
    /// разные годы печатаются целиком — так строка остаётся короткой и однозначной.
    /// </para>
    /// </remarks>
    /// <param name="start">Начало периода в UTC.</param>
    /// <param name="end">Окончание периода в UTC (исключающее).</param>
    /// <param name="timeZone">Пояс салона; <c>null</c> — UTC.</param>
    /// <returns>Дата или диапазон дат.</returns>
    public static string TimeOffRange(
        DateTimeOffset start,
        DateTimeOffset end,
        TimeZoneInfo? timeZone)
    {
        var startLocal = ToLocal(start, timeZone);
        var endLocal = ToLocal(end, timeZone);
        var startDate = DateOnly.FromDateTime(startLocal.DateTime);
        var endDate = DateOnly.FromDateTime((endLocal - TimeSpan.FromSeconds(1)).DateTime);

        if (endDate < startDate)
        {
            endDate = startDate;
        }

        if (startDate == endDate)
        {
            return Date(startDate);
        }

        if (startDate.Year == endDate.Year && startDate.Month == endDate.Month)
        {
            return string.Concat(
                startDate.Day.ToString(CultureInfo.InvariantCulture),
                "–",
                endDate.Day.ToString(CultureInfo.InvariantCulture),
                " ",
                MonthAndYear(endDate));
        }

        if (startDate.Year == endDate.Year)
        {
            return string.Concat(
                startDate.ToString("d MMMM", Loc.Culture),
                " — ",
                endDate.ToString("d MMMM yyyy", Loc.Culture));
        }

        return string.Concat(Date(startDate), " — ", Date(endDate));
    }

    /// <summary>
    /// Момент визита: «сб, 15 ноября в 10:00».
    /// </summary>
    /// <param name="start">Начало визита в UTC.</param>
    /// <param name="timeZone">Пояс салона; <c>null</c> — UTC.</param>
    /// <returns>Короткий день недели, дата и время.</returns>
    public static string ConflictWhen(DateTimeOffset start, TimeZoneInfo? timeZone) =>
        BookingText.Moment(start, timeZone);

    /// <summary>
    /// Подпись статуса записи: «Ждёт подтверждения», «Подтверждена».
    /// </summary>
    /// <param name="status">Статус из ответа API.</param>
    /// <returns>Русская подпись.</returns>
    public static string Status(BookingStatus status) => BookingText.Status(status);

    /// <summary>
    /// Локальная проверка часов: конец рабочего дня не позже начала.
    /// </summary>
    /// <remarks>
    /// Та же строка, что приходит с кодом <c>barberSalon.*.timeRange</c>: человек не должен
    /// видеть две разные формулировки одной ошибки — до сохранения и после ответа сервера.
    /// </remarks>
    public static string InvalidWorkingHours =>
        Loc.T("Конец рабочего дня должен быть позже начала.");

    /// <summary>
    /// Локальная проверка пометки: длиннее 500 символов сервер отклонит.
    /// </summary>
    public static string ReasonTooLong =>
        Loc.T("Пометка слишком длинная — максимум 500 символов.");

    /// <summary>
    /// Локальная проверка периода отпуска: конец раньше начала.
    /// </summary>
    /// <remarks>
    /// Та же строка, что у кода <c>barberProfile.addTimeOff.period</c>: локальная проверка
    /// отсекает заведомо неверный ввод, а сервер повторяет правило для чужих клиентов.
    /// </remarks>
    public static string InvalidTimeOffPeriod =>
        Loc.T("Конец периода должен быть позже начала.");

    /// <summary>
    /// Текст ошибки чтения расписания.
    /// </summary>
    /// <remarks>
    /// Отмена сюда не попадает: экран гасит её сам, до выбора текста. Серверный <c>detail</c>
    /// не показывается — он английский.
    /// </remarks>
    /// <param name="exception">Исключение чтения.</param>
    /// <param name="fallback">Подпись раздела, если ответ незнаком.</param>
    /// <returns>Причина для человека.</returns>
    public static string ReadError(Exception exception, string fallback)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(fallback);

        return exception switch
        {
            HttpRequestException or OperationCanceledException => NetworkValue,
            BarberSearchApiException apiException => ReadApiError(apiException, fallback),
            _ => fallback,
        };
    }

    /// <summary>
    /// Текст ошибки записи расписания и признак конфликта.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Порядок важен: публичный код ошибки точнее статуса. Например <c>lockTimeout</c> тоже
    /// может прийти с <c>409</c>, но это повторяемая блокировка, а не конфликт визитов —
    /// показывать диалог «всё равно сохранить» там нечего.
    /// </para>
    /// <para>
    /// Известный статус (<c>401</c>, <c>403</c>, <c>404</c>, <c>429</c>) переводится и без кода,
    /// потому что прокси и старые версии сервера кодов не присылают. Всё остальное сводится к
    /// подписи раздела; <paramref name="operation"/> нужен, только когда подписи нет вовсе.
    /// </para>
    /// </remarks>
    /// <param name="exception">Исключение записи.</param>
    /// <param name="fallback">Подпись раздела, если ответ незнаком.</param>
    /// <param name="operation">Действие в инфинитиве, ключ каталога: «сохранить расписание».</param>
    /// <returns>Причина и признак конфликта.</returns>
    public static ScheduleWriteFailure WriteError(
        Exception exception,
        string fallback,
        string operation)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(fallback);
        ArgumentNullException.ThrowIfNull(operation);

        if (exception is BarberSearchApiException apiException)
        {
            var code = apiException.ErrorCodes
                .Where(KnownCodeMessages.ContainsKey)
                .Select(code => KnownCodeMessages[code])
                .FirstOrDefault();

            if (code is not null)
            {
                return new ScheduleWriteFailure(Loc.T(code), IsConflict: false);
            }

            if (apiException.StatusCode == HttpStatusCode.Conflict)
            {
                return new ScheduleWriteFailure(StaleConflictsValue, IsConflict: true);
            }

            return new ScheduleWriteFailure(ReadApiError(apiException, fallback), IsConflict: false);
        }

        if (exception is HttpRequestException or OperationCanceledException)
        {
            return new ScheduleWriteFailure(NetworkValue, IsConflict: false);
        }

        var message = string.IsNullOrWhiteSpace(fallback)
            ? Loc.T("Не удалось {0}.", Loc.T(operation))
            : fallback;

        return new ScheduleWriteFailure(message, IsConflict: false);
    }

    /// <summary>
    /// Русские тексты публичных кодов записи расписания.
    /// </summary>
    /// <remarks>
    /// Ключ — код из <c>errorCodes</c>, а не <c>detail</c>: коды стабильны и переведены в вебе
    /// (<c>describeScheduleError</c>), тогда как текст сервера меняется и английский.
    /// </remarks>
    private static readonly Dictionary<string, string> KnownCodeMessages = new(StringComparer.Ordinal)
    {
        ["barberSalon.replaceSchedule.days"] = "Нужно заполнить все семь дней недели.",
        ["barberSalon.replaceSchedule.duplicateDay"] =
            "День недели указан дважды. Обновите страницу и повторите.",
        ["barberSalon.replaceSchedule.timeRange"] =
            "Конец рабочего дня должен быть позже начала.",
        ["barberSalon.setScheduleException.timeRange"] =
            "Конец рабочего дня должен быть позже начала.",
        ["barberSalon.setScheduleException.reasonTooLong"] =
            "Пометка слишком длинная — максимум 500 символов.",
        ["barberSalon.removeScheduleException.notFound"] = "Это исключение уже удалено.",
        ["barberProfile.addTimeOff.overlap"] = "Этот период пересекается с другим отпуском.",
        ["barberProfile.addTimeOff.period"] = "Конец периода должен быть позже начала.",
        ["barberSchedule.lockTimeout"] = "Расписание не сохранено: попробуйте ещё раз.",

        // Это отказ, а не конфликт с записями: сервер не принимает график за часами салона,
        // и повтор с force ничего не изменит — диалог «всё равно сохранить» здесь не нужен.
        ["barberSchedule.outsideSalonHours"] =
            "Расписание выходит за часы работы салона. Поправьте отмеченные дни.",
    };

    /// <summary>
    /// Текст сбоя API по статусу ответа.
    /// </summary>
    /// <param name="exception">Ответ сервера с ошибкой.</param>
    /// <param name="fallback">Подпись раздела.</param>
    /// <returns>Причина для человека.</returns>
    private static string ReadApiError(BarberSearchApiException exception, string fallback) =>
        exception.StatusCode switch
        {
            HttpStatusCode.TooManyRequests => RateLimitValue,
            HttpStatusCode.Unauthorized => SessionExpiredValue,
            HttpStatusCode.Forbidden => ForbiddenValue,
            HttpStatusCode.NotFound => NotFoundValue,
            _ => fallback,
        };

    /// <summary>
    /// Один день времени: «10:00».
    /// </summary>
    /// <remarks>
    /// Только <c>HH:mm</c> и только инвариантная культура: <see cref="TimeOnly"/> в текущей
    /// культуре дал бы «10:00 AM» на английском телефоне, а рамка салона — не то место, где
    /// меняется формат времени.
    /// </remarks>
    /// <param name="time">Время суток.</param>
    /// <returns>Часы и минуты через двоеточие.</returns>
    private static string Clock(TimeOnly time) =>
        time.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>
    /// Место дня в неделе: понедельник — 0, воскресенье — 6.
    /// </summary>
    /// <remarks>
    /// <see cref="DayOfWeek"/> начинается с воскресенья, а рамка и редактор — с понедельника.
    /// Неизвестное значение получает <c>-1</c> и отбрасывает всю неделю.
    /// </remarks>
    /// <param name="dayOfWeek">День недели из ответа.</param>
    /// <returns>Индекс дня или <c>-1</c>.</returns>
    private static int WeekIndex(DayOfWeek dayOfWeek) => dayOfWeek switch
    {
        DayOfWeek.Monday => 0,
        DayOfWeek.Tuesday => 1,
        DayOfWeek.Wednesday => 2,
        DayOfWeek.Thursday => 3,
        DayOfWeek.Friday => 4,
        DayOfWeek.Saturday => 5,
        DayOfWeek.Sunday => 6,
        _ => -1,
    };

    /// <summary>
    /// Два дня салона задают одни и те же часы: их можно свернуть в интервал.
    /// </summary>
    /// <param name="left">Первый день.</param>
    /// <param name="right">Следующий день.</param>
    /// <returns><c>true</c>, если часы совпадают.</returns>
    private static bool HasSameSalonHours(
        BarberScheduleDayResponse left,
        BarberScheduleDayResponse right) =>
        left.IsDayOff == right.IsDayOff
        && left.StartTime == right.StartTime
        && left.EndTime == right.EndTime;

    /// <summary>
    /// Одна группа часов в строке рамки: «пн–пт 10:00–20:00» или «вс — закрыт».
    /// </summary>
    /// <param name="hours">Неделя салона в порядке дней.</param>
    /// <param name="start">Первый день группы.</param>
    /// <param name="end">День после последнего в группе.</param>
    /// <returns>Подпись группы.</returns>
    private static string SalonFrameGroup(
        IReadOnlyList<BarberScheduleDayResponse> hours,
        int start,
        int end)
    {
        var first = hours[start];
        var last = hours[end - 1];
        var range = start == end - 1
            ? ShortWeekdays[first.DayOfWeek]
            : string.Concat(
                ShortWeekdays[first.DayOfWeek],
                "–",
                ShortWeekdays[last.DayOfWeek]);

        return first.IsDayOff
            ? string.Concat(range, " — закрыт")
            : string.Concat(range, " ", TimeRange(first.StartTime, first.EndTime));
    }

    /// <summary>
    /// Переводит инстант в пояс салона; неизвестный пояс — UTC.
    /// </summary>
    /// <param name="instant">UTC-инстант.</param>
    /// <param name="timeZone">Пояс салона; <c>null</c> — UTC.</param>
    /// <returns>Тот же момент в поясе салона.</returns>
    private static DateTimeOffset ToLocal(DateTimeOffset instant, TimeZoneInfo? timeZone) =>
        timeZone is null ? instant.ToUniversalTime() : SalonClock.ToLocal(instant, timeZone);

    /// <summary>
    /// Месяц и год в форме диапазона: «ноября 2026».
    /// </summary>
    /// <remarks>
    /// Родительный падеж появляется в русском только в шаблоне с числом: «MMMM yyyy» дал бы
    /// «ноябрь 2026», и «15–17 ноябрь 2026» читается как ошибка. Поэтому месяц берётся из
    /// формата с днём, а само число из строки убирается. Для английского это ничего не меняет:
    /// «17 November 2026» превращается в «November 2026».
    /// </remarks>
    /// <param name="date">Дата, чей месяц и год нужны.</param>
    /// <returns>Месяц и год без числа.</returns>
    private static string MonthAndYear(DateOnly date)
    {
        var text = date.ToString("d MMMM yyyy", Loc.Culture);
        var day = date.Day.ToString(CultureInfo.InvariantCulture);
        var index = text.IndexOf(day, StringComparison.Ordinal);

        return index < 0
            ? date.ToString("MMMM yyyy", Loc.Culture)
            : text.Remove(index, day.Length).Trim();
    }
}
