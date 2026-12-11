using System.Net.Http.Json;
using BarberSearch.Contracts.BarberProfiles.BarberSchedule;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.Salons.AddSalonBarber;
using BarberSearch.Contracts.Salons.CreateSalon;
using BarberSearch.Contracts.Salons.GetSalonBarbers;
using BarberSearch.Contracts.Salons.UpdateSalonContactInfo;
using BarberSearch.Contracts.Salons.UpdateSalonLocation;
using BarberSearch.Contracts.Salons.UpdateSalonWorkingHours;

namespace BarberSearch.Mobile.Core.Api.Salons;

/// <summary>
/// HTTP-клиент салонов мастера-владельца: создание, правка адреса, контактов и часов работы,
/// состав салона.
/// </summary>
/// <remarks>
/// <para>
/// Клиент тонкий: адрес, сериализация и разбор ответа. Правила полей, тексты ошибок и
/// нормализация <c>isListed</c> живут в ViewModel, чтобы их можно было проверить без сети.
/// Тело уходит через <see cref="ApiJson.Options"/>: сервер принимает перечисления строками,
/// а числа в <c>kind</c> запрещены настройками JSON.
/// </para>
/// <para>
/// Дочерние ресурсы адресуются через салон (<c>api/v1/salons/{id}/...</c>): адрес, контакты,
/// часы и состав правятся только через агрегат-корень, и маршрут это отражает. Записи
/// отвечают <c>204</c> без тела, поэтому их ответ не читается; исключение — <c>PUT</c> часов
/// работы, который возвращает затронутых мастеров. <c>201</c> есть только у создания салона —
/// там клиенту нужен идентификатор из ответа.
/// </para>
/// </remarks>
public sealed class SalonsApi : ISalonsApi
{
    /// <summary>
    /// Адрес создания салона владельцем: профиль барбера берётся из токена.
    /// </summary>
    private static readonly string CreateOwnPath = ApiRoutes.Path("salons/own");

    private readonly HttpClient _httpClient;

    /// <summary>
    /// Создаёт клиент поверх настроенного <see cref="HttpClient"/>.
    /// </summary>
    /// <param name="httpClient">
    /// Клиент с заданным <see cref="HttpClient.BaseAddress"/> и обработчиком авторизации.
    /// </param>
    public SalonsApi(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);

