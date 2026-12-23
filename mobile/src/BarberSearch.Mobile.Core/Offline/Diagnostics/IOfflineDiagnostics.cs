namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Приёмник обезличенных событий локальной диагностики.
/// </summary>
/// <remarks>
/// Core не ссылается на <c>Microsoft.Extensions.Logging</c>: приложение передаёт тонкий
/// адаптер над своим журналом и локальными счётчиками. Приёмник синхронный и не должен
/// бросать наружу: диагностика — вспомогательный канал и не может ломать очередь, кэш или
/// синхронизацию. В событие попадают только разрешённые поля <see cref="OfflineDiagnostic"/>.
/// </remarks>
public interface IOfflineDiagnostics
{
    /// <summary>
    /// Записывает обезличенное событие.
    /// </summary>
    /// <param name="diagnostic">Событие только с разрешёнными полями.</param>
    void Record(OfflineDiagnostic diagnostic);
}

/// <summary>
/// Приёмник, который ничего не делает.
/// </summary>
/// <remarks>
/// Нужен композиционным сценариям и тестам, где диагностика не подключена, но сервис
/// по-прежнему принимает необязательный приёмник последним параметром.
/// </remarks>
public sealed class NullOfflineDiagnostics : IOfflineDiagnostics
{
    /// <summary>
    /// Единственный экземпляр заглушки.
    /// </summary>
    public static NullOfflineDiagnostics Instance { get; } = new();

    /// <inheritdoc />
    public void Record(OfflineDiagnostic diagnostic)
    {
    }
}
