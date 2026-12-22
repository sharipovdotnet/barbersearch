namespace BarberSearch.Mobile.Core.Auth;

/// <summary>
/// Очистка данных, принадлежащих завершившейся сессии.
/// </summary>
/// <remarks>
/// <see cref="TokenSession"/> не знает о локальном кэше и не должен: сессия владеет парой
/// токенов, а пользовательское пространство кэша — отдельное хранилище. Этот порт соединяет
/// их: при выходе или отказе сервера продлить пару сессия просит очиститель стереть всё,
/// что принадлежало пользователю. Исключение очистителя не отменяет завершение сессии.
/// </remarks>
public interface ISessionDataCleaner
{
    /// <summary>
    /// Стирает пользовательские данные, не трогая публичные.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task ClearAsync(CancellationToken cancellationToken = default);
}
