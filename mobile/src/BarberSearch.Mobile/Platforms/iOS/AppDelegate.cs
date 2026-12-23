using BarberSearch.Mobile.Sync;
using Foundation;
using UIKit;

namespace BarberSearch.Mobile;

[Register("AppDelegate")]
public class AppDelegate : MauiUIApplicationDelegate
{
	/// <summary>
	/// Регистрирует обработчики фоновой синхронизации до завершения запуска приложения.
	/// </summary>
	/// <param name="application">Приложение iOS.</param>
	/// <param name="launchOptions">Параметры запуска либо <c>null</c>, если их нет.</param>
	/// <returns>Результат штатного запуска MAUI.</returns>
	/// <remarks>
	/// Система требует зарегистрировать обработчики <c>BGTaskScheduler</c> до возврата из
	/// <c>FinishedLaunching</c>, иначе отложенная задача не получит обработчик. Регистрация
	/// выполняется ровно один раз и не создаёт <c>App</c>/Shell/страницы: обработчик работает
	/// только с сервисами Core из DI и не показывает UI.
	/// </remarks>
	public override bool FinishedLaunching(UIApplication application, NSDictionary? launchOptions)
	{
		var launched = base.FinishedLaunching(application, launchOptions);

		IosBackgroundSyncHandler.Register();

		return launched;
	}

	protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
