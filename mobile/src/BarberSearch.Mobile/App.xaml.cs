using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Push;
using BarberSearch.Mobile.Core.Support;
using BarberSearch.Mobile.Core.Sync;
using BarberSearch.Mobile.Navigation;
using BarberSearch.Mobile.Push;
using BarberSearch.Mobile.Theming;

namespace BarberSearch.Mobile;

public partial class App : Application
{
	private readonly IServiceProvider _services;
	private readonly ThemeService _themes;
	private OutboxSyncCoordinator? _outboxCoordinator;
	private DeltaSyncCoordinator? _deltaCoordinator;

	public App(
		IServiceProvider services,
		ILocalization localization,
		ThemeService themes,
		PushOptions pushOptions)
	{
		ArgumentNullException.ThrowIfNull(services);
		ArgumentNullException.ThrowIfNull(localization);
		ArgumentNullException.ThrowIfNull(themes);
		ArgumentNullException.ThrowIfNull(pushOptions);

		// Язык читается здесь, а не в MauiProgram: к этому моменту платформенные настройки
		// уже доступны. До создания Shell остаётся выставить модульный Loc, которым
		// пользуются XAML-разметка и статические форматтеры.
		localization.Initialize();
		Loc.Current = localization;

#if ANDROID
		// Канал уведомлений создаётся после инициализации языка: его имя и описание видны
		// в настройках телефона и должны совпадать с языком интерфейса. Без push.json канал
		// не создаётся вовсе — ненастроенная функция не должна появляться в системе.
		if (pushOptions.Enabled)
		{
			AndroidNotifications.EnsureChannel(
				Android.App.Application.Context,
				Loc.T("Напоминания"),
				Loc.T("Напоминания о записях"));
		}
#endif

		InitializeComponent();

		_services = services;
		_themes = themes;

		// Страховка от накопления чужого кэша: если на старте сессии нет, пользовательское
		// пространство прошлого запуска уже никому не принадлежит. Очистка идёт в фоне и не
		// задерживает окно; залогиненного пользователя не касается — его кэш переживает старт.
		_ = ClearStaleUserCacheAsync();

		// Системные панели Android не участвуют в AppThemeBinding: их красит PlatformTheme
		// после каждой смены темы — и по выбору в «Профиле», и когда тему меняет система.
		RequestedThemeChanged += (_, args) => PlatformTheme.Apply(args.RequestedTheme == AppTheme.Dark);
	}

	protected override Window CreateWindow(IActivationState? activationState)
	{
		// Тема применяется до сборки Shell: страницы сразу строятся в нужной палитре и не
		// успевают мигнуть светлым. Здесь Application.Current уже задан, в отличие от
		// конструктора App.
		_themes.ApplyStored();

		// Локальные базы проверяются и мигрируют в фоне: Shell и окно не ждут миграцию.
		// Хранилища и фабрика ждут подготовку лениво при первом обращении, поэтому отдельного
		// барьера здесь нет; сбой инициализации не мешает онлайн-работе приложения.
		_ = InitializeLocalDataAsync();

		// Shell собирается из контейнера: страницы получают свои ViewModel через конструктор,
		// а не через Activator.CreateInstance из DataTemplate.
		var shell = _services.GetRequiredService<AppShell>();
		var window = new Window(shell);

		// Напоминание могло открыть приложение с холодного старта: цель нажатия уже лежит
		// в регистраторе переходов, но Shell в этот момент только собирается. Flush на
		// Created выполняется, когда окно и Shell уже на месте.
		var router = _services.GetRequiredService<NotificationTapRouter>();

		window.Created += (_, _) => router.ScheduleFlush();
		window.Resumed += OnWindowResumed;
		window.Stopped += OnWindowStopped;

		router.ScheduleFlush();

		// Роль задаёт стартовый экран: мастеру нужен кабинет, администратору —
		// администрирование, клиент остаётся на «Поиске». Резолв здесь же поднимает
		// подписку роутера на вход, а холодный старт планируется только после загрузки
		// Shell: до этого у навигации ещё нет готового окна. Повторный Loaded после
		// пересборки Shell при смене языка ничего не делает — старт планируется один раз.
		var roleLanding = _services.GetRequiredService<RoleLandingRouter>();

		shell.Loaded += (_, _) => roleLanding.ScheduleStartup();

		// Координатор офлайн-записи поднимает очередь после загрузки сессии: восстанавливает
		// строки, бывшие в полёте, чистит старые отказы и просит первый прогон. Запуск идёт
		// фоном и не задерживает окно; сбой очереди не должен мешать старту приложения.
		// Инвалидатор кэша слотов создаётся до первого прогона, чтобы не пропустить
		// Completed по брони, оставшейся в очереди с прошлого запуска.
		InitializeSlotCacheInvalidator();
		_outboxCoordinator = _services.GetRequiredService<OutboxSyncCoordinator>();
		_ = StartOutboxAsync(_outboxCoordinator);

		// Delta поднимается следом за очередью: координатор сам загрузит сессию, подпишется на
		// сеть, сессию и события очереди и попросит первый прогон. Координатор необязателен:
		// без него экраны и очередь работают как прежде, поэтому сбой его получения не должен
		// мешать открытию окна.
		_deltaCoordinator = TryGetDeltaCoordinator();
		_ = StartDeltaAsync(_deltaCoordinator);

		// Регистрация устройства — по Resumed, а не здесь: к этому моменту Activity ещё не
		// возобновлена, и системный диалог разрешения показать не из чего. Resumed приходит
		// и на первом запуске, и при каждом возврате в приложение.
		return window;
	}

