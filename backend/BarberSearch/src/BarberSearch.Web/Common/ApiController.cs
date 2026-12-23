using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.Sync;
using BarberSearch.Application.Common;
using BarberSearch.Application.SupportRequests;
using CSharpFunctionalExtensions;
using Microsoft.AspNetCore.Mvc;
using Shared;

namespace BarberSearch.Web.Common;

/// <summary>
/// Базовый контроллер API: единая точка превращения <c>Result</c> обработчиков в ответ HTTP.
/// </summary>
/// <remarks>
/// Обработчики Application ничего не бросают для бизнес-правил — они возвращают
/// <c>Result&lt;T, Failure&gt;</c> / <c>UnitResult&lt;Failure&gt;</c>, поэтому каждый action
/// заканчивается вызовом одного из методов ниже, и разметка кодов состояния не расползается
/// по контроллерам.
/// </remarks>
public abstract class ApiController : ControllerBase
{
    /// <summary>
    /// Ответ на команду без результата: 204 при успехе, <see cref="ProblemDetails"/> при провале.
    /// </summary>
    protected ActionResult ToActionResult(UnitResult<Failure> result)
        => result.IsSuccess ? NoContent() : FailureProblemDetails.CreateResult(result.Error);

    /// <summary>
    /// Ответ на команду с результатом (или на запрос): 200 с телом при успехе,
    /// <see cref="ProblemDetails"/> при провале.
    /// </summary>
    protected ActionResult<TResponse> ToActionResult<TResponse>(Result<TResponse, Failure> result)
        => result.IsSuccess ? Ok(result.Value) : FailureProblemDetails.CreateResult(result.Error);

