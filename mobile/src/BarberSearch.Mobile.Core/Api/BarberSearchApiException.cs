using System.Net;
using System.Text.Json;
using BarberSearch.Contracts.BarberProfiles.BarberSchedule;

namespace BarberSearch.Mobile.Core.Api;

/// <summary>
/// Ответ API с ошибкой, разобранный по <c>ProblemDetails</c>.
/// </summary>
/// <remarks>
/// Сервер отвечает <c>application/problem+json</c>, кладёт доменные коды в расширение
/// <c>errorCodes</c>, а ошибки валидации — в <c>errors</c> по полям (см. <c>FailureProblemDetails</c>
/// в Web). Клиенту нужны коды: по ним экран выбирает сообщение, текст <c>detail</c> — для человека.
/// </remarks>
public sealed class BarberSearchApiException : Exception
{
    private static readonly Dictionary<string, string[]> NoValidationErrors = [];

    /// <summary>
    /// Создаёт исключение из разобранного ответа.
    /// </summary>
    /// <remarks>
    /// Конструктор внутренний: снаружи исключение собирается только из настоящего ответа
    /// (<see cref="FromResponseAsync"/>), а тестам он доступен через <c>InternalsVisibleTo</c>.
    /// <paramref name="conflicts"/> необязателен, чтобы прежние вызовы и тесты без конфликтов
    /// компилировались без правок: список конфликтов есть только у <c>409 barberSchedule.conflict</c>.
    /// </remarks>
    internal BarberSearchApiException(
        HttpStatusCode statusCode,
        string message,
        IReadOnlyList<string> errorCodes,
        IReadOnlyDictionary<string, string[]> validationErrors,
        IReadOnlyList<ScheduleConflictResponse>? conflicts = null,
        int? attemptsLeft = null,
        JsonElement? current = null)
        : base(message)
    {
        StatusCode = statusCode;
        ErrorCodes = errorCodes;
        ValidationErrors = validationErrors;
        Conflicts = conflicts ?? [];
        AttemptsLeft = attemptsLeft;
        Current = current;
    }

    /// <summary>
    /// Код состояния HTTP ответа.
    /// </summary>
    public HttpStatusCode StatusCode { get; }

    /// <summary>
    /// Доменные коды ошибок из расширения <c>errorCodes</c>; пусто, если ответ не ProblemDetails.
    /// </summary>
    public IReadOnlyList<string> ErrorCodes { get; }

    /// <summary>
    /// Ошибки валидации по полям (<c>400</c>); пусто для остальных ответов.
    /// </summary>
    public IReadOnlyDictionary<string, string[]> ValidationErrors { get; }

    /// <summary>
    /// Визиты, которые выйдут за новые часы расписания, из расширения <c>conflicts</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Приходят только с <c>409 barberSchedule.conflict</c>: сервер отказывается сохранять
    /// правку, пока клиент не подтвердит её <c>force</c>. Экран показывает по этому списку
    /// диалог, поэтому телефон, email и цены сюда не попадают — контракт даёт ровно то, что
    /// нужно объяснить человеку.
    /// </para>
    /// <para>
    /// Пустой список — не «конфликтов нет», а «тело не распознано»: другой ответ, старая
    /// версия сервера или гонка. В этом случае диалог показывать нечем, и экран говорит,
    /// что записи изменились.
    /// </para>
    /// </remarks>
    public IReadOnlyList<ScheduleConflictResponse> Conflicts { get; }

    /// <summary>
    /// Сколько попыток входа по коду осталось, из расширения <c>attemptsLeft</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Приходит только с <c>400 quickSignIn.invalid</c>, и только когда неверным был код:
    /// сервер — единственный, кто считает попытки, поэтому экран показывает его число, а не
    /// своё. Отсутствие расширения — не ноль, а «сервер не считал эту попытку»: так выглядит
    /// ответ «привязки нет» (ключ устройства не тот или запись убрали).
    /// </para>
    /// <para>
    /// У остальных ответов расширения нет, и свойство равно <c>null</c>.
    /// </para>
    /// </remarks>
    public int? AttemptsLeft { get; }

