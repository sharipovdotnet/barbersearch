using BarberSearch.Application.Push.BarberRequest;
using BarberSearch.Domain.BarberRequests;
using CSharpFunctionalExtensions;
using Shared;

namespace BarberSearch.Application.UnitTests.Fakes;

/// <summary>
/// In-memory <see cref="IBarberRequestPushNotifier"/> для тестов обработчиков решения
/// по заявке на мастера.
/// </summary>
/// <remarks>
/// Запоминает, какая заявка пришла в уведомитель и в каком она была статусе: по статусу
/// реальный уведомитель выбирает вид, а тест проверяет, что обработчик поставил уведомление
/// уже после решения. <see cref="Failure"/> подменяет исход постановки в очередь: сбой push
/// не должен откатывать решение.
/// </remarks>
public sealed class FakeBarberRequestPushNotifier : IBarberRequestPushNotifier
{
    /// <summary>Сколько раз обработчик ставил уведомление.</summary>
    public int Calls { get; private set; }

    /// <summary>Заявка, которую получил уведомитель; <c>null</c> — вызова не было.</summary>
    public BarberRequest? LastRequest { get; private set; }

    /// <summary>
    /// Хук внутри вызова: тест проверяет, что push ставится ещё в открытой транзакции.
    /// </summary>
    public Action<BarberRequest>? OnNotify { get; set; }

    /// <summary>Результат, который вернёт уведомитель; по умолчанию успех.</summary>
    public Failure? Failure { get; set; }

    public Task<UnitResult<Failure>> NotifyDecisionAsync(
        BarberRequest request,
        CancellationToken cancellationToken = default)
    {
        Calls++;
        LastRequest = request;
        OnNotify?.Invoke(request);

        return Task.FromResult(Failure is null
            ? UnitResult.Success<Failure>()
            : UnitResult.Failure(Failure));
    }
}
