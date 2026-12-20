using BarberSearch.Application.SupportRequests;
using BarberSearch.Domain.SupportRequests;

namespace BarberSearch.Application.UnitTests.Fakes;

/// <summary>
/// Фейковый Telegram-пинг поддержки: запоминает вызовы и умеет бросить исключение.
/// </summary>
public sealed class FakeSupportTelegramNotifier : ISupportTelegramNotifier
{
    private readonly List<(SupportRequest Request, bool IsNewRequest)> _calls = [];

    public IReadOnlyList<(SupportRequest Request, bool IsNewRequest)> Calls => _calls;

    /// <summary>Исключение, которое бросит следующий вызов (проверка best-effort обработчика).</summary>
    public Exception? ThrowOnNotify { get; set; }

    public Task NotifyNewCustomerMessageAsync(
        SupportRequest request,
        bool isNewRequest,
        CancellationToken cancellationToken = default)
    {
        _calls.Add((request, isNewRequest));

        if (ThrowOnNotify is { } exception)
        {
            throw exception;
        }

        return Task.CompletedTask;
    }
}
