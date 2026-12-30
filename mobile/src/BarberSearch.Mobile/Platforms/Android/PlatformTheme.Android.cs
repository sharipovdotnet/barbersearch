using Android.App;
using AndroidX.Core.View;
using Microsoft.Maui.ApplicationModel;

namespace BarberSearch.Mobile.Theming;

/// <summary>
/// Статус-бар и навигационная панель Android в цвете текущей темы.
/// </summary>
/// <remarks>
/// <para>
/// Цвета — те же токены <c>Background</c> и <c>BackgroundDark</c> из <c>Colors.xaml</c>,
/// но литералами: ресурсы Android и словарь MAUI друг друга не видят, как и в
/// <c>Platforms/Android/Resources/values/colors.xml</c>.
/// </para>
/// <para>
/// Начиная с Android 15 окно рисуется edge-to-edge: <c>SetStatusBarColor</c> система
/// игнорирует, системные панели прозрачны, и под ними виден фон окна. Поэтому фон decor view
/// красится в цвет темы на всех версиях — он же служит подложкой под прозрачным
/// <c>AppBarLayout</c> Shell (стиль <c>MauiAppBarLayout</c> переопределён в
/// <c>styles.xml</c>), иначе непрозрачный <c>colorPrimary</c> закрывал бы фон статус-бара,
/// и тёмные значки терялись бы на тёмной полосе. На 24–34 те же цвета дополнительно
/// передаются в <c>SetStatusBarColor</c>/<c>SetNavigationBarColor</c>.
/// </para>
/// <para>
/// Вместе с фоном переключается и цвет значков: на светлом фоне они тёмные, на тёмном —
/// светлые. Без этого приложение выглядело бы сломанным на границе с системой.
/// </para>
/// </remarks>
public static partial class PlatformTheme
{
    private static readonly Android.Graphics.Color LightBar = Android.Graphics.Color.Rgb(255, 255, 255);

    private static readonly Android.Graphics.Color DarkBar = Android.Graphics.Color.Rgb(10, 10, 10);

    private static partial void ApplyPlatform(bool isDark)
    {
        if (Microsoft.Maui.ApplicationModel.Platform.CurrentActivity is not Activity activity
            || activity.Window is not { } window
            || window.DecorView is not { } decorView)
        {
            return;
        }

        var barColor = isDark ? DarkBar : LightBar;

        // Фон окна нужен на всех версиях: на 15+ он виден под прозрачными системными панелями,
        // а на младших — под прозрачным AppBarLayout Shell (MauiAppBarLayout в styles.xml).
        decorView.SetBackgroundColor(barColor);

        if (!OperatingSystem.IsAndroidVersionAtLeast(35))
        {
            // На 24–34 системные панели ещё красятся напрямую.
            window.SetStatusBarColor(barColor);
            window.SetNavigationBarColor(barColor);
        }

        var controller = WindowCompat.GetInsetsController(window, decorView);

        if (controller is not null)
        {
            controller.AppearanceLightStatusBars = !isDark;
            controller.AppearanceLightNavigationBars = !isDark;
        }
    }
}
