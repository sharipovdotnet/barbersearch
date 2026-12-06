using System.Net;
using BarberSearch.Domain;
using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Localization;

namespace BarberSearch.Mobile.Core.Formatting;

/// <summary>
/// Тексты раздела «Мои салоны»: модерация, каталог, ошибки привязки и правки.
/// </summary>
/// <remarks>
/// <para>
/// Подписи повторяют веб (<c>frontend/src/lib/salon-moderation.ts</c>,
/// <c>barber-salon-card.tsx</c>, <c>barber-salon-picker-dialog.tsx</c>), но живут в Core:
/// страница не собирает строки сама, а тест проверяет их без разметки.
/// </para>
/// <para>
/// Статус модерации — это не видимость: салон может быть одобрен и всё равно скрыт из
/// каталога, поэтому «Не в каталоге» показывается отдельным признаком, а не вместо статуса.
/// </para>
/// <para>
/// У правки салона свои тексты: <c>403</c> здесь значит «чужой салон», а не «чужой профиль»,
/// и запасная строка говорит о сохранении данных, а не о привязке. Поэтому у правки
/// отдельный разбор ответа (<see cref="EditError"/>), а общий <see cref="WriteError"/>
/// остаётся привязке и смене основного салона.
/// </para>
/// </remarks>
public static class BarberSalonText
{
    /// <summary>
    /// Русские подписи состояния проверки: статус всегда словом, а не только цветом.
    /// </summary>
    private static readonly Dictionary<SalonModerationStatus, string> ModerationStatuses = new()
    {
        [SalonModerationStatus.Active] = "Одобрен",
        [SalonModerationStatus.Pending] = "На проверке",
        [SalonModerationStatus.Rejected] = "Отклонён",
    };

    /// <summary>
    /// Ответ <c>401</c>: токен истёк, нужен повторный вход.
    /// </summary>
    private static string SessionExpiredValue =>
        Loc.T("Сессия истекла — войдите снова.");

    /// <summary>
    /// Ответ <c>403</c>: профиль принадлежит другому пользователю.
    /// </summary>
    private static string AccessDeniedValue => Loc.T("Нет доступа к профилю.");

    /// <summary>
    /// Ответ <c>403</c> на правку: салон принадлежит другому владельцу.
    /// </summary>
    private static string SalonAccessDeniedValue => Loc.T("Нет доступа к салону.");

    /// <summary>
    /// Ответ <c>429</c>: сервер просит подождать.
    /// </summary>
    private static string RateLimitValue =>
        Loc.T("Слишком много запросов. Подождите минуту и повторите.");

    /// <summary>
    /// Транспортный сбой: до ответа дело не дошло.
    /// </summary>
    private static string NetworkValue =>
        Loc.T("Нет связи с сервером. Проверьте подключение и повторите попытку.");

    /// <summary>
    /// Подпись «Не в каталоге»: салон активен, но скрыт из поиска.
    /// </summary>
    public static string NotListed => Loc.T("Не в каталоге");

    /// <summary>
    /// Поле «Тип места» на правке только для чтения: вид, видимость в каталоге и напоминание,
    /// что тип задаётся при создании.
    /// </summary>
    /// <remarks>
    /// Формулировка веба (<c>salon-form.tsx</c>, <c>salon-kind-readonly</c>):
    /// «Салон · в каталоге. Тип места задаётся при создании.». Видимость — отдельный признак
    /// карточки, а не статус модерации: одобренный салон может быть скрыт из каталога.
    /// </remarks>
    /// <param name="kind">Вид места из карточки.</param>
    /// <param name="isListed">Место показано в каталоге.</param>
    /// <returns>Строка для поля только для чтения.</returns>
    public static string PlaceKindLine(PlaceKind kind, bool isListed) =>
        Loc.T(
            "{0} · {1}. Тип места задаётся при создании.",
            BarberText.PlaceKindText(kind),
            Loc.T(isListed ? "в каталоге" : "не в каталоге"));

    /// <summary>
    /// Подсказка салону на проверке: почему его ещё нет в поиске.
    /// </summary>
    public static string PendingHint =>
        Loc.T("Салон появится в поиске после проверки администратором.");

    /// <summary>
    /// Клиентская проверка правки: город и адрес обязательны.
    /// </summary>
    /// <remarks>
    /// Это единственная проверка адресного блока: остальные поля адреса (известность
    /// часового пояса, координаты) проверяет домен и возвращает кодами. Контакты — телефон
    /// и сайт — правка проверяет сама, как и форма создания: см.
    /// <see cref="WebsiteInvalid"/> и общий текст телефона.
    /// </remarks>
    public static string EditLocationRequired => Loc.T("Заполните город и адрес.");

    /// <summary>
    /// Клиентская проверка правки: почтовый индекс длиннее предела домена.
    /// </summary>
    /// <remarks>
    /// Индекс необязателен и формат не проверяется — только длина колонки
    /// (<see cref="Constants.MAX_SALON_POSTAL_CODE_LENGTH"/>). Ошибка встаёт под полем
    /// индекса, и ни один из запросов правки не уходит.
    /// </remarks>
    public static string PostalCodeTooLong =>
        Loc.T("Почтовый индекс — не длиннее {0} символов.", Constants.MAX_SALON_POSTAL_CODE_LENGTH);