    /// <summary>
    /// Ответ на создание ресурса: 201 с идентификатором созданной сущности при успехе,
    /// <see cref="ProblemDetails"/> при провале. Заголовок <c>Location</c> не выставляется.
    /// </summary>
    /// <remarks>
    /// Правило R-42 от 2026-10-25: заголовок <c>Location</c> не выставляется, пока у созданного
    /// ресурса нет self-URI, читаемого сразу после создания. Пересмотрено 2026-11-10 (issue-83):
    /// такой URI появился у профиля барбера — <c>GET api/barber-profiles/{id}</c> отдаёт
    /// собственный профиль владельца независимо от верификации. Поэтому
    /// <c>POST api/barber-profiles</c> больше не идёт через этот метод: он строит
    /// <c>CreatedAtAction(nameof(Get), …)</c> и отвечает <c>201</c> с
    /// <c>Location: /api/v1/barber-profiles/{id}</c> (с R-55 — с сегментом версии). Остальные create-эндпоинты правило
    /// по-прежнему описывает: <c>GET api/bookings</c> и <c>GET api/reviews</c> — только списки
    /// (созданный отзыв к тому же скрыт до публикации), у <c>salons</c> и <c>users</c> чтения
    /// по id нет, у <c>hair-services</c> и <c>specializations</c> — только публичные списки
    /// активных строк, <c>GET api/auth/me</c> — не ресурс по id, а публичный
    /// <c>GET api/barbers/{id}</c> отдаёт лишь активный и подтверждённый профиль и сразу после
    /// создания отвечает 404. Для них ссылка в никуда хуже её отсутствия.
    /// </remarks>
    protected ActionResult<CreatedResourceResponse> ToCreatedResult(Result<Guid, Failure> result)
        => result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, new CreatedResourceResponse(result.Value))
            : FailureProblemDetails.CreateResult(result.Error);

    /// <summary>
    /// Ответ на создание ресурса с телом ответа: <c>201</c> с переданным контрактом при успехе,
    /// <see cref="ProblemDetails"/> при провале.
    /// </summary>
    /// <remarks>
    /// Нужен там, где созданный ресурс сразу отдаётся целиком, а не только его идентификатор:
    /// клиент получает ленту обращения сразу после создания и не делает лишний <c>GET</c>.
    /// </remarks>
    protected ActionResult<TResponse> ToCreatedActionResult<TResponse>(
        Result<TResponse, Failure> result)
        => result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : FailureProblemDetails.CreateResult(result.Error);

    /// <summary>
    /// Ответ на создание с ключом идемпотентности: <c>201</c> с идентификатором нового
    /// ресурса, <c>200</c> с тем же телом для идемпотентного повтора; провал —
    /// <see cref="ProblemDetails"/>.
    /// </summary>
    /// <param name="result">Результат обработчика с признаком нового ресурса.</param>
    protected ActionResult<CreatedResourceResponse> ToCreatedResult(
        Result<CreateResult<Guid>, Failure> result)
    {
        if (result.IsFailure)
        {
            return FailureProblemDetails.CreateResult(result.Error);
        }

        var body = new CreatedResourceResponse(result.Value.Value);

        return result.Value.IsNew
            ? StatusCode(StatusCodes.Status201Created, body)
            : Ok(body);
    }

    /// <summary>
    /// Ответ на создание ресурса с телом и ключом идемпотентности: <c>201</c> с контрактом
    /// нового ресурса, <c>200</c> с тем же контрактом для повтора; провал —
    /// <see cref="ProblemDetails"/>.
    /// </summary>
    /// <param name="result">Результат обработчика с признаком нового ресурса.</param>
    protected ActionResult<TResponse> ToCreateResult<TResponse>(
        Result<CreateResult<TResponse>, Failure> result)
    {
        if (result.IsFailure)
        {
            return FailureProblemDetails.CreateResult(result.Error);
        }

        return result.Value.IsNew
            ? StatusCode(StatusCodes.Status201Created, result.Value.Value)
            : Ok(result.Value.Value);
    }

    /// <summary>
    /// Ответ на отправку сообщения поддержки: <c>201</c> для нового сообщения, <c>200</c> для
    /// идемпотентного повтора по <c>clientMessageId</c>; в обоих случаях в теле — сообщение.
    /// </summary>
    /// <remarks>
    /// Признак <see cref="SupportMessageSendResult{TResponse}.IsNew"/> в тело не попадает: он
    /// существует только как код состояния ответа. Провал — <see cref="ProblemDetails"/>.
    /// </remarks>
    protected ActionResult<TResponse> ToSendMessageResult<TResponse>(
        Result<SupportMessageSendResult<TResponse>, Failure> result)
    {
        if (result.IsFailure)
        {
            return FailureProblemDetails.CreateResult(result.Error);
        }

        return result.Value.IsNew
            ? StatusCode(StatusCodes.Status201Created, result.Value.Message)
            : Ok(result.Value.Message);
    }

    /// <summary>
    /// Разбирает query-параметр <c>force</c> пишущих ручек расписания.
    /// </summary>
    /// <remarks>
    /// Значение принимается строкой, а не <c>bool</c>: биндер <c>bool</c> на <c>?force=maybe</c>
    /// добавляет ошибку модели и отвечает <c>400</c>, а контракт этапа требует трактовать
    /// невалидное значение как <c>false</c> (отдельного <c>400</c> нет). Принимается только
    /// <c>true</c> без учёта регистра; всё остальное, включая пустую строку, — <c>false</c>.
    /// </remarks>
    /// <param name="force">Сырое значение query-параметра или <c>null</c>.</param>
    protected static bool ReadForce(string? force)
        => string.Equals(force, "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Является ли провал <c>409</c> одним из кодов, для которых контроллер прикладывает
    /// актуальный снимок <c>current</c>.
    /// </summary>
    /// <param name="failure">Провал сценария.</param>
    /// <param name="codes">Публичные коды конфликта этой операции.</param>
    protected static bool IsSnapshotConflict(Failure failure, params string[] codes)
    {
        ArgumentNullException.ThrowIfNull(failure);
        ArgumentNullException.ThrowIfNull(codes);

        return failure.Errors.Any(error =>
            FailureProblemDetails.ToStatusCode(error.Type) == StatusCodes.Status409Conflict
            && codes.Contains(error.Code, StringComparer.Ordinal));
    }

    /// <summary>
    /// Читает снимок для <c>current</c>, не превращая исходный <c>409</c> в <c>500</c>:
    /// любой сбой чтения (кроме отмены запроса) означает «снимка нет».
    /// </summary>
    /// <param name="read">Чтение снимка через <c>ISyncSnapshotReader</c>.</param>
    protected static async Task<SyncSnapshotResponse<T>?> ReadSnapshotAsync<T>(
        Func<Task<SyncSnapshotResponse<T>?>> read) where T : class
    {
        ArgumentNullException.ThrowIfNull(read);

        try
        {
            return await read();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Клиент всё равно должен получить исходный 409 и решать конфликт по errorCodes.
            return null;
        }
    }
}
