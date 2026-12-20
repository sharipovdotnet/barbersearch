using System.Net;
using BarberSearch.Contracts.Common;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;

namespace BarberSearch.Mobile.Core.Api.Support;

/// <summary>
/// Чем закончилась операция поддержки: от этого зависит, что показать и что делать дальше.
/// </summary>
/// <remarks>
/// Значения повторяют разбор веба (<c>frontend/src/lib/support.ts</c>), но добавлен общий
/// <see cref="Generic"/> для отказов, которые экран различает только по флагу повтора.
/// </remarks>
public enum SupportFailureKind
{
    /// <summary>
    /// Общий отказ: экран показывает свой фолбэк, повтор безопасен.
    /// </summary>
    Generic,

    /// <summary>
    /// <c>401</c>: сессии больше нет, нужен вход.
    /// </summary>
    RequiresSignIn,

    /// <summary>
    /// <c>404</c> или <c>support.request.notFound</c>: обращения нет либо оно чужое.
    /// </summary>
    NotFound,

    /// <summary>
    /// <c>409 support.request.alreadyActive</c>: нужно открыть уже существующее обращение.
    /// </summary>
    AlreadyActive,

    /// <summary>
    /// <c>409 support.request.closed</c>: обращение закрыто, ввод недоступен.
    /// </summary>
    Closed,

    /// <summary>
    /// <c>support.request.invalidStatus</c>: обращение уже изменилось, нужно обновить переписку.
    /// </summary>
    InvalidStatus,

    /// <summary>
    /// <c>409 support.request.conflict</c>: строку изменил параллельный запрос.
    /// </summary>
    Conflict,

    /// <summary>
    /// <c>support.topic.invalid</c>: тема обращения не выбрана или недопустима.
    /// </summary>
    TopicInvalid,

    /// <summary>
    /// <c>support.message.empty</c>: текст сообщения пуст.
    /// </summary>
    MessageEmpty,

    /// <summary>
    /// <c>support.message.tooLong</c>: текст длиннее предела сообщения.
    /// </summary>
    MessageTooLong,

    /// <summary>
    /// <c>support.message.clientMessageId.invalid</c>: ключ идемпотентности не принят.
    /// </summary>
    ClientMessageIdInvalid,

    /// <summary>
    /// <c>429</c>: ограничитель частоты, повтор после паузы безопасен.
    /// </summary>
    RateLimited,

    /// <summary>
    /// Запрос не дошёл до сервера: сеть, таймаут или оборванное соединение.
    /// </summary>
    Network,
}

/// <summary>
/// Разобранный отказ операции поддержки: вид, готовая строка и признак повтора.
/// </summary>
/// <remarks>
/// Флаги <see cref="RequiresSignIn"/>, <see cref="IsNotFound"/>, <see cref="AlreadyActive"/> и
/// <see cref="IsClosed"/> повторяют форму веба: экран перечитывает состояние или возвращает
/// гейт входа, а не просто показывает ошибку. Английский <c>detail</c> сервера в
/// <see cref="Message"/> не попадает никогда.
/// </remarks>
/// <param name="Kind">Вид отказа для выбора поведения экрана.</param>
/// <param name="Message">Готовая строка на языке интерфейса.</param>
/// <param name="CanRetry">
/// Данные на сервере не изменились, и повтор запроса безопасен: сеть, таймаут, <c>429</c>,
/// общий отказ или исправимая валидация. У конфликтов и отсутствия повтор лишь повторит отказ.
/// </param>
public sealed record SupportFailure(
    SupportFailureKind Kind,
    string Message,
    bool CanRetry)
{
    /// <summary>
    /// Сервер ответил <c>401</c>: сессия закончилась, экран должен вернуть гейт входа.
    /// </summary>
    public bool RequiresSignIn => Kind == SupportFailureKind.RequiresSignIn;

    /// <summary>
    /// Обращения нет или оно чужое: повторять чтение бессмысленно.
    /// </summary>
    public bool IsNotFound => Kind == SupportFailureKind.NotFound;

    /// <summary>
    /// У пользователя уже есть активное обращение: нужно открыть его.
    /// </summary>
    public bool AlreadyActive => Kind == SupportFailureKind.AlreadyActive;

    /// <summary>
    /// Обращение закрыто: ввод недоступен, нужно начать новое.
    /// </summary>
    public bool IsClosed => Kind == SupportFailureKind.Closed;
}

