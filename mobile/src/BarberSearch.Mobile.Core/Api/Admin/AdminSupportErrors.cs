using System.Net;
using BarberSearch.Contracts.Common;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;

namespace BarberSearch.Mobile.Core.Api.Admin;

/// <summary>
/// Тексты сбоев админской очереди обращений в поддержку.
/// </summary>
/// <remarks>
/// <para>
/// Повторяет разбор веба (<c>frontend/src/lib/admin-support.ts</c>): статус и публичные
/// коды <c>support.*</c> важнее английского <c>detail</c> сервера, <c>401</c> возвращает
/// к гейту входа, а <c>403</c> означает «не администратор». Список, карточка и действие
/// разбираются отдельно: у каждого свой набор причин и свой фолбэк экрана.
/// </para>
/// <para>
/// Фолбэк приходит уже переведённым: его выбрал ViewModel через <see cref="Loc.T(string)"/>.
/// Поэтому здесь он возвращается как есть, а не переводится повторно. Строки, которые
/// выбирает сам разбор, читаются через <see cref="Loc.T(string)"/> при каждом обращении:
/// язык мог смениться, пока экран жив.
/// </para>
/// </remarks>
public static class AdminSupportErrors
{
    private static string ListStaleText => Loc.T(
        "Список устарел. Обновите и начните с первой страницы.");
    private static string NotFoundText => Loc.T("Обращение не найдено.");
    private static string ClosedText => Loc.T("Обращение закрыто. Обновите карточку.");
    private static string AlreadyActiveText => Loc.T("У клиента уже есть активное обращение.");
    private static string ChangedText => Loc.T("Обращение уже изменилось. Обновите карточку.");
    private static string MessageEmptyText => Loc.T("Введите сообщение.");
    private static string MessageTooLongText => Loc.T(
        "Слишком длинное сообщение: максимум {0} символов.",
        SupportText.MessageMaxLength);
    private static string ClientMessageIdInvalidText => Loc.T(
        "Не удалось отправить сообщение. Попробуйте ещё раз.");

    /// <summary>
    /// Текст сбоя чтения очереди по виду отказа и запасной строке экрана.
    /// </summary>
    /// <remarks>
    /// Транспортный сбой определяется видом <see cref="ApiFailureKind.Transport"/>: сеть и
    /// таймаут клиента дают общую строку «нет связи». Устаревший курсор — единственный сбой
    /// списка, который лечится не повтором, а перечитыванием с первой страницы, поэтому
    /// строка просит обновить список. <c>401</c> возвращает гейт входа, <c>403</c> и
    /// <c>auth.forbidden</c> — «только администратору», <c>429</c> — просьбу подождать.
    /// Остальные ответы показывают фолбэк раздела.
    /// </remarks>
    /// <param name="exception">Исключение, пришедшее из API или транспорта.</param>
    /// <param name="kind">Вид сбоя из <see cref="ApiFailureClassifier"/>.</param>
    /// <param name="fallback">Уже переведённая строка раздела для неуточнённой причины.</param>
    /// <returns>Текст для человека.</returns>
    public static string ReadList(Exception exception, ApiFailureKind kind, string fallback)
    {
        if (kind == ApiFailureKind.Transport)
        {
            return AdminErrorText.Network;
        }

        if (exception is not BarberSearchApiException apiException)
        {
            return fallback;
        }

        if (apiException.StatusCode == HttpStatusCode.Unauthorized)
        {
            return AdminErrorText.SessionExpired;
        }

        if (apiException.StatusCode == HttpStatusCode.Forbidden
            || HasCode(apiException, ApiErrorCodes.Auth.Forbidden))
        {
            return AdminErrorText.Forbidden;
        }

        if (apiException.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return AdminErrorText.TooManyRequests;
        }

        // Курсор привязан к фильтру и снимку списка: после смены фильтра или новой записи
        // сервер его отвергает, и помогает только чтение с первой страницы.
        return HasCode(apiException, ApiErrorCodes.Support.CursorInvalid)
            ? ListStaleText
            : fallback;
    }

