using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using BarberSearch.Contracts.Auth.Login;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Auth.QuickSignIn;

namespace BarberSearch.Mobile.Core.Api.QuickSignIn;

/// <summary>
/// HTTP-клиент входа по 4-значному коду: регистрация привязки, проверка кода и отзыв.
/// </summary>
/// <remarks>
/// <para>
/// Один класс — два порта, потому что тела и адреса принадлежат одному сценарию, а клиенты
/// разные: <see cref="RegisterAsync"/> идёт на авторизованном <c>HttpClient</c> (пользователя
/// сервер берёт из Bearer), а <see cref="UnlockAsync"/> и <see cref="RevokeAsync"/> — на
/// анонимном: сессии при первом входе ещё нет, а право на отзыв даёт ключ устройства.
/// Экземпляры создаёт DI из двух регистраций, поэтому заголовок здесь не выбирается вручную.
/// </para>
/// <para>
/// Код не логируется и не сохраняется: он живёт в теле запроса до ответа. Ключ устройства тоже
/// не попадает ни в исключения, ни в тексты — сервис его наружу не отдаёт.
/// </para>
/// </remarks>
public sealed class PinSignInApi : IPinSignInApi, IPinDeviceApi
{
    private static readonly string DevicesPath = ApiRoutes.Path("auth/quick-sign-in/devices");
    private static readonly string RevokePath = ApiRoutes.Path("auth/quick-sign-in/devices/revoke");
    private static readonly string UnlockPath = ApiRoutes.Path("auth/quick-sign-in/unlock");

    /// <summary>
    /// Размер ключа устройства: ровно 32 случайных байта.
    /// </summary>
    private const int DeviceKeySize = 32;

    private readonly HttpClient _httpClient;

    /// <summary>
    /// Создаёт клиент поверх настроенного <see cref="HttpClient"/>.
    /// </summary>
    /// <param name="httpClient">Клиент с заданным <see cref="HttpClient.BaseAddress"/>.</param>
    public PinSignInApi(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);

        _httpClient = httpClient;
    }

    /// <inheritdoc />
    public Task<PinDevice> RegisterAsync(
        string pin,
        CancellationToken cancellationToken = default) =>
        RegisterAsync(CreateDevice(), pin, cancellationToken);

    /// <inheritdoc />
    public async Task<PinDevice> RegisterAsync(
        PinDevice device,
        string pin,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentException.ThrowIfNullOrWhiteSpace(device.DeviceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(device.DeviceKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(pin);

        var request = new RegisterQuickSignInDeviceRequest(
            Guid.Parse(device.DeviceId),
            device.DeviceKey,
            pin,
            DeviceName: null,
            Platform: CurrentPlatform);

        using var response = await _httpClient
            .PostAsJsonAsync(DevicesPath, request, ApiJson.Options, cancellationToken)
            .ConfigureAwait(false);

        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        return device;
    }

    /// <inheritdoc />
    public async Task<PinUnlockResult> UnlockAsync(
        PinDevice device,
        string pin,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentException.ThrowIfNullOrWhiteSpace(pin);

        var request = new QuickSignInUnlockRequest(
            Guid.Parse(device.DeviceId),
            device.DeviceKey,
            pin);

        try
        {
            using var response = await _httpClient
                .PostAsJsonAsync(UnlockPath, request, ApiJson.Options, cancellationToken)
                .ConfigureAwait(false);

            if (response.IsSuccessStatusCode)
            {
                var tokens = await response.Content
                    .ReadFromJsonAsync<TokenResponse>(ApiJson.Options, cancellationToken)
                    .ConfigureAwait(false);

                return tokens is null || string.IsNullOrEmpty(tokens.RefreshToken)
                    ? new PinUnlockResult.Unavailable()
                    : new PinUnlockResult.Success(
                        new StoredTokens(tokens.AccessToken, tokens.RefreshToken));
            }

            throw await BarberSearchApiException
                .FromResponseAsync(response, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (BarberSearchApiException exception)
        {
            return MapFailure(exception);
        }
        catch (HttpRequestException)
        {
            return new PinUnlockResult.Unavailable();
        }
        catch (JsonException)
        {
            // Успешный статус с неразбираемым телом — нарушение контракта, а не вход.
            return new PinUnlockResult.Unavailable();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Таймаут HttpClient: для человека это «нет связи».
            return new PinUnlockResult.Unavailable();
        }
    }

    /// <inheritdoc />
    public async Task RevokeAsync(PinDevice device, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentException.ThrowIfNullOrWhiteSpace(device.DeviceId);

        var request = new RevokeQuickSignInDeviceRequest(
            Guid.Parse(device.DeviceId),
            device.DeviceKey);

        using var response = await _httpClient
            .PostAsJsonAsync(RevokePath, request, ApiJson.Options, cancellationToken)
            .ConfigureAwait(false);

        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Платформа телефона для аудита; в Core MAUI нет, поэтому только семейство ОС.
    /// </summary>
    private static string? CurrentPlatform =>
        OperatingSystem.IsAndroid() ? "Android" :
        OperatingSystem.IsIOS() ? "iOS" :
        null;

    /// <summary>
    /// Генерирует новую привязку: идентификатор и 32 случайных байта ключа.
    /// </summary>
    private static PinDevice CreateDevice() =>
        new(
            Guid.NewGuid().ToString(),
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(DeviceKeySize)));

    /// <summary>
    /// Переводит разобранный отказ сервера в итог проверки кода.
    /// </summary>
    /// <remarks>
    /// <c>400 quickSignIn.invalid</c> — единственный ответ, который означает «код неверный»:
    /// <c>attemptsLeft</c> в нём есть, когда код был неверным, и отсутствует, когда привязки
    /// нет. <c>410</c> — привязка отозвана. Остальные ответы, включая <c>400</c> формата,
    /// считаются недоступностью проверки, чтобы не удалить привязку из-за ошибки в запросе.
    /// </remarks>
    private static PinUnlockResult MapFailure(BarberSearchApiException exception)
    {
        if (exception.ErrorCodes.Contains(QuickSignInErrorCodes.Invalid))
        {
            return new PinUnlockResult.Invalid(exception.AttemptsLeft);
        }

        return (int)exception.StatusCode switch
        {
            (int)HttpStatusCode.Gone => new PinUnlockResult.Revoked(),
            (int)HttpStatusCode.TooManyRequests => new PinUnlockResult.TooManyRequests(),
            _ => new PinUnlockResult.Unavailable(),
        };
    }

    /// <summary>
    /// Бросает разобранную ошибку, если ответ неуспешный.
    /// </summary>
    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        throw await BarberSearchApiException
            .FromResponseAsync(response, cancellationToken)
            .ConfigureAwait(false);
    }
}
