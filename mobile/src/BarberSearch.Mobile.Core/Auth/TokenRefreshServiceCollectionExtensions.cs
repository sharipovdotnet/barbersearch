using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace BarberSearch.Mobile.Core.Auth;

/// <summary>
/// Регистрация общего механизма refresh и типизированных клиентов с Bearer в контейнере приложения.
/// </summary>
public static class TokenRefreshServiceCollectionExtensions
{
    /// <summary>
    /// Регистрирует общий координатор refresh (singleton) и обработчик (transient).
    /// </summary>
    /// <param name="services">Коллекция сервисов приложения.</param>
    /// <returns>Та же коллекция сервисов для цепочки вызовов.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="services"/> равен <c>null</c>.
    /// </exception>
    public static IServiceCollection AddTokenRefresh(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<TokenRefreshCoordinator>();
        services.AddTransient<AuthenticatedHttpHandler>();
        return services;
    }

    /// <summary>
    /// Типизированный клиент с Bearer и общим для приложения refresh.
    /// </summary>
    /// <typeparam name="TClient">Интерфейс клиента.</typeparam>
    /// <typeparam name="TImplementation">Реализация клиента.</typeparam>
    /// <param name="services">Коллекция сервисов приложения.</param>
    /// <param name="configureClient">Настройка клиента: адрес, таймаут и прочее.</param>
    /// <returns>Построитель клиента для дополнительных настроек.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="services"/> или <paramref name="configureClient"/> равен <c>null</c>.
    /// </exception>
    public static IHttpClientBuilder AddAuthenticatedHttpClient<TClient, TImplementation>(
        this IServiceCollection services, Action<HttpClient> configureClient)
        where TClient : class
        where TImplementation : class, TClient
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configureClient);

        return services.AddHttpClient<TClient, TImplementation>(configureClient)
            .AddHttpMessageHandler<AuthenticatedHttpHandler>();
    }

    /// <summary>
    /// Типизированный клиент с Bearer и общим для приложения refresh; настройка получает и
    /// провайдер сервисов.
    /// </summary>
    /// <typeparam name="TClient">Интерфейс клиента.</typeparam>
    /// <typeparam name="TImplementation">Реализация клиента.</typeparam>
    /// <param name="services">Коллекция сервисов приложения.</param>
    /// <param name="configureClient">
    /// Настройка клиента: адрес, таймаут и прочее; сервисы нужны, чтобы прочитать настройки приложения.
    /// </param>
    /// <returns>Построитель клиента для дополнительных настроек.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="services"/> или <paramref name="configureClient"/> равен <c>null</c>.
    /// </exception>
    public static IHttpClientBuilder AddAuthenticatedHttpClient<TClient, TImplementation>(
        this IServiceCollection services, Action<IServiceProvider, HttpClient> configureClient)
        where TClient : class
        where TImplementation : class, TClient
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configureClient);

        return services.AddHttpClient<TClient, TImplementation>(configureClient)
            .AddHttpMessageHandler<AuthenticatedHttpHandler>();
    }
}