    /// <summary>
    /// Текст сбоя чтения карточки обращения.
    /// </summary>
    /// <remarks>
    /// <c>404</c> и <c>support.request.notFound</c> неразличимы для чужого и несуществующего
    /// обращения и дают «не найдено». Остальные ответы — фолбэк раздела: <c>403</c> и
    /// <c>auth.forbidden</c> говорят, что раздел только для администратора, <c>401</c> —
    /// что сессия закончилась, <c>429</c> — что нужно подождать.
    /// </remarks>
    /// <param name="exception">Исключение, пришедшее из API или транспорта.</param>
    /// <param name="kind">Вид сбоя из <see cref="ApiFailureClassifier"/>.</param>
    /// <param name="fallback">Уже переведённая строка раздела для неуточнённой причины.</param>
    /// <returns>Текст для человека.</returns>
    public static string ReadDetail(Exception exception, ApiFailureKind kind, string fallback)
    {
        if (kind == ApiFailureKind.Transport)
        {
            return AdminErrorText.Network;
        }

        if (exception is not BarberSearchApiException apiException)
        {
            return fallback;
        }

        if (apiException.StatusCode == HttpStatusCode.Unauthorized)
        {
            return AdminErrorText.SessionExpired;
        }

        if (apiException.StatusCode == HttpStatusCode.Forbidden
            || HasCode(apiException, ApiErrorCodes.Auth.Forbidden))
        {
            return AdminErrorText.Forbidden;
        }

        if (apiException.StatusCode == HttpStatusCode.NotFound
            || HasCode(apiException, ApiErrorCodes.Support.NotFound))
        {
            return NotFoundText;
        }

        if (apiException.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return AdminErrorText.TooManyRequests;
        }

        return fallback;
    }

    /// <summary>
    /// Текст сбоя действия над обращением: ответа, закрытия или переоткрытия.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Транспортные исключения (<see cref="HttpRequestException"/>,
    /// <see cref="TaskCanceledException"/>, <see cref="TimeoutException"/>) — потеря связи:
    /// ответа не было. <see cref="TaskCanceledException"/> без отмены токена — это таймаут
    /// <see cref="HttpClient.Timeout"/>; отмену экрана ViewModel ловит отдельно.
    /// </para>
    /// <para>
    /// Доменные коды важнее статуса: <c>409 support.request.closed</c> говорит, что
    /// обращение уже закрыто, <c>support.request.alreadyActive</c> — что у клиента уже есть
    /// активное обращение, а <c>support.request.invalidStatus</c> и
    /// <c>support.request.conflict</c> — что карточка устарела. Коды
    /// <c>support.message.*</c> объясняют, что не так с текстом ответа.
    /// </para>
    /// </remarks>
    /// <param name="exception">Исключение, пришедшее из API или транспорта.</param>
    /// <param name="fallback">Уже переведённая строка раздела для неуточнённой причины.</param>
    /// <returns>Текст для человека.</returns>
    public static string Action(Exception exception, string fallback)
    {
        if (IsTransportFailure(exception))
        {
            return AdminErrorText.Network;
        }

        if (exception is not BarberSearchApiException apiException)
        {
            return fallback;
        }

        if (apiException.StatusCode == HttpStatusCode.Unauthorized)
        {
            return AdminErrorText.SessionExpired;
        }

        if (apiException.StatusCode == HttpStatusCode.Forbidden
            || HasCode(apiException, ApiErrorCodes.Auth.Forbidden))
        {
            return AdminErrorText.Forbidden;
        }

        if (apiException.StatusCode == HttpStatusCode.NotFound
            || HasCode(apiException, ApiErrorCodes.Support.NotFound))
        {
            return NotFoundText;
        }

        if (HasCode(apiException, ApiErrorCodes.Support.Closed))
        {
            return ClosedText;
        }

        if (HasCode(apiException, ApiErrorCodes.Support.AlreadyActive))
        {
            return AlreadyActiveText;
        }

        if (HasCode(apiException, ApiErrorCodes.Support.InvalidStatus)
            || HasCode(apiException, ApiErrorCodes.Support.Conflict))
        {
            return ChangedText;
        }

        if (HasCode(apiException, ApiErrorCodes.Support.MessageEmpty))
        {
            return MessageEmptyText;
        }

        if (HasCode(apiException, ApiErrorCodes.Support.MessageTooLong))
        {
            return MessageTooLongText;
        }

        if (HasCode(apiException, ApiErrorCodes.Support.ClientMessageIdInvalid))
        {
            return ClientMessageIdInvalidText;
        }

        if (apiException.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return AdminErrorText.TooManyRequests;
        }

        return fallback;
    }

