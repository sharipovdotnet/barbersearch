namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Однократная инициализация нативного провайдера SQLCipher до первого соединения.
/// </summary>
/// <remarks>
/// <para>
/// <c>Microsoft.Data.Sqlite.Core</c> не подключает нативную библиотеку сам: выбор провайдера
/// делает <c>SQLitePCL.Batteries_V2.Init()</c>. Без этого вызова первое открытие базы падает с
/// сообщением о неинициализированном провайдере, поэтому фабрика соединений и тесты вызывают
/// этот метод до создания <c>SqliteConnection</c>.
/// </para>
/// <para>
/// Инициализация глобальна для процесса и потокобезопасна: повторные вызовы ничего не делают.
/// Если <c>Init</c> бросил исключение, флаг не выставляется, и следующий вызов попробует снова.
/// </para>
/// </remarks>
public static class SqlCipherInitializer
{
    private static readonly object Gate = new();
    private static bool _initialized;

    /// <summary>
    /// Инициализирует провайдер SQLCipher ровно один раз на процесс.
    /// </summary>
    /// <remarks>
    /// Метод идемпотентен. Ошибка инициализации не запоминается: следующий вызов повторит
    /// попытку, а вызывающий код получит исходное исключение.
    /// </remarks>
    public static void EnsureInitialized()
    {
        if (_initialized)
        {
            return;
        }

        lock (Gate)
        {
            if (_initialized)
            {
                return;
            }

            SQLitePCL.Batteries_V2.Init();
            _initialized = true;
        }
    }
}
