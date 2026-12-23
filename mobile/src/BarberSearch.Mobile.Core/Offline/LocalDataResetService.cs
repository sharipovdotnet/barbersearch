namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Отложенный сброс локальных баз и ключа по флагу следующего запуска.
/// </summary>
/// <remarks>
/// <para>
/// Сброс — единственный путь, который удаляет ключ. Обычный выход из аккаунта и <c>401</c>
/// ключ не трогают: офлайн-данные остаются зашифрованными и доступными после входа тем же
/// пользователем. Подтверждение в UI лишь устанавливает флаг; удаление выполняет фабрика при
/// следующем старте до проверки и миграции баз.
/// </para>
/// <para>
/// Удаляются только три базы, их <c>-wal</c>/<c>-shm</c>/<c>-journal</c>, временные
/// <c>*.migrating</c> и ключ. Сессия в <c>SecureStorage</c> и прочие файлы приложения не
/// затрагиваются. Если хотя бы один файл не удалился, флаг остаётся и сброс повторится при
/// следующем запуске.
/// </para>
/// </remarks>
public sealed class LocalDataResetService
{
    /// <summary>
    /// Суффиксы, которые могут принадлежать базе: WAL, shared-memory, журнал и временные файлы
    /// миграции.
    /// </summary>
    private static readonly string[] DatabaseSuffixes =
    [
        string.Empty,
        "-wal",
        "-shm",
        "-journal",
        ".migrating",
        ".migrating-wal",
        ".migrating-shm",
        ".migrating-journal",
    ];

    private readonly LocalDataPaths _paths;
    private readonly ILocalDataKeyStore _keyStore;
    private readonly ILocalDataResetStore _resetStore;
    private readonly ILocalDataLog? _log;
    private readonly IOfflineDiagnostics? _diagnostics;

    /// <summary>
    /// Создаёт сервис сброса.
    /// </summary>
    /// <param name="paths">Пути трёх баз.</param>
    /// <param name="keyStore">Хранилище ключа, который тоже удаляется сбросом.</param>
    /// <param name="resetStore">Флаг отложенного сброса.</param>
    /// <param name="log">Обезличенный журнал; может отсутствовать.</param>
    /// <param name="diagnostics">Обезличенный приёмник событий сброса; может отсутствовать.</param>
    public LocalDataResetService(
        LocalDataPaths paths,
        ILocalDataKeyStore keyStore,
        ILocalDataResetStore resetStore,
        ILocalDataLog? log = null,
        IOfflineDiagnostics? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(keyStore);
        ArgumentNullException.ThrowIfNull(resetStore);

        _paths = paths;
        _keyStore = keyStore;
        _resetStore = resetStore;
        _log = log;
        _diagnostics = diagnostics;
    }

    /// <summary>
    /// Проверяет, установлен ли флаг сброса.
    /// </summary>
    /// <param name="ct">Токен отмены.</param>
    /// <returns><c>true</c>, если сброс ждёт следующего старта.</returns>
    public Task<bool> IsPendingAsync(CancellationToken ct = default) =>
        _resetStore.IsResetPendingAsync(ct);

    /// <summary>
    /// Запрашивает сброс: ставит флаг, но ничего не удаляет сейчас.
    /// </summary>
    /// <param name="ct">Токен отмены.</param>
    public Task RequestAsync(CancellationToken ct = default) =>
        _resetStore.SetResetPendingAsync(ct);

    /// <summary>
    /// Выполняет сброс, если флаг установлен.
    /// </summary>
    /// <param name="ct">Токен отмены.</param>
    /// <returns>
    /// <c>true</c>, если сброса не было или он завершён и флаг снят; <c>false</c>, если хотя бы
    /// один файл или ключ удалить не удалось — тогда флаг остаётся для следующей попытки.
    /// </returns>
    public async Task<bool> ApplyPendingAsync(CancellationToken ct = default)
    {
        if (!await _resetStore.IsResetPendingAsync(ct).ConfigureAwait(false))
        {
            return true;
        }

        var failed = false;

        foreach (var database in LocalDataPaths.Databases)
        {
            var path = _paths.For(database);

            foreach (var suffix in DatabaseSuffixes)
            {
                if (!TryDeleteFile(path + suffix))
                {
                    failed = true;
                }
            }
        }

        try
        {
            await _keyStore.RemoveAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            failed = true;
        }

        if (failed)
        {
            Log("failed", LocalDataState.ResetPending);

            return false;
        }

        try
        {
            await _resetStore.ClearResetPendingAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            Log("flagClearFailed", LocalDataState.ResetPending);

            return false;
        }

        Log("applied", LocalDataState.Migrating);

        return true;
    }

    /// <summary>
    /// Удаляет файл, если он существует.
    /// </summary>
    /// <param name="path">Путь файла.</param>
    /// <returns><c>true</c>, если файла нет или он удалён.</returns>
    private static bool TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            return true;
        }
        catch (Exception)
        {
            // Файл занят или защищён: сброс не завершён, флаг останется до следующего старта.
            return false;
        }
    }

    /// <summary>
    /// Пишет обезличенный итог сброса.
    /// </summary>
    /// <param name="outcome">Короткий исход.</param>
    /// <param name="state">Состояние после попытки.</param>
    private void Log(string outcome, LocalDataState state)
    {
        if (_log is not null)
        {
            try
            {
                _log.Record(new LocalDataLogEntry(
                    LocalDataLogEvent.Reset,
                    State: state,
                    Outcome: outcome));
            }
            catch (Exception)
            {
                // Журнал не влияет на сброс.
            }
        }

        if (_diagnostics is null)
        {
            return;
        }

        try
        {
            _diagnostics.Record(new OfflineDiagnostic(
                OfflineDiagnosticArea.LocalData,
                "LocalData.Reset",
                Outcome: outcome));
        }
        catch (Exception)
        {
            // Диагностика не влияет на сброс.
        }
    }
}
