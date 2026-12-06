using System.Globalization;

namespace BarberSearch.Infrastructure.Postgresql.Configurations;

/// <summary>
/// Строит SQL-фрагменты check-ограничений и фильтров индексов из перечислений и констант,
/// чтобы числовые значения не задавались в конфигурациях EF Core магическими числами.
/// </summary>
/// <remarks>
/// В базе перечисления хранятся именами (<c>BookingStatus.Pending</c> → <c>'Pending'</c>),
/// поэтому ограничения и фильтры сравнивают колонку с текстовыми литералами. Значения берутся
/// из <see cref="Enum.GetValues{TEnum}"/>, поэтому новое значение перечисления автоматически
/// попадает в ограничение. Готовые строки должны совпадать с уже применёнными миграциями
/// посимвольно: иное написание EF Core увидит как изменение модели.
/// </remarks>
internal static class CheckConstraintSql
{
    /// <summary>
    /// Все значения перечисления: <c>column IN ('value', ...)</c> в порядке объявления.
    /// </summary>
    public static string EnumIn<TEnum>(string column)
        where TEnum : struct, Enum
        => EnumIn(column, Enum.GetValues<TEnum>());

    /// <summary>
    /// Заданный набор значений перечисления: <c>column IN ('value', ...)</c> — например,
    /// активные статусы брони. Порядок аргументов сохраняется.
    /// </summary>
    public static string EnumIn<TEnum>(string column, params TEnum[] values)
        where TEnum : struct, Enum
    {
        ArgumentNullException.ThrowIfNull(values);

        if (values.Length == 0)
        {
            throw new ArgumentException("At least one enum value is required.", nameof(values));
        }

        var names = values.Select(ToLiteral);

        return $"{column} IN ({string.Join(", ", names)})";
    }

    /// <summary>
    /// Одно значение перечисления как SQL-литерал: <c>'value'</c>. Нужен для равенств
    /// в фильтрах частичных индексов — <c>kind = 'Upcoming'</c>.
    /// </summary>
    public static string EnumLiteral<TEnum>(TEnum value)
        where TEnum : struct, Enum
        => ToLiteral(value);

    /// <summary>
    /// Числовой диапазон: <c>column BETWEEN {min} AND {max}</c> с двумя знаками после точки
    /// (формат <c>0.00</c>), как в уже применённых миграциях.
    /// </summary>
    public static string DecimalRange(string column, decimal min, decimal max)
    {
        var minText = min.ToString("0.00", CultureInfo.InvariantCulture);
        var maxText = max.ToString("0.00", CultureInfo.InvariantCulture);

        return $"{column} BETWEEN {minText} AND {maxText}";
    }

    private static string ToLiteral<TEnum>(TEnum value)
        where TEnum : struct, Enum
        => $"'{value.ToString().Replace("'", "''", StringComparison.Ordinal)}'";
}
