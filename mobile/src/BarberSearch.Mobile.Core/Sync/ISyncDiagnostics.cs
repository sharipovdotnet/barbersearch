namespace BarberSearch.Mobile.Core.Sync;

/// <summary>
/// Журнал синхронизации без пользовательских данных.
/// </summary>
/// <remarks>
/// Core не ссылается на <c>Microsoft.Extensions.Logging</c>: приложение передаёт тонкий
/// адаптер над своим логгером, а Core только формирует <see cref="SyncDiagnostic"/>.
/// Адаптер обязан писать только разрешённые поля события и не добавлять к ним payload,
/// ключи, тексты и контактные данные. Метод синхронный и не бросает: журнал не должен
/// ломать синхронизацию.
/// </remarks>
public interface ISyncDiagnostics
{
    /// <summary>
    /// Записывает обезличенное событие.
    /// </summary>
    /// <param name="diagnostic">Событие только с разрешёнными полями.</param>
    void Record(SyncDiagnostic diagnostic);
}
