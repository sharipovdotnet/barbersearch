using System.Globalization;
using System.Net.Http.Json;
using BarberSearch.Contracts.BarberStatistics;

namespace BarberSearch.Mobile.Core.Api.Barber;

/// <summary>
/// HTTP-клиент статистики кабинета мастера.
/// </summary>
/// <remarks>
/// <para>
/// Одно чтение на период: <c>GET api/v1/barber/statistics?from=…&amp;to=…&amp;compare=…</c>.
/// Даты уходят календарными строками <c>yyyy-MM-dd</c> в инвариантной культуре — это локальные
/// дни салона, а не моменты, поэтому пересчитывать их в UTC нельзя. <c>compare</c> клиент
/// передаёт всегда явно: серверный default <c>false</c> не должен решать за экран, включено ли
/// сравнение. <c>salonId</c> в v1 не передаётся: фильтра по салону в мобильном экране нет.
/// </para>
/// <para>
/// Ручка <c>BarberOnly</c>: идентификатора профиля в пути нет, сервер берёт его из claim'а
/// <c>barber_profile_id</c>, поэтому запросить чужую статистику нечем.
/// </para>
/// <para>
/// <c>X-CSRF-TOKEN</c> и <c>X-Client-Surface</c> не отправляются — как у
/// <see cref="BarberBookingsApi"/>: первый не нужен Bearer-клиенту, второй пометил бы действие
/// мастера как действие клиента. Секция <c>series</c> в ответе не читается мобильным UI:
/// график по дням заменён семью столбцами по дням недели, и это осознанное отклонение от веба.
/// </para>
/// </remarks>
public sealed class BarberStatisticsApi : IBarberStatisticsApi
{
    private static readonly string StatisticsPath = ApiRoutes.Path("barber/statistics");

    private readonly HttpClient _httpClient;

    /// <summary>
    /// Создаёт клиент поверх настроенного <see cref="HttpClient"/>.
    /// </summary>
    /// <param name="httpClient">
    /// Клиент с заданным <see cref="HttpClient.BaseAddress"/> и обработчиком авторизации.
    /// </param>
    public BarberStatisticsApi(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);

        _httpClient = httpClient;
    }

    /// <inheritdoc />
    public async Task<BarberStatisticsResponse> GetAsync(
        DateOnly from,
        DateOnly toDate,
        bool compare,
        CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient
            .GetAsync(BuildStatisticsPath(from, toDate, compare), cancellationToken)
            .ConfigureAwait(false);

        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        var statistics = await response.Content
            .ReadFromJsonAsync<BarberStatisticsResponse>(ApiJson.Options, cancellationToken)
            .ConfigureAwait(false);

        // Пустое тело — нарушение контракта: экран ждёт все секции, и показывать нули
        // вместо ответа нельзя.
        return statistics ?? throw new InvalidOperationException(
            "The API returned an empty barber statistics response.");
    }

    /// <summary>
    /// Собирает адрес статистики с обязательными периодом и сравнением.
    /// </summary>
    /// <remarks>
    /// Оба параметра периода обязательны и форматируются в инвариантной культуре: русская
    /// культура дала бы точки и другой порядок, и сервер не разобрал бы дату. <c>compare</c>
    /// пишется парой <c>true</c>/<c>false</c>, а не <c>True</c>/<c>False</c>, чтобы не зависеть
    /// от культуры и от разбора <c>bool</c> на сервере.
    /// </remarks>
    private static string BuildStatisticsPath(DateOnly from, DateOnly to, bool compare) => string.Concat(
        StatisticsPath,
        "?from=",
        from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        "&to=",
        to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        "&compare=",
        compare ? "true" : "false");

    /// <summary>
    /// Бросает <see cref="BarberSearchApiException"/>, если ответ неуспешный.
    /// </summary>
    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw await BarberSearchApiException
                .FromResponseAsync(response, cancellationToken)
                .ConfigureAwait(false);
        }
    }
}
