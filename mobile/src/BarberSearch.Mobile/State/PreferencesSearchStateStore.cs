using BarberSearch.Mobile.Core.Search;

namespace BarberSearch.Mobile.State;

/// <summary>
/// Хранилище последнего отправленного поиска в настройках платформы.
/// </summary>
/// <remarks>
/// <para>
/// Ключ <c>barbersearch.search</c> повторяет схему языка и темы (<c>barbersearch.locale</c>,
/// <c>barbersearch.theme</c>). На Android это <c>SharedPreferences</c> в песочнице приложения,
/// на iOS — <c>NSUserDefaults</c>: они переживают убийство процесса, force-stop и перезагрузку
/// на любой прошивке, и стираются только очисткой данных или удалением приложения.
/// </para>
/// <para>
/// Формат строки знает только <see cref="SearchStateCodec"/>. Ошибка чтения или записи не
/// роняет экран: недоступные настройки означают «снимка нет», и холодный старт идёт обычным
/// путём, как до среза.
/// </para>
/// </remarks>
public sealed class PreferencesSearchStateStore : ISearchStateStore
{
    /// <summary>
    /// Ключ снимка последнего поиска.
    /// </summary>
    private const string StorageKey = "barbersearch.search";

    /// <inheritdoc />
    public SavedSearch? Read()
    {
        try
        {
            return SearchStateCodec.Decode(
                Preferences.Default.Get(StorageKey, string.Empty));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public void Write(SavedSearch state)
    {
        ArgumentNullException.ThrowIfNull(state);

        try
        {
            Preferences.Default.Set(StorageKey, SearchStateCodec.Encode(state));
        }
        catch (Exception)
        {
            // Снимок не сохранился: холодный старт покажет пустую форму, но не упадёт.
        }
    }

    /// <inheritdoc />
    public void Clear()
    {
        try
        {
            Preferences.Default.Remove(StorageKey);
        }
        catch (Exception)
        {
            // Снимок остался: следующий старт прочитает его заново, а срок жизни отбросит.
        }
    }
}
