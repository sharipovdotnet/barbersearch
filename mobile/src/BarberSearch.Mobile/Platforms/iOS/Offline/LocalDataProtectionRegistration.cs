using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Offline;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BarberSearch.Mobile;

/// <summary>
/// Платформенная часть композиционного корня для защиты файлов локальных баз на iOS.
/// </summary>
/// <remarks>
/// Реализует partial-метод <c>MauiProgram.RegisterPlatformLocalDataProtection</c> и заменяет
/// <see cref="NullLocalDataFileProtection"/> на <see cref="IosLocalDataFileProtection"/>. Общий
/// <c>MauiProgram.cs</c> при этом не правится. Отдельный iOS-ключ Keychain не регистрируется:
/// штатный <c>SecureStorage</c> MAUI 10.0.110 уже использует
/// <c>SecAccessible.AfterFirstUnlock</c>.
/// </remarks>
public static partial class MauiProgram
{
    /// <summary>
    /// Подключает iOS-защиту файлов локальных баз и исключение из iCloud backup.
    /// </summary>
    /// <param name="builder">Построитель приложения.</param>
    static partial void RegisterPlatformLocalDataProtection(MauiAppBuilder builder)
    {
        builder.Services.RemoveAll<ILocalDataFileProtection>();
        builder.Services.AddSingleton<ILocalDataFileProtection, IosLocalDataFileProtection>();
    }
}
