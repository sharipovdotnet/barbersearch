using System.Net;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Localization;

namespace BarberSearch.Mobile.Core.Formatting;

/// <summary>
/// Тексты страницы «Мастера салона»: строки состава, поиск кандидатов и ошибки действий.
/// </summary>
/// <remarks>
/// <para>
/// Подписи повторяют веб (<c>frontend/src/lib/salon-barbers.ts</c>,
/// <c>salon-barbers-dialog.tsx</c>), но живут в Core: страница не собирает строки сама, а
/// тест проверяет их без разметки. Это отдельный класс, а не дополнение
/// <see cref="BarberSalonText"/>: тот отвечает за список «Мои салоны» и правку данных, и
/// два экрана не должны делить разбор кодов ошибок — иначе правка одного текста молча
/// поменяет другой экран.
/// </para>
/// <para>
/// Публичный код важнее статуса: <c>barberProfile.addSalon.duplicate</c> и
/// <c>salon.barbers.owner</c> объясняют причину точнее, чем общий <c>409</c>. Поэтому коды
/// проверяются первыми, а по статусу остаются только случаи, у которых кода нет.
/// Серверный <c>detail</c> не показывается никогда — он английский.
/// </para>
/// <para>
/// Действие и чтение разведены: <see cref="ActionError"/> отвечает на прикрепление,
/// добавление по email и открепление, <see cref="ReadError"/> — на чтение состава и поиск.
/// Разница в том, что
/// чтение не бывает «устаревшим» и ему не нужны тексты про уже прикреплённого мастера, а
/// действию не нужен текст «не удалось загрузить».
/// </para>
/// </remarks>
public static class SalonBarberText
{
    /// <summary>
    /// Код повторной привязки: профиль уже работает в этом салоне.
    /// </summary>
    public const string DuplicateCode = "barberProfile.addSalon.duplicate";

    /// <summary>
    /// Код отклонённого email в добавлении по адресу: сервер не признал строку адресом.
    /// </summary>
    public const string EmailInvalidCode = "salon.barbers.email.invalid";

    /// <summary>
    /// Код отсутствующей учётной записи при добавлении по email.
    /// </summary>
    public const string EmailNotFoundCode = "salon.barbers.email.notFound";

    /// <summary>
    /// Код пользователя без роли мастера: его нельзя прикрепить к салону.
    /// </summary>
    public const string NotBarberCode = "salon.barbers.notBarber";

    /// <summary>
    /// Код выключенной учётной записи при добавлении по email.
    /// </summary>
    public const string AccountInactiveCode = "salon.barbers.accountInactive";

    /// <summary>
    /// Код отсутствующего профиля мастера: профиль удалён или заблокирован.
    /// </summary>
    public const string BarberNotFoundCode = "barberProfile.notFound";

    /// <summary>
    /// Код выключенного профиля: такого мастера нельзя прикрепить к салону.
    /// </summary>
    public const string InactiveCode = "salon.barbers.inactive";

    /// <summary>
    /// Код попытки убрать владельца: владельца салона открепить нельзя.
    /// </summary>
    public const string OwnerCode = "salon.barbers.owner";

    /// <summary>
    /// Код отсутствующей привязки: мастер уже не работает в салоне.
    /// </summary>
    public const string RemovedCode = "barberProfile.removeSalon.notFound";

    /// <summary>
    /// Код отсутствующего салона: салон удалён или недоступен.
    /// </summary>
    public const string SalonNotFoundCode = "salon.notFound";

    /// <summary>
    /// Код запрета доступа: салон принадлежит другому владельцу.
    /// </summary>
    public const string ForbiddenCode = "auth.forbidden";

    /// <summary>
    /// Транспортный сбой: до ответа сервера дело не дошло.
    /// </summary>
    private static string NetworkValue =>
        Loc.T("Нет связи с сервером. Проверьте подключение и повторите попытку.");