    /// <summary>
    /// Нужно ли перечитать карточку после сбоя действия.
    /// </summary>
    /// <remarks>
    /// <c>404</c> и <c>409</c>, а также коды «обращение не найдено», «закрыто», «устарело» и
    /// «конфликт» означают, что экран показывает устаревшее состояние: помогает только свежее
    /// чтение. Сеть, таймаут и <c>429</c> лечатся повтором того же запроса, поэтому здесь
    /// <c>false</c>. <c>support.request.alreadyActive</c> к перечитыванию не относится.
    /// </remarks>
    /// <param name="exception">Исключение, пришедшее из API или транспорта.</param>
    /// <returns><c>true</c>, если карточку нужно прочитать заново.</returns>
    public static bool ShouldReloadAfterAction(Exception exception) =>
        exception is BarberSearchApiException apiException
        && (apiException.StatusCode == HttpStatusCode.NotFound
            || apiException.StatusCode == HttpStatusCode.Conflict
            || HasCode(apiException, ApiErrorCodes.Support.NotFound)
            || HasCode(apiException, ApiErrorCodes.Support.Closed)
            || HasCode(apiException, ApiErrorCodes.Support.InvalidStatus)
            || HasCode(apiException, ApiErrorCodes.Support.Conflict));

    /// <summary>
    /// Можно ли повторить отправку ответа с тем же ключом идемпотентности.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Повтор безопасен, когда ответа не было (транспорт), когда сервер просит подождать
    /// (<c>429</c>) или сам не справился (<c>5xx</c>): с тем же <c>clientMessageId</c>
    /// дубль не создаётся, а сообщение могло ещё не дойти. Статус <c>0</c> — сбой, у которого
    /// нет HTTP-ответа, он тоже повторяем.
    /// </para>
    /// <para>
    /// Отказы <c>4xx</c> (кроме <c>429</c>) — это проверка текста, доступ или конфликт
    /// состояния: с тем же текстом повтор придёт к тому же ответу. <c>401</c> разбирает
    /// ViewModel до этого вызова и уводит к гейту входа.
    /// </para>
    /// </remarks>
    /// <param name="exception">Исключение, пришедшее из API или транспорта.</param>
    /// <returns><c>true</c>, если отправку можно повторить с тем же ключом.</returns>
    public static bool CanRetryReply(Exception exception)
    {
        if (exception is not BarberSearchApiException apiException)
        {
            return true;
        }

        var statusCode = (int)apiException.StatusCode;

        return statusCode == 0
            || statusCode == (int)HttpStatusCode.TooManyRequests
            || statusCode >= 500;
    }

    /// <summary>
    /// Проверяет доменный код в ответе.
    /// </summary>
    /// <remarks>
    /// Сравнение ordinal: коды — идентификаторы контракта, а не текст для человека; смена
    /// регистра сделала бы код неопознанным, а не «почти тем же».
    /// </remarks>
    private static bool HasCode(BarberSearchApiException exception, string code) =>
        exception.ErrorCodes.Contains(code, StringComparer.Ordinal);

    /// <summary>
    /// Запрос не дошёл до сервера: сеть, таймаут или оборванное соединение.
    /// </summary>
    private static bool IsTransportFailure(Exception exception) =>
        exception is HttpRequestException
            or TaskCanceledException
            or TimeoutException;
}