    /// <summary>
    /// Клиентская проверка сайта на правке: нет доменной зоны, чужая схема или адрес длиннее
    /// 2048 символов.
    /// </summary>
    /// <remarks>
    /// Текст тот же, что у создания салона (<see cref="BarberSalonCreateText.WebsiteInvalid"/>)
    /// и у веба (<c>validateSalonForm</c> в <c>frontend/src/lib/salon-form.ts</c>): одна и та же
    /// ошибка не должна объясняться на двух экранах по-разному. Схема необязательна, поэтому
    /// текст говорит о доменной зоне, а не о начале адреса.
    /// </remarks>
    public static string WebsiteInvalid =>
        Loc.T("Укажите сайт с доменной зоной, например example.ru.");

    /// <summary>
    /// Серверный код <c>salon.websiteUrl</c>: сайт не является адресом <c>http(s)</c> не
    /// длиннее 2048 символов.
    /// </summary>
    /// <remarks>
    /// Дословно текст веба из <c>SALON_FIELD_MESSAGES</c> (<c>frontend/src/lib/salon-form.ts</c>):
    /// серверная проверка строже клиентской и говорит о формате целиком, поэтому у поля
    /// показывается она, а не клиентская формулировка про доменную зону.
    /// </remarks>
    public static string WebsiteServerInvalid =>
        Loc.T("Сайт должен быть адресом http(s) не длиннее 2048 символов.");

    /// <summary>
    /// Запасной отказ сохранения правки: ответ не назвал причину.
    /// </summary>
    /// <remarks>
    /// Не «не удалось создать салон»: правка — запись существующего, и текст не должен
    /// отправлять человека создавать место заново.
    /// </remarks>
    public static string EditFailed =>
        Loc.T("Не удалось сохранить данные салона. Попробуйте ещё раз.");

    /// <summary>
    /// Правка сохранена: текст баннера раздела.
    /// </summary>
    public static string EditSaved => Loc.T("Данные салона сохранены.");

    /// <summary>
    /// Подпись состояния проверки: «Одобрен», «На проверке», «Отклонён».
    /// </summary>
    /// <param name="status">Состояние из ответа API.</param>
    /// <returns>Русская подпись; неизвестное значение показывается как есть.</returns>
    public static string ModerationText(SalonModerationStatus status) =>
        Loc.T(ModerationStatuses.TryGetValue(status, out var text) ? text : status.ToString());

    /// <summary>
    /// Причина отказа администратора: «Причина отказа: …».
    /// </summary>
    /// <param name="reason">Причина из ответа API.</param>
    /// <returns>Подписанная строка; пустая, если причины нет.</returns>
    public static string Rejection(string? reason) =>
        string.IsNullOrWhiteSpace(reason)
            ? string.Empty
            : Loc.T("Причина отказа: {0}", reason.Trim());

    /// <summary>
    /// Текст ошибки записи салона.
    /// </summary>
    /// <remarks>
    /// Публичный код важнее статуса: <c>addSalon.duplicate</c> и <c>addSalon.salonNotFound</c>
    /// объясняют причину точнее, чем общий <c>400</c>/<c>404</c>. Серверный <c>detail</c> не
    /// показывается — он английский.
    /// </remarks>
    /// <param name="exception">Исключение записи.</param>
    /// <param name="fallback">Подпись раздела, если ответ незнаком.</param>
    /// <returns>Причина для человека.</returns>
    public static string WriteError(Exception exception, string fallback)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(fallback);

        if (exception is BarberSearchApiException apiException)
        {
            if (apiException.ErrorCodes.Contains(
                "barberProfile.addSalon.duplicate",
                StringComparer.Ordinal))
            {
                return Loc.T("Этот салон уже добавлен.");
            }

            if (apiException.ErrorCodes.Contains(
                "barberProfile.addSalon.salonNotFound",
                StringComparer.Ordinal))
            {
                return Loc.T("Салон больше не доступен.");
            }

            return apiException.StatusCode switch
            {
                HttpStatusCode.TooManyRequests => RateLimitValue,
                HttpStatusCode.Unauthorized => SessionExpiredValue,
                HttpStatusCode.Forbidden => AccessDeniedValue,
                HttpStatusCode.NotFound => Loc.T("Салон больше не доступен."),
                _ => fallback,
            };
        }

        return exception is HttpRequestException or OperationCanceledException
            ? NetworkValue
            : fallback;
    }

    /// <summary>
    /// Текст отказа сохранения правки салона.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Коды и статусы объясняют причину точнее одного запасного текста, а серверный
    /// <c>detail</c> не показывается — он английский. <c>403</c> на правке значит «чужой
    /// салон» или «нет владельца», а не «нет профиля мастера», поэтому у метода свой текст.
    /// </para>
    /// <para>
    /// Транспортный сбой и таймаут (<see cref="OperationCanceledException"/> при живом
    /// токене) — это «нет связи»; отмену страницей сюда не пускает вызывающий.
    /// </para>
    /// </remarks>
    /// <param name="exception">Исключение сохранения правки.</param>
    /// <returns>Причина для человека.</returns>
    public static string EditError(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        if (exception is BarberSearchApiException apiException)
        {
            return apiException.StatusCode switch
            {
                HttpStatusCode.TooManyRequests => RateLimitValue,
                HttpStatusCode.Unauthorized => SessionExpiredValue,
                HttpStatusCode.Forbidden => SalonAccessDeniedValue,
                HttpStatusCode.NotFound => Loc.T("Салон больше не доступен."),
                _ => EditFailed,
            };
        }

        return exception is HttpRequestException or OperationCanceledException
            ? NetworkValue
            : EditFailed;
    }
}
