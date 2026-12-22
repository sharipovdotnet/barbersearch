namespace BarberSearch.Application.Common;

/// <summary>
/// Результат создания сущности с признаком того, создана ли она этим запросом.
/// </summary>
/// <remarks>
/// Нужен контроллеру, чтобы отличить <c>201</c> для нового ресурса от <c>200</c> для
/// идемпотентного повтора по ключу; в тело ответа признак не попадает.
/// </remarks>
/// <typeparam name="T">Идентификатор ресурса или его контракт.</typeparam>
/// <param name="Value">Созданный ресурс или ресурс, возвращённый повтором.</param>
/// <param name="IsNew"><c>true</c> — ресурс создан этим запросом; <c>false</c> — повтор.</param>
public sealed record CreateResult<T>(T Value, bool IsNew);