/// <summary>
/// Отказы поддержки в вид и текст для экрана: зеркало <c>describeSupportFailure</c> веба.
/// </summary>
/// <remarks>
/// <para>
/// Ветвление идёт по коду состояния и публичным кодам <see cref="ApiErrorCodes.Support"/>:
/// английский <c>detail</c> сервера не показывается. Порядок проверок повторяет веб —
/// сначала <c>401</c>, затем <c>404</c> и доменные коды, затем <c>429</c> и транспорт.
/// <c>403</c> остаётся общей ошибкой и не раскрывает, существует ли обращение и кому оно
/// принадлежит.
/// </para>
/// <para>
/// Строки читаются через <see cref="Loc.T(string)"/> при каждом обращении, а не при загрузке
/// типа: язык мог смениться, а ViewModel создаётся заново при перестройке Shell — оба порядка
/// дают один результат.
/// </para>
/// </remarks>
public static class SupportErrors
{
    private static string SessionExpiredText => Loc.T("Сессия истекла — войдите снова.");
    private static string NotFoundText => Loc.T("Обращение не найдено.");
    private static string AlreadyActiveText => Loc.T("У вас уже есть активное обращение. Открываем его.");
    private static string ClosedText => Loc.T("Обращение закрыто. Начните новое, чтобы написать снова.");
    private static string InvalidStatusText => Loc.T("Обращение уже изменилось. Обновите переписку.");
    private static string TopicInvalidText => Loc.T("Выберите тему обращения.");
    private static string MessageEmptyText => Loc.T("Введите сообщение.");
    private static string MessageTooLongText => Loc.T(
        "Слишком длинное сообщение: максимум {0} символов.",
        SupportText.MessageMaxLength);
    private static string ClientMessageIdInvalidText => Loc.T(
        "Не удалось отправить сообщение. Попробуйте ещё раз.");
    private static string TooManyRequestsText => Loc.T(
        "Слишком много запросов. Подождите минуту и повторите.");
    private static string NetworkText => Loc.T(
        "Нет связи с сервером. Проверьте подключение и повторите попытку.");

    /// <summary>
    /// Разбирает исключение операции поддержки.
    /// </summary>
    /// <remarks>
    /// Отмена вызова сюда не попадает: ViewModel ловит <see cref="OperationCanceledException"/>
    /// с отменённым токеном отдельно и молчит. <see cref="TaskCanceledException"/> без отмены
    /// токена — это таймаут <see cref="HttpClient.Timeout"/>, поэтому он считается потерей
    /// связи, как и <see cref="HttpRequestException"/>.
    /// </remarks>
    /// <param name="exception">Исключение, пришедшее из API или транспорта.</param>
    /// <param name="fallback">
    /// Русская исходная строка экрана на случай причины, которую разбор не уточняет
    /// (например, «Не удалось отправить сообщение.»). Переводится на текущий язык здесь же.
    /// </param>
    /// <returns>Вид, готовая строка для человека и признак безопасного повтора.</returns>
    public static SupportFailure Describe(Exception exception, string fallback)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(fallback);

        if (exception is BarberSearchApiException apiException)
        {
            if (apiException.StatusCode == HttpStatusCode.Unauthorized)
            {
                return new(SupportFailureKind.RequiresSignIn, SessionExpiredText, CanRetry: false);
            }

            if (apiException.StatusCode == HttpStatusCode.NotFound
                || HasCode(apiException, ApiErrorCodes.Support.NotFound))
            {
                return new(SupportFailureKind.NotFound, NotFoundText, CanRetry: false);
            }

            if (HasCode(apiException, ApiErrorCodes.Support.AlreadyActive))
            {
                return new(SupportFailureKind.AlreadyActive, AlreadyActiveText, CanRetry: false);
            }

            if (HasCode(apiException, ApiErrorCodes.Support.Closed))
            {
                return new(SupportFailureKind.Closed, ClosedText, CanRetry: false);
            }

            if (HasCode(apiException, ApiErrorCodes.Support.InvalidStatus))
            {
                return new(SupportFailureKind.InvalidStatus, InvalidStatusText, CanRetry: false);
            }

            if (HasCode(apiException, ApiErrorCodes.Support.Conflict))
            {
                // Строку изменил параллельный запрос: спасает только перечитывание переписки.
                return new(SupportFailureKind.Conflict, InvalidStatusText, CanRetry: false);
            }

            if (HasCode(apiException, ApiErrorCodes.Support.TopicInvalid))
            {
                return new(SupportFailureKind.TopicInvalid, TopicInvalidText, CanRetry: true);
            }

            if (HasCode(apiException, ApiErrorCodes.Support.MessageEmpty))
            {
                return new(SupportFailureKind.MessageEmpty, MessageEmptyText, CanRetry: true);
            }

            if (HasCode(apiException, ApiErrorCodes.Support.MessageTooLong))
            {
                return new(SupportFailureKind.MessageTooLong, MessageTooLongText, CanRetry: true);
            }

            if (HasCode(apiException, ApiErrorCodes.Support.ClientMessageIdInvalid))
            {
                return new(
                    SupportFailureKind.ClientMessageIdInvalid,
                    ClientMessageIdInvalidText,
                    CanRetry: true);
            }

            if (apiException.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return new(SupportFailureKind.RateLimited, TooManyRequestsText, CanRetry: true);
            }
        }

        if (IsTransportFailure(exception))
        {
            return new(SupportFailureKind.Network, NetworkText, CanRetry: true);
        }

        // 403 и любой незнакомый ответ — общий фолбэк: владельца обращения не раскрываем,
        // а английский detail сервера не показываем.
        return new(SupportFailureKind.Generic, Loc.T(fallback), CanRetry: true);
    }

    /// <summary>
    /// Проверяет доменный код в ответе.
    /// </summary>
    /// <remarks>
    /// Сравнение ordinal: коды — идентификаторы контракта, а не текст для человека.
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