	/// <summary>
	/// Обновляет счётчик непрочитанных и регистрирует устройство, когда сессия восстановлена
	/// из хранилища или приложение вернулось на экран.
	/// </summary>
	/// <remarks>
	/// Счётчик — подсказка: <see cref="ISupportUnreadService.RefreshAsync"/> сам гасит ошибки
	/// и не бросает, поэтому его вызов не ждёт ответа и не мешает появлению окна. Регистратор
	/// сам проверяет настройку, сессию и разрешение и тоже никогда не бросает исключений.
	/// </remarks>
	private async void OnWindowResumed(object? sender, EventArgs e)
	{
		_outboxCoordinator?.OnAppResumed();
		_deltaCoordinator?.OnAppResumed();

		_ = _services.GetRequiredService<ISupportUnreadService>().RefreshAsync();

		await _services.GetRequiredService<IPushRegistrar>().EnsureRegisteredAsync();
	}

	/// <summary>
	/// Останавливает внутренний таймер очереди, когда приложение ушло с экрана.
	/// </summary>
	/// <param name="sender">Окно.</param>
	/// <param name="e">Аргументы события.</param>
	private void OnWindowStopped(object? sender, EventArgs e)
	{
		_outboxCoordinator?.OnAppStopped();
		_deltaCoordinator?.OnAppStopped();
	}

	/// <summary>
	/// Запускает координатор очереди в фоне.
	/// </summary>
	/// <param name="coordinator">Координатор офлайн-записи.</param>
	/// <remarks>
	/// Ошибка запуска не должна ронять приложение: очередь — вспомогательная работа, а
	/// следующий триггер (сеть, возврат в приложение, вход) попробует снова.
	/// </remarks>
	private static async Task StartOutboxAsync(OutboxSyncCoordinator coordinator)
	{
		try
		{
			await coordinator.StartAsync().ConfigureAwait(false);
		}
		catch (Exception)
		{
			// Фоновая очередь не должна мешать запуску приложения.
		}
	}

	/// <summary>
	/// Создаёт инвалидатор кэша слотов, чтобы его подписка на очередь жила всё приложение.
	/// </summary>
	/// <remarks>
	/// Синглтон удерживается контейнером и событиями очереди, поэтому ссылку здесь хранить не
	/// нужно. Сбой композиции не должен мешать открытию окна: инвалидация — подсказка экрану,
	/// а следующий онлайн-запрос всё равно обновит сетку.
	/// </remarks>
	private void InitializeSlotCacheInvalidator()
	{
		try
		{
			_ = _services.GetRequiredService<BookingSlotCacheInvalidator>();
		}
		catch (Exception)
		{
			// Инвалидатор не создан — онлайн-чтение слотов продолжает работать.
		}
	}

	/// <summary>
	/// Получает координатор delta-синхронизации, если он зарегистрирован.
	/// </summary>
	/// <returns>Координатор или <c>null</c>, если сервис недоступен.</returns>
	/// <remarks>
	/// Ошибка композиции не должна ронять открытие окна: delta — вспомогательная работа, а
	/// очередь и экраны продолжат работать без неё.
	/// </remarks>
	private DeltaSyncCoordinator? TryGetDeltaCoordinator()
	{
		try
		{
			return _services.GetRequiredService<DeltaSyncCoordinator>();
		}
		catch (Exception)
		{
			return null;
		}
	}

	/// <summary>
	/// Запускает координатор delta-синхронизации в фоне.
	/// </summary>
	/// <param name="coordinator">Координатор delta-синхронизации или <c>null</c>.</param>
	/// <remarks>
	/// Ошибка запуска не должна ронять приложение: следующий триггер (возврат в приложение,
	/// сеть, вход, завершение операции очереди) попробует снова.
	/// </remarks>
	private static async Task StartDeltaAsync(DeltaSyncCoordinator? coordinator)
	{
		if (coordinator is null)
		{
			return;
		}

		try
		{
			await coordinator.StartAsync().ConfigureAwait(false);
		}
		catch (Exception)
		{
			// Фоновая синхронизация не должна мешать запуску приложения.
		}
	}

	/// <summary>
	/// Удаляет сохранённые данные пользователя, если на старте сессии нет.
	/// </summary>
	/// <remarks>
	/// Страховка на случай, когда завершение сессии не успело очистить кэш: процесс убили,
	/// приложение обновилось или сессия пропала при чтении хранилища. Сбой очистки не мешает
	/// запуску: кэш — вспомогательная копия, а следующий визит экрана всё равно попробует
	/// прочитать сеть.
	/// </remarks>
	private async Task ClearStaleUserCacheAsync()
	{
		try
		{
			var session = _services.GetRequiredService<TokenSession>();

			if (await session.IsAuthenticatedAsync().ConfigureAwait(false))
			{
				return;
			}

			await _services.GetRequiredService<ISessionDataCleaner>().ClearAsync().ConfigureAwait(false);
		}
		catch (Exception)
		{
			// Фоновая страховка: недоступная база или хранилище не должны ронять старт.
		}
	}

	/// <summary>
	/// Запускает проверку и миграцию локальных баз в фоне.
	/// </summary>
	/// <remarks>
	/// Окно не блокируется: локальные данные — вспомогательная часть, и приложение должно
	/// открываться даже при недоступном ключе или повреждённой базе. Состояние покажет
	/// диагностический экран, а не стартовый экран.
	/// </remarks>
	private async Task InitializeLocalDataAsync()
	{
		try
		{
			var initializer = _services.GetRequiredService<ILocalDataInitializer>();

			await initializer.InitializeAsync().ConfigureAwait(false);
		}
		catch (Exception)
		{
			// Фоновая подготовка: недоступные локальные данные не должны ронять запуск.
		}
	}
}
