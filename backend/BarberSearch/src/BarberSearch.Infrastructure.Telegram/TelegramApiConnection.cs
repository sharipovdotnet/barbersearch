using System.Net;
using System.Net.Sockets;

namespace BarberSearch.Infrastructure.Telegram;

/// <summary>
/// TCP-подключение к Bot API по заданному IP без изменения адреса запроса.
/// </summary>
/// <remarks>
/// <see cref="SocketsHttpHandler.ConnectCallback"/> подменяет только установку соединения:
/// целевой порт берётся из запроса, а имя хоста в URI остаётся <c>api.telegram.org</c>.
/// Поэтому SNI, проверка сертификата и заголовок <c>Host</c> не меняются. Остальные настройки
/// обработчика (редиректы, cookie, прокси, декомпрессия) остаются значениями по умолчанию —
/// такими же, как у стандартного первичного обработчика.
/// </remarks>
internal static class TelegramApiConnection
{
    /// <summary>
    /// Создаёт обработчик, который подключается к <paramref name="apiIpAddress"/> на порт
    /// из запроса.
    /// </summary>
    /// <param name="apiIpAddress">Проверенный IPv4/IPv6-адрес Bot API.</param>
    public static SocketsHttpHandler CreateHandler(IPAddress apiIpAddress)
    {
        ArgumentNullException.ThrowIfNull(apiIpAddress);

        return new SocketsHttpHandler
        {
            ConnectCallback = (context, cancellationToken) =>
                ConnectAsync(apiIpAddress, context.DnsEndPoint.Port, cancellationToken)
        };
    }

    private static async ValueTask<Stream> ConnectAsync(
        IPAddress apiIpAddress,
        int port,
        CancellationToken cancellationToken)
    {
        var socket = new Socket(apiIpAddress.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true
        };

        try
        {
            await socket.ConnectAsync(
                    new IPEndPoint(apiIpAddress, port),
                    cancellationToken)
                .ConfigureAwait(false);

            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            // Отмена или ошибка подключения не должны оставлять сокет открытым.
            socket.Dispose();
            throw;
        }
    }
}