        _httpClient = httpClient;
    }

    /// <inheritdoc />
    public async Task<Guid> CreateOwnAsync(
        CreateSalonRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, CreateOwnPath)
        {
            Content = JsonContent.Create(request, options: ApiJson.Options),
        };

        using var response = await _httpClient
            .SendAsync(httpRequest, cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw await BarberSearchApiException
                .FromResponseAsync(response, cancellationToken)
                .ConfigureAwait(false);
        }

        var created = await response.Content
            .ReadFromJsonAsync<CreatedResourceResponse>(ApiJson.Options, cancellationToken)
            .ConfigureAwait(false);

        return created is null || created.Id == Guid.Empty
            ? throw new InvalidOperationException("The API returned an empty salon response.")
            : created.Id;
    }

    /// <inheritdoc />
    public async Task UpdateLocationAsync(
        Guid salonId,
        UpdateSalonLocationRequest request,
        CancellationToken cancellationToken = default)
    {
        EnsureSalonId(salonId);
        ArgumentNullException.ThrowIfNull(request);

        using var httpRequest = new HttpRequestMessage(
            HttpMethod.Put,
            BuildSalonPath(salonId, "location"))
        {
            Content = JsonContent.Create(request, options: ApiJson.Options),
        };

        using var response = await _httpClient
            .SendAsync(httpRequest, cancellationToken)
            .ConfigureAwait(false);

        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task UpdateContactInfoAsync(
        Guid salonId,
        UpdateSalonContactInfoRequest request,
        CancellationToken cancellationToken = default)
    {
        EnsureSalonId(salonId);
        ArgumentNullException.ThrowIfNull(request);

        using var httpRequest = new HttpRequestMessage(
            HttpMethod.Put,
            BuildSalonPath(salonId, "contact-info"))
        {
            Content = JsonContent.Create(request, options: ApiJson.Options),
        };

        using var response = await _httpClient
            .SendAsync(httpRequest, cancellationToken)
            .ConfigureAwait(false);

        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<BarberScheduleDayResponse>> GetWorkingHoursAsync(
        Guid salonId,
        CancellationToken cancellationToken = default)
    {
        EnsureSalonId(salonId);

        using var response = await _httpClient
            .GetAsync(BuildSalonPath(salonId, "working-hours"), cancellationToken)
            .ConfigureAwait(false);

        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        var hours = await response.Content
            .ReadFromJsonAsync<SalonWorkingHoursResponse>(ApiJson.Options, cancellationToken)
            .ConfigureAwait(false);

        // Пустой список — «часы не заданы», а отсутствие поля — уже другая история: клиент
        // не должен принять потерю контракта за «ограничений нет» и показать форму по умолчанию.
        return hours?.WorkingHours ?? throw new InvalidOperationException(
            "The API returned an empty salon working hours response.");
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SalonHoursViolationResponse>> UpdateWorkingHoursAsync(
        Guid salonId,
        UpdateSalonWorkingHoursRequest request,
        CancellationToken cancellationToken = default)
    {
        EnsureSalonId(salonId);
        ArgumentNullException.ThrowIfNull(request);

        using var httpRequest = new HttpRequestMessage(
            HttpMethod.Put,
            BuildSalonPath(salonId, "working-hours"))
        {
            Content = JsonContent.Create(request, options: ApiJson.Options),
        };

        using var response = await _httpClient
            .SendAsync(httpRequest, cancellationToken)
            .ConfigureAwait(false);

        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        var update = await response.Content
            .ReadFromJsonAsync<SalonWorkingHoursUpdateResponse>(ApiJson.Options, cancellationToken)
            .ConfigureAwait(false);

        return update?.Affected ?? throw new InvalidOperationException(
            "The API returned an empty salon working hours response.");
    }

    /// <inheritdoc />
    public async Task ClearWorkingHoursAsync(
        Guid salonId,
        CancellationToken cancellationToken = default)
    {
        EnsureSalonId(salonId);

        using var response = await _httpClient
            .DeleteAsync(BuildSalonPath(salonId, "working-hours"), cancellationToken)
            .ConfigureAwait(false);

        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SalonBarberResponse>> GetBarbersAsync(
        Guid salonId,
        CancellationToken cancellationToken = default)
    {
        EnsureSalonId(salonId);

        using var response = await _httpClient
            .GetAsync(BuildSalonPath(salonId, "barbers"), cancellationToken)
            .ConfigureAwait(false);

        return await ReadBarbersAsync(response, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SalonBarberResponse>> SearchBarberCandidatesAsync(
        Guid salonId,
        string? search,
        CancellationToken cancellationToken = default)
    {
        EnsureSalonId(salonId);

        using var response = await _httpClient
            .GetAsync(BuildBarberCandidatesPath(salonId, search), cancellationToken)
            .ConfigureAwait(false);

        return await ReadBarbersAsync(response, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task AddBarberAsync(
        Guid salonId,
        Guid barberProfileId,
        CancellationToken cancellationToken = default)
    {
        EnsureSalonId(salonId);
        EnsureBarberProfileId(barberProfileId);

        using var httpRequest = new HttpRequestMessage(
            HttpMethod.Post,
            BuildSalonPath(salonId, "barbers"))
        {
            Content = JsonContent.Create(
                new AddSalonBarberRequest(barberProfileId),
                options: ApiJson.Options),
        };

        using var response = await _httpClient
            .SendAsync(httpRequest, cancellationToken)
            .ConfigureAwait(false);

        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task AddBarberByEmailAsync(
        Guid salonId,
        string email,
        CancellationToken cancellationToken = default)
    {
        EnsureSalonId(salonId);
        EnsureEmail(email);

        using var httpRequest = new HttpRequestMessage(
            HttpMethod.Post,
            BuildSalonPath(salonId, "barbers/by-email"))
        {
            Content = JsonContent.Create(
                new AddSalonBarberByEmailRequest(email),
                options: ApiJson.Options),
        };

        using var response = await _httpClient
            .SendAsync(httpRequest, cancellationToken)
            .ConfigureAwait(false);

        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task RemoveBarberAsync(
        Guid salonId,
        Guid barberProfileId,
        CancellationToken cancellationToken = default)
    {
        EnsureSalonId(salonId);
        EnsureBarberProfileId(barberProfileId);

        var path = BuildSalonPath(
            salonId,
            string.Concat("barbers/", barberProfileId.ToString()));

        using var response = await _httpClient
            .DeleteAsync(path, cancellationToken)
            .ConfigureAwait(false);

        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Собирает адрес салона или его дочернего ресурса.
    /// </summary>
    /// <remarks>
    /// Идентификатор форматируется <see cref="Guid.ToString()"/> — это формат <c>D</c>, который
    /// понимает маршрут <c>{salonId:guid}</c>; культура на него не влияет.
    /// </remarks>
    private static string BuildSalonPath(Guid salonId, string tail) =>
        string.Concat(ApiRoutes.Path("salons/"), salonId.ToString(), "/", tail);

    /// <summary>
    /// Собирает адрес поиска кандидатов: <c>search</c> добавляется только для непустой строки.
    /// </summary>
    /// <remarks>
    /// <c>null</c>, пустая и пробельная строка одинаково означают «ничего не ввели»: параметр
    /// не отправляется, и сервер не отвечает <c>400</c> на пустой запрос. Значение не тримится —
    /// строку готовит экран, — но экранируется: пробел и <c>&amp;</c> иначе развалили бы
    /// query-строку на лишние параметры.
    /// </remarks>
    private static string BuildBarberCandidatesPath(Guid salonId, string? search)
    {
        var path = BuildSalonPath(salonId, "barber-candidates");

        return string.IsNullOrWhiteSpace(search)
            ? path
            : string.Concat(path, "?search=", Uri.EscapeDataString(search));
    }

    /// <summary>
    /// Разбирает ответ со списком мастеров салона.
    /// </summary>
    /// <remarks>
    /// Пустой массив — законное «мастеров ещё нет», поэтому в пустой список превращается он,
    /// а <c>null</c> в теле считается потерей контракта и падает исключением: иначе экран
    /// показал бы «ничего нет» вместо ошибки.
    /// </remarks>
    private static async Task<IReadOnlyList<SalonBarberResponse>> ReadBarbersAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        var barbers = await response.Content
            .ReadFromJsonAsync<List<SalonBarberResponse>>(ApiJson.Options, cancellationToken)
            .ConfigureAwait(false);

        return barbers ?? throw new InvalidOperationException(
            "The API returned an empty salon barbers response.");
    }

    /// <summary>
    /// Отсекает пустой идентификатор салона до запроса.
    /// </summary>
    private static void EnsureSalonId(Guid salonId)
    {
        if (salonId == Guid.Empty)
        {
            throw new ArgumentException("The salon identifier must not be empty.", nameof(salonId));
        }
    }

    /// <summary>
    /// Отсекает пустой email до запроса.
    /// </summary>
    /// <remarks>
    /// Клиент не решает, «настоящий» ли адрес: это правило сервера, и его отказ
    /// (<c>salon.barbers.email.invalid</c>) объясняет экран. Здесь отсекается только пустая
    /// строка — запрос без адреса заведомо бессмыслен. Строку не тримим: её готовит экран,
    /// как и строку поиска кандидатов.
    /// </remarks>
    private static void EnsureEmail(string email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            throw new ArgumentException("The email must not be empty.", nameof(email));
        }
    }

    /// <summary>
    /// Отсекает пустой идентификатор профиля мастера до запроса.
    /// </summary>
    private static void EnsureBarberProfileId(Guid barberProfileId)
    {
        if (barberProfileId == Guid.Empty)
        {
            throw new ArgumentException(
                "The barber profile identifier must not be empty.",
                nameof(barberProfileId));
        }
    }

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
