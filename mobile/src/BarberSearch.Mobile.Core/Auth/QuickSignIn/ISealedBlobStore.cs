namespace BarberSearch.Mobile.Core.Auth.QuickSignIn;

/// <summary>
/// Дешёвое хранилище запечатанного блоба: без биометрии и без диалогов.
/// </summary>
/// <remarks>
/// Блоб — это уже шифротекст, поэтому читать и писать его можно в любом месте, в том числе
/// из фонового refresh. Реализация в приложении лежит поверх <c>SecureStorage</c>: правила
/// <c>backup_rules.xml</c> уже исключают это хранилище из резервных копий.
/// </remarks>
public interface ISealedBlobStore
{
    /// <summary>
    /// Читает блоб.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Строка блоба или <c>null</c>, если его нет или хранилище повреждено.</returns>
    Task<string?> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Записывает блоб, заменяя прежний.
    /// </summary>
    /// <param name="blob">Строка блоба.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task SetAsync(string blob, CancellationToken cancellationToken = default);

    /// <summary>
    /// Удаляет блоб.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task RemoveAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Проверяет, есть ли блоб, — без чтения содержимого.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns><c>true</c>, если блоб есть.</returns>
    Task<bool> ExistsAsync(CancellationToken cancellationToken = default);
}
