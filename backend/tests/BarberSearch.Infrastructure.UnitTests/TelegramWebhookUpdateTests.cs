using System.Text.Json;
using BarberSearch.Infrastructure.Telegram;
using Xunit;

namespace BarberSearch.Infrastructure.UnitTests;

/// <summary>
/// Wire-модель вебхука Telegram: отправитель <c>from.username</c> разбирается из того же
/// <see cref="TelegramMessage"/>, что и у polling, а отсутствие <c>from</c> не ломает разбор.
/// </summary>
public class TelegramWebhookUpdateTests
{
    [Fact]
    public void Deserializes_sender_username_from_message()
    {
        var update = JsonSerializer.Deserialize<TelegramWebhookUpdate>(
            """
            {
              "update_id": 42,
              "message": {
                "text": "/start VAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
                "chat": { "id": 777 },
                "from": { "id": 123, "username": "Ivan_Barber", "first_name": "Ivan" }
              }
            }
            """);

        Assert.NotNull(update);
        Assert.Equal(42, update.UpdateId);
        Assert.Equal("/start VAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", update.Message?.Text);
        Assert.Equal(777, update.Message?.Chat?.Id);
        Assert.Equal("Ivan_Barber", update.Message?.From?.Username);
    }

    [Fact]
    public void Missing_sender_stays_null()
    {
        var update = JsonSerializer.Deserialize<TelegramWebhookUpdate>(
            """
            {
              "update_id": 43,
              "message": {
                "text": "/start ABC",
                "chat": { "id": 778 }
              }
            }
            """);

        Assert.NotNull(update);
        Assert.Null(update.Message?.From);
        Assert.Equal(778, update.Message?.Chat?.Id);
    }
}
