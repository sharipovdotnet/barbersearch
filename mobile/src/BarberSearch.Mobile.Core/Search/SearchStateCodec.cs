using System.Globalization;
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
/// значений <c>SalonType</c> может измениться, а сохранённый снимок обязан пережить такую
/// перестановку. Дата — <see cref="DateOnly"/>, он сериализуется как <c>yyyy-MM-dd</c>,
/// а время — <c>HH:mm</c> в инвариантной культуре: секунды фильтру не нужны, а формат
/// двенадцатичасового цикла сломал бы запрос. Ни дата, ни время не зависят от пояса
/// устройства: сервер толкует их в поясе салона.
/// </para>
/// <para>
/// Неизвестные свойства пропускаются (<see cref="JsonUnmappedMemberHandling.Skip"/>): снимок
/// прошлой версии приложения мог содержать <c>language</c>, которого больше нет в поиске,
/// и такой файл обязан прочитаться, а не уронить холодный старт.
/// </para>
/// <para>
/// <see cref="Decode"/> не бросает: битая строка, чужой JSON, неизвестное имя enum'а и время
/// не в формате <c>HH:mm</c> — это «снимка нет», и холодный старт идёт обычным путём.
/// </para>
/// </remarks>
public static class SearchStateCodec
{
    /// <summary>
    /// Настройки формата: веб-стиль, строковые имена перечислений и время в <c>HH:mm</c>.
    /// </summary>
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(), new TimeOnlyJsonConverter() },
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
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
    /// Снимок либо <c>null</c>: пустая строка, битый JSON, неизвестное имя enum'а, время не
    /// в формате <c>HH:mm</c> и отсутствующее значение читаются как «снимка нет».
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

    /// <summary>
    /// Пишет и читает время снимка как <c>HH:mm</c> в инвариантной культуре.
    /// </summary>
    /// <remarks>
    /// Встроенный конвертер <see cref="TimeOnly"/> пишет время вместе с секундами и дробной
    /// частью, а снимку они не нужны: фильтр поиска — минуты. Чтение намеренно строгое —
    /// только <c>HH:mm</c>: всё остальное считается битым снимком, а не поводом угадывать
    /// «14:30 PM» или «2:30». Исключение превращает <see cref="Decode"/> в «снимка нет».
    /// </remarks>
    private sealed class TimeOnlyJsonConverter : JsonConverter<TimeOnly>
    {
        /// <summary>
        /// Формат времени снимка: часы и минуты, всегда двузначные.
        /// </summary>
        private const string Format = "HH:mm";

        /// <inheritdoc />
        public override TimeOnly Read(
            ref Utf8JsonReader reader,
            Type typeToConvert,
            JsonSerializerOptions options)
        {
            var text = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;

            if (text is not null
                && TimeOnly.TryParseExact(
                    text,
                    Format,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var time))
            {
                return time;
            }

            throw new JsonException("A saved search time must be written as HH:mm.");
        }

        /// <inheritdoc />
        public override void Write(
            Utf8JsonWriter writer,
            TimeOnly value,
            JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString(Format, CultureInfo.InvariantCulture));
    }
}