    /// <summary>
    /// Ответ <c>429</c>: сервер просит подождать.
    /// </summary>
    private static string RateLimitValue =>
        Loc.T("Слишком много запросов. Подождите минуту и повторите.");

    /// <summary>
    /// Баннер успешного прикрепления: имя мастера называет, кого именно добавили.
    /// </summary>
    /// <param name="name">Отображаемое имя прикреплённого мастера.</param>
    /// <returns>Текст баннера для страницы.</returns>
    public static string Added(string name) => Loc.T("Мастер добавлен: {0}.", name);

    /// <summary>
    /// Баннер успешного добавления по email: адрес называет, кого именно добавили.
    /// </summary>
    /// <remarks>
    /// Адрес, а не имя: профиль мог быть создан этим же запросом, и имени у него ещё нет —
    /// почта остаётся единственным, что человек ввёл сам.
    /// </remarks>
    /// <param name="email">Почта добавленного мастера.</param>
    /// <returns>Текст баннера для страницы.</returns>
    public static string AddedByEmail(string email) =>
        Loc.T("Мастер добавлен по email: {0}.", email);

    /// <summary>
    /// Баннер успешного открепления.
    /// </summary>
    public static string Detached => Loc.T("Мастер откреплён.");

    /// <summary>
    /// Подпись владельца салона в строке состава.
    /// </summary>
    public static string OwnerBadge => Loc.T("Владелец");

    /// <summary>
    /// Подпись выключенного профиля в строке состава.
    /// </summary>
    public static string Disabled => Loc.T("Выключен");

    /// <summary>
    /// Подпись неподтверждённого профиля в строке состава.
    /// </summary>
    public static string NotVerified => Loc.T("Не подтверждён");

    /// <summary>
    /// Причина, по которой не удалось прочитать состав салона.
    /// </summary>
    public static string LoadFailed => Loc.T("Не удалось загрузить мастеров салона.");

    /// <summary>
    /// Причина, по которой не удалось выполнить поиск кандидатов.
    /// </summary>
    /// <remarks>
    /// Отдельный текст, а не <see cref="LoadFailed"/>: подсказка — другое чтение, и
    /// «не удалось загрузить мастеров салона.» под полем поиска читалось бы как ошибка
    /// состава. Формулировка повторяет веб (<c>SEARCH_FALLBACK</c>).
    /// </remarks>
    public static string SearchFailed => Loc.T("Не удалось найти мастеров.");

    /// <summary>
    /// Причина, по которой не удалось изменить состав салона.
    /// </summary>
    public static string ActionFailed =>
        Loc.T("Не удалось изменить состав салона. Попробуйте ещё раз.");

    /// <summary>
    /// Подсказка поиска: строка короче минимума.
    /// </summary>
    public static string SearchTooShort => Loc.T("Введите хотя бы 3 символа.");

    /// <summary>
    /// Подсказка поиска: запрос выполнен, совпадений нет.
    /// </summary>
    /// <remarks>
    /// Формулировка повторяет веб после PR #229: подсказка не только сообщает о пустом
    /// ответе, но и говорит, что уточнить — имя или email.
    /// </remarks>
    public static string NoCandidates => Loc.T("Ничего не найдено. Уточните имя или email.");

    /// <summary>
    /// Причина отказа прикрепления или открепления.
    /// </summary>
    /// <remarks>
    /// Порядок повторяет веб: сначала публичные коды, затем статус. <c>409</c> без кода
    /// значит, что состав изменился на другом устройстве, — это единственный ответ, после
    /// которого экран перечитывает список.
    /// </remarks>
    /// <param name="exception">Исключение действия.</param>
    /// <param name="fallback">Подпись экрана, если ответ незнаком.</param>
    /// <returns>Причина для человека.</returns>
    public static string ActionError(Exception exception, string fallback)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(fallback);

