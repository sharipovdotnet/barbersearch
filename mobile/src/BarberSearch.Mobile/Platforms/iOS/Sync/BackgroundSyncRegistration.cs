using BarberSearch.Mobile.Core.Sync;
using BarberSearch.Mobile.Sync;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BarberSearch.Mobile;

/// <summary>
/// Платформенная часть композиционного корня для iOS.
/// </summary>
/// <remarks>
/// Реализует partial-метод <c>MauiProgram.RegisterPlatformBackgroundSync</c> и заменяет
/// <see cref="NullBackgroundSyncScheduler"/> на <see cref="IosBackgroundSyncScheduler"/>.
/// Общий <c>MauiProgram.cs</c> при этом не правится.
/// </remarks>
public static partial class MauiProgram
{
    /// <summary>
    /// Подключает планировщик фоновой синхронизации iOS.
    /// </summary>
    /// <param name="builder">Построитель приложения.</param>
    static partial void RegisterPlatformBackgroundSync(MauiAppBuilder builder)
    {
        builder.Services.RemoveAll<IBackgroundSyncScheduler>();
        builder.Services.AddSingleton<IBackgroundSyncScheduler, IosBackgroundSyncScheduler>();
    }
}
