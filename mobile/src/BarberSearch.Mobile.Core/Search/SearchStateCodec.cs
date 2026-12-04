using System.Text.Json;
using System.Text.Json.Serialization;

namespace BarberSearch.Mobile.Core.Search;

/// <summary>
/// Формат строки снимка последнего поиска: единственное место, знающее, как он записан.
/// </summary>
/// <remarks>
/// <para>
/// Хранилище приложения — <c>Preferences</c>, а он держит строку, поэтому снимок живёт в JSON.
/// Имена свойств — веб-стиль (<see cref="JsonSerializerDefaults.Web"/>): camelCase и
/// регистронезависимое чтение, чтобы ключи не зависели от регистра и оставались читаемыми.
/// </para>
/// <para>
/// Перечисления пишутся именами (<see cref="JsonStringEnumConverter"/>), а не числами: порядок
/// значений <c>Language</c> и <c>SalonType</c> может измениться, а сохранённый снимок обязан
/// пережить такую перестановку. Дата — <see cref="DateOnly"/>, он сериализуется как
/// <c>yyyy-MM-dd</c> и не зависит от часового пояса устройства.
/// </para>
/// <para>
/// <see cref="Decode"/> не бросает: битая строка, чужой JSON и неизвестное имя enum'а — это
/// «снимка нет», и холодный старт идёт обычным путём.
/// </para>
/// </remarks>
public static class SearchStateCodec
{
    /// <summary>
    /// Настройки формата: веб-стиль и строковые имена перечислений.
    /// </summary>
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>
    /// Записывает снимок в строку для хранилища.
    /// </summary>
    /// <param name="state">Снимок последнего поиска.</param>
    /// <returns>Строка JSON.</returns>
    public static string Encode(SavedSearch state)
    {
        ArgumentNullException.ThrowIfNull(state);

        return JsonSerializer.Serialize(state, Options);
    }

    /// <summary>
    /// Читает снимок из строки хранилища.
    /// </summary>
    /// <param name="value">Строка из хранилища; <c>null</c> — ключа нет.</param>
    /// <returns>
    /// Снимок либо <c>null</c>: пустая строка, битый JSON, неизвестное имя enum'а и
    /// отсутствующее значение читаются как «снимка нет».
    /// </returns>
    public static SavedSearch? Decode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<SavedSearch>(value, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
