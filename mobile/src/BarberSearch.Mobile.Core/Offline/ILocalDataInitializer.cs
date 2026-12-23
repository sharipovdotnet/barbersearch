namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Запуск проверки/миграции локальных данных в фоне при старте приложения.
/// </summary>
/// <remarks>
/// Приложение не ждёт миграцию перед показом Shell: инициализатор запускается в фоне, а
/// фабрика и хранилища ждут подготовку лениво при первом обращении. Состояние читает
/// диагностика, чтобы показать причину недоступности офлайн-режима.
/// </remarks>
public interface ILocalDataInitializer
{
    /// <summary>
    /// Текущее состояние локальных данных.
    /// </summary>
    LocalDataState State { get; }

    /// <summary>
    /// Проверяет и при необходимости мигрирует базы, применяя отложенный сброс.
    /// </summary>
    /// <param name="ct">Токен отмены.</param>
    /// <returns>Состояние после подготовки.</returns>
    Task<LocalDataState> InitializeAsync(CancellationToken ct = default);
}