        if (exception is BarberSearchApiException apiException)
        {
            if (HasCode(apiException, DuplicateCode))
            {
                return Loc.T("Этот мастер уже работает в салоне.");
            }

            // Коды добавления по email: публичный код важнее статуса, поэтому 404 и 409
            // получают свою причину, а не общее «салон недоступен» / «состав изменился».
            if (HasCode(apiException, EmailInvalidCode))
            {
                return Loc.T("Проверьте email: адрес введён неверно.");
            }

            if (HasCode(apiException, EmailNotFoundCode))
            {
                return Loc.T("Пользователь с таким email не найден. Проверьте адрес.");
            }

            if (HasCode(apiException, NotBarberCode))
            {
                return Loc.T("Этот пользователь не мастер — добавить его в салон нельзя.");
            }

            if (HasCode(apiException, AccountInactiveCode))
            {
                return Loc.T("Учётная запись с таким email деактивирована.");
            }

            if (HasCode(apiException, BarberNotFoundCode))
            {
                return Loc.T("Мастер не найден — возможно, профиль удалён.");
            }

            if (HasCode(apiException, InactiveCode))
            {
                return Loc.T("Профиль мастера выключен: его нельзя прикрепить к салону.");
            }

            if (HasCode(apiException, OwnerCode))
            {
                return Loc.T("Владельца салона нельзя убрать из его салона.");
            }

            if (HasCode(apiException, RemovedCode))
            {
                return Loc.T("Этот мастер уже не работает в салоне.");
            }

            if (HasCode(apiException, SalonNotFoundCode))
            {
                return Loc.T("Салон больше не доступен.");
            }

            if (HasCode(apiException, ForbiddenCode))
            {
                return Loc.T("Нет доступа к салону.");
            }

            return apiException.StatusCode switch
            {
                HttpStatusCode.TooManyRequests => RateLimitValue,
                HttpStatusCode.Unauthorized => Loc.T("Сессия истекла — войдите снова."),
                HttpStatusCode.Forbidden => Loc.T("Нет доступа к салону."),
                HttpStatusCode.NotFound => Loc.T("Салон больше не доступен."),
                HttpStatusCode.Conflict => Loc.T(
                    "Состав салона изменился. Обновите список и попробуйте снова."),
                _ => fallback,
            };
        }

        return exception is HttpRequestException or OperationCanceledException
            ? NetworkValue
            : fallback;
    }

    /// <summary>
    /// Причина неудачи чтения состава или поиска кандидатов.
    /// </summary>
    /// <param name="exception">Исключение чтения.</param>
    /// <param name="kind">Вид сбоя из <see cref="ApiFailureClassifier"/>.</param>
    /// <param name="fallback">Подпись экрана, если причина не уточняется.</param>
    /// <returns>Текст для человека.</returns>
    public static string ReadError(
        Exception exception,
        ApiFailureKind kind,
        string fallback)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(fallback);

        return kind == ApiFailureKind.Transport
            ? NetworkValue
            : exception is BarberSearchApiException apiException
                ? ActionError(apiException, fallback)
                : fallback;
    }

    /// <summary>
    /// Ответ значит, что показанный состав устарел: его надо перечитать.
    /// </summary>
    /// <remarks>
    /// <c>404</c> и <c>409</c> — не ошибка ввода, а гонка с другим устройством: мастера уже
    /// прикрепили или открепили. Поэтому экран не просто показывает причину, а перечитывает
    /// список — иначе кнопка предлагала бы действие, которое снова закончится отказом.
    /// </remarks>
    /// <param name="exception">Исключение действия.</param>
    /// <returns><c>true</c>, если состав надо перечитать.</returns>
    public static bool IsStale(Exception exception) =>
        exception is BarberSearchApiException apiException
        && apiException.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict;

    /// <summary>
    /// Проверяет наличие публичного кода ошибки.
    /// </summary>
    /// <param name="exception">Отказ сервера.</param>
    /// <param name="code">Публичный код.</param>
    /// <returns><c>true</c>, если код есть в ответе.</returns>
    private static bool HasCode(BarberSearchApiException exception, string code) =>
        exception.ErrorCodes.Contains(code, StringComparer.Ordinal);
}
