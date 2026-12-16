using System.Net;
using System.Net.Sockets;
using BarberSearch.Application.Notifications;
using Microsoft.Extensions.DependencyInjection;

namespace BarberSearch.Infrastructure.Telegram;

/// <summary>
/// Регистрация Telegram-канала в композиционном корне.
/// </summary>
/// <remarks>
/// Настройки приходят уже связанными: Web читает секцию <c>Telegram</c> так же, как
/// <c>Email</c>, <c>Reminders</c> и <c>App</c>. Слой Application этот тип не видит —
/// он знает только <see cref="ITelegramBot"/> и <see cref="ITelegramSender"/>.
/// </remarks>
public static class TelegramSenderExtensions
{
    /// <summary>
    /// Регистрирует настройки бота, публичный порт <see cref="ITelegramBot"/> и
    /// HTTP-отправитель <see cref="ITelegramSender"/> синглтонами.
    /// </summary>
    /// <param name="services">Коллекция сервисов композиционного корня.</param>
    /// <param name="options">Связанная секция <c>Telegram</c>; пустая секция допустима.</param>
    public static IServiceCollection AddTelegramSender(
        this IServiceCollection services,
        TelegramOptions options)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);

        // Telegram:UpdateMode — явная настройка: неверное значение должно ронять старт,
        // а не молча оставлять вебхук или polling. Пустое значение — режим webhook.
        _ = options.UpdateModeValue;

        // Telegram:ApiIpAddress — явная настройка: если адрес задан, он обязан быть корректным
        // IP, иначе приложение падает на старте. Пустое значение — обычный режим с DNS.
        var apiIpAddress = ParseApiIpAddress(options.ApiIpAddress);

        services.AddSingleton(options);
        services.AddSingleton<ITelegramBot>(options);

        // Отдельного NuGet-пакета для Bot API нет: отправка — обычный POST формы через
        // именованный HttpClient с таймаутом одного вызова.
        var httpClientBuilder = services.AddHttpClient(
            TelegramSender.HTTP_CLIENT_NAME,
            client => client.Timeout = TelegramSender.REQUEST_TIMEOUT);

        if (apiIpAddress is not null)
        {
            // Подменяется только установка TCP-соединения. Имя хоста в URI остаётся
            // api.telegram.org, поэтому SNI, проверка сертификата и Host не меняются.
            // Без настройки первичный обработчик не трогаем — поведение фабрики прежнее.
            httpClientBuilder.ConfigurePrimaryHttpMessageHandler(
                () => TelegramApiConnection.CreateHandler(apiIpAddress));
        }

        services.AddSingleton<ITelegramSender, TelegramSender>();

        // Опрос обновлений использует тот же именованный HttpClient ("telegram"), поэтому
        // Telegram:ApiIpAddress и таймаут одного запроса действуют и на getUpdates/deleteWebhook.
        services.AddSingleton<ITelegramUpdateReceiver, TelegramUpdateClient>();

        return services;
    }

    private static IPAddress? ParseApiIpAddress(string? value)
    {
        var configured = value?.Trim();
        if (string.IsNullOrEmpty(configured))
        {
            return null;
        }

        if (!IPAddress.TryParse(configured, out var address)
            || (address.AddressFamily == AddressFamily.InterNetwork
                && configured.Split('.').Length != 4))
        {
            // IPAddress.TryParse принимает сокращённые IPv4-записи вида «1.2.3» или «1234».
            // Для явной настройки это почти наверняка опечатка, поэтому IPv4 принимаем
            // только полной записью из четырёх октетов.
            throw new InvalidOperationException(
                "The configuration key 'Telegram:ApiIpAddress' must contain a valid IPv4 or IPv6 " +
                $"address, but was '{configured}'.");
        }

        return address;
    }
}
