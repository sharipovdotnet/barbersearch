using BarberSearch.Mobile.Core.Sync;
using BarberSearch.Mobile.Sync;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BarberSearch.Mobile;

/// <summary>
/// Android-часть DI: подменяет null-планировщик на WorkManager.
/// </summary>
/// <remarks>
/// Файл лежит в <c>Platforms/Android</c>, поэтому собирается только для Android TFM.
/// Реализация partial-метода добавляет планировщик в отдельном файле, не правя общий
/// <c>MauiProgram</c>. <c>RemoveAll</c> нужен, потому что Core уже зарегистрировал
/// <see cref="NullBackgroundSyncScheduler"/>; без него в контейнере остались бы обе
/// регистрации и выбор зависел бы от порядка разрешения.
/// </remarks>
public static partial class MauiProgram
{
    /// <summary>
    /// Регистрирует Android-планировщик фоновой синхронизации.
    /// </summary>
    /// <param name="builder">Построитель приложения, чей контейнер дополняется регистрацией.</param>
    static partial void RegisterPlatformBackgroundSync(MauiAppBuilder builder)
    {
        builder.Services.RemoveAll<IBackgroundSyncScheduler>();
        builder.Services.AddSingleton<IBackgroundSyncScheduler, AndroidBackgroundSyncScheduler>();
    }
}
