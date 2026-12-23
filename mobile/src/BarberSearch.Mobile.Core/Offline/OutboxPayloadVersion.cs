using System.Text.Json;
using System.Text.Json.Nodes;
using BarberSearch.Mobile.Core.Api;

namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Аддитивная работа с полем <c>expectedUpdatedAt</c> в payload'ах очереди.
/// </summary>
/// <remarks>
/// Поле появилось в этапе 3 без смены <c>payload_version</c>: старый JSON без него означает
/// безусловную запись. Слияние двух правок одной сущности должно сохранять базовую версию
/// первой строки, иначе повтор после конфликта отправил бы версию, которой человек не видел.
/// Разбор через <see cref="JsonNode"/> не требует знать конкретный DTO и не теряет чужие поля.
/// </remarks>
internal static class OutboxPayloadVersion
{
    /// <summary>
    /// Имя аддитивного поля ожидаемой версии в payload.
    /// </summary>
    private const string FieldName = "expectedUpdatedAt";

    /// <summary>
    /// Переносит базовую версию из существующего payload в новый, если она задана.
    /// </summary>
    /// <param name="existingPayloadJson">Payload строки, с которой сливается новый ввод.</param>
    /// <param name="incomingPayloadJson">Новый payload пользователя.</param>
    /// <returns>
    /// Новый payload с версией существующей строки; если у существующей строки версии нет или
    /// JSON не разобран, возвращается новый payload без изменений.
    /// </returns>
    public static string PreserveExpectedVersion(
        string existingPayloadJson,
        string incomingPayloadJson)
    {
        try
        {
            if (JsonNode.Parse(existingPayloadJson) is not JsonObject existing
                || JsonNode.Parse(incomingPayloadJson) is not JsonObject incoming)
            {
                return incomingPayloadJson;
            }

            if (!existing.TryGetPropertyValue(FieldName, out var version) || version is null)
            {
                return incomingPayloadJson;
            }

            incoming[FieldName] = version.DeepClone();

            return incoming.ToJsonString(ApiJson.Options);
        }
        catch (JsonException)
        {
            // Битый payload уже будет отклонён движком; слияние не должно падать раньше.
            return incomingPayloadJson;
        }
    }
}