    /// <summary>
    /// Актуальный снимок ресурса из расширения <c>current</c> ответа <c>409</c>; <c>null</c>,
    /// если расширения нет или сервер не прислал объект.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Этап 3 добавляет к <c>409</c> расширение <c>current</c> с актуальным состоянием
    /// сущности и её версией. Снимок — обычный JSON, а не отдельный контракт: его форму
    /// задаёт ресурс, и разбирает её синхронизация, а не исключение. Свойство только для
    /// чтения: снимок принадлежит ответу сервера и не должен подменяться вызывающим кодом.
    /// </para>
    /// <para>
    /// Отсутствие расширения — не ошибка: так отвечает старый сервер и прежние коды
    /// конфликтов. Тогда поведение остаётся прежним, по <see cref="ErrorCodes"/>.
    /// </para>
    /// </remarks>
    public JsonElement? Current { get; }

    /// <summary>
    /// Разбирает неуспешный ответ.
    /// </summary>
    /// <remarks>
    /// Тело может быть не JSON — прокси, HTML-страница ошибки, пустой ответ. Тогда остаётся
    /// только код состояния и стандартная причина: исключение всё равно должно быть брошено.
    /// </remarks>
    /// <param name="response">Неуспешный ответ.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    internal static async Task<BarberSearchApiException> FromResponseAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(response);

        ProblemPayload? problem = null;

        try
        {
            await using var stream = await response.Content
                .ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);

            problem = await JsonSerializer
                .DeserializeAsync<ProblemPayload>(stream, ApiJson.Options, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (JsonException)
        {
            // Не ProblemDetails: причина ответа остаётся на уровне кода состояния.
        }

        var message = problem?.Detail
            ?? problem?.Title
            ?? $"API responded with {(int)response.StatusCode} {response.ReasonPhrase}.";

        return new BarberSearchApiException(
            response.StatusCode,
            message,
            problem?.ErrorCodes ?? [],
            problem?.Errors ?? NoValidationErrors,
            problem?.Conflicts,
            problem?.AttemptsLeft,
            ReadCurrent(problem?.Current));
    }

    /// <summary>
    /// Достаёт снимок <c>current</c>, если сервер прислал объект.
    /// </summary>
    /// <remarks>
    /// Расширение необязательно и относится только к конфликтам этапа 3. Значение другого
    /// вида — не снимок: его игнорируем, чтобы не отдавать потребителю заведомо нечитаемый
    /// JSON, но и не ронять разбор <c>errorCodes</c>/<c>errors</c>/<c>conflicts</c>.
    /// Элемент клонируется: документ, из которого он получен, живёт только до конца разбора.
    /// </remarks>
    private static JsonElement? ReadCurrent(JsonElement? current)
    {
        if (current is not { } value)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return value.Clone();
    }

    /// <summary>
    /// Поля ProblemDetails, которые нужны клиенту: массив кодов, карта ошибок по полям,
    /// конфликты, остаток попыток кода и снимок конфликта.
    /// </summary>
    /// <remarks>
    /// <c>conflicts</c>, <c>attemptsLeft</c> и <c>current</c> разбираются тем же
    /// сериализатором: расширения ProblemDetails пишутся рядом с <c>status</c>/<c>detail</c>,
    /// а не в отдельном объекте. Неразобранное расширение не отменяет коды ошибок — иначе
    /// <c>409</c> перестал бы опознаваться как конфликт расписания.
    /// </remarks>
    private sealed record ProblemPayload(
        string? Title,
        string? Detail,
        int? Status,
        string[]? ErrorCodes,
        Dictionary<string, string[]>? Errors,
        ScheduleConflictResponse[]? Conflicts,
        int? AttemptsLeft,
        JsonElement? Current);
}
