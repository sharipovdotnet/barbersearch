using BarberSearch.Mobile.Core.Navigation;
using BarberSearch.Mobile.Navigation;
using BarberSearch.Mobile.Pages;

namespace BarberSearch.Mobile;

public partial class AppShell : Shell
{
	/// <summary>
	/// Маршруты Shell регистрируются один раз: смена языка создаёт новый Shell, но таблица
	/// маршрутов у Shell глобальная, и повторная регистрация того же маршрута — ошибка.
	/// </summary>
	private static bool _routesRegistered;

	public AppShell(IServiceProvider services)
	{
		ArgumentNullException.ThrowIfNull(services);

		InitializeComponent();

		SearchTab.Content = services.GetRequiredService<SearchPage>();
		MessagesTab.Content = services.GetRequiredService<MessagesPage>();
		BookingsTab.Content = services.GetRequiredService<BookingsPage>();
		ProfileTab.Content = services.GetRequiredService<ProfilePage>();

		if (_routesRegistered)
		{
			return;
		}

		_routesRegistered = true;

		// Карточка мастера — не вкладка, а маршрут поверх стека «Поиска»: так возврат
		// к списку сохраняет и город, и найденных мастеров.
		Routing.RegisterRoute(BarberPage.Route, new PageRouteFactory<BarberPage>(services));

		// Выбор специализации и услуги тоже открывается поверх вкладки «Поиск»: возврат
		// сохраняет введённые фильтры и найденную выдачу, а сам выбор сразу применяется
		// к фильтру.
		Routing.RegisterRoute(
			SpecializationSelectPage.Route,
			new PageRouteFactory<SpecializationSelectPage>(services));
		Routing.RegisterRoute(
			HairServiceSelectPage.Route,
			new PageRouteFactory<HairServiceSelectPage>(services));

		// Услуга в «Свободном времени» карточки тоже выбирается отдельным экраном: в MAUI
		// у Picker нет optgroup, а список группируется по специализациям.
		Routing.RegisterRoute(
			BarberCardServiceSelectPage.Route,
			new PageRouteFactory<BarberCardServiceSelectPage>(services));

		// Просмотр работ открывается поверх карточки: возврат оставляет её на прежнем месте,
		// а системная кнопка «назад» закрывает просмотр без своего кода.
		Routing.RegisterRoute(
			PortfolioPhotoPage.Route,
			new PageRouteFactory<PortfolioPhotoPage>(services));

		// Перенос и отзыв открываются поверх стека «Записей» и закрываются возвратом:
		// список под ними сохраняет вкладку, прокрутку и уже загруженные строки.
		Routing.RegisterRoute(
			RescheduleBookingPage.Route,
			new PageRouteFactory<RescheduleBookingPage>(services));
		Routing.RegisterRoute(
			ReviewBookingPage.Route,
			new PageRouteFactory<ReviewBookingPage>(services));

		// Хаб «Сообщений» — корень вкладки, а чат поддержки, история и деталь обращения
		// открываются поверх его стека: возврат оставляет хаб на месте, чат сохраняет
		// черновик, а дочерние страницы прячут полосу вкладок.
		Routing.RegisterRoute(
			SupportPage.Route,
			new PageRouteFactory<SupportPage>(services));
		Routing.RegisterRoute(
			SupportHistoryPage.Route,
			new PageRouteFactory<SupportHistoryPage>(services));
		Routing.RegisterRoute(
			SupportRequestPage.Route,
			new PageRouteFactory<SupportRequestPage>(services));

		// Разделы кабинета открываются поверх стека «Профиля»: вкладка остаётся хабом,
		// а возврат не теряет ни вход, ни загруженный профиль.
		Routing.RegisterRoute(
			AccountProfilePage.Route,
			new PageRouteFactory<AccountProfilePage>(services));

		// Заявка на роль мастера открывается строкой из хаба «Профиля» и живёт поверх его
		// стека: возврат оставляет вкладку и загруженный профиль на месте.
		Routing.RegisterRoute(
			BarberRequestPage.Route,
			new PageRouteFactory<BarberRequestPage>(services));

		// Кабинет мастера — один экран с шестью разделами, тоже поверх стека «Профиля»:
		// маршрут у кабинета один, а разделы переключаются внутри страницы. Дочерние экраны
		// кабинета открываются поверх него и закрываются возвратом, поэтому кабинет
		// перечитывает /me и активирует свой раздел на Pop.
		Routing.RegisterRoute(
			BarberCabinetRoutes.Cabinet,
			new PageRouteFactory<BarberCabinetPage>(services));
		Routing.RegisterRoute(
			BarberCabinetRoutes.CreateBooking,
			new PageRouteFactory<BarberBookingCreatePage>(services));
		Routing.RegisterRoute(
			BarberCabinetRoutes.RescheduleBooking,
			new PageRouteFactory<BarberBookingReschedulePage>(services));
		Routing.RegisterRoute(
			BarberCabinetRoutes.BookingNote,
			new PageRouteFactory<BarberBookingNotePage>(services));
		Routing.RegisterRoute(
			BarberCabinetRoutes.Onboarding,
			new PageRouteFactory<BarberOnboardingPage>(services));
		Routing.RegisterRoute(
			BarberCabinetRoutes.Notifications,
			new PageRouteFactory<BarberNotificationsPage>(services));

		// Статистика теперь и раздел кабинета, и отдельная страница маршрута: вход из
		// кабинета (вкладка и меню «Ещё») открывает раздел без push, а маршрут остаётся для
		// прямого открытия статистики. Обе точки показывают один и тот же
		// BarberStatisticsView, поэтому страница не дублирует её состояние.
		Routing.RegisterRoute(
			BarberCabinetRoutes.Statistics,
			new PageRouteFactory<BarberStatisticsPage>(services));
		Routing.RegisterRoute(
			BarberCabinetRoutes.EditProfile,
			new PageRouteFactory<BarberProfileEditPage>(services));
		Routing.RegisterRoute(
			BarberCabinetRoutes.ServiceEditor,
			new PageRouteFactory<BarberServiceEditorPage>(services));

		// Создание и добавление салона открываются кнопками из раздела «Салоны» и живут
		// поверх кабинета: возврат оставляет раздел на месте, а сам раздел перечитывает
		// список на Pop.
		Routing.RegisterRoute(
			BarberCabinetRoutes.CreateSalon,
			new PageRouteFactory<BarberSalonCreatePage>(services));
		Routing.RegisterRoute(
			BarberCabinetRoutes.AddSalon,
			new PageRouteFactory<BarberSalonAddPage>(services));

		// Правка данных салона, его часы работы и состав открываются кнопками карточки
		// раздела «Салоны» и живут поверх кабинета: возврат оставляет раздел на месте, а сам
		// раздел перечитывает список на Pop.
		Routing.RegisterRoute(
			BarberCabinetRoutes.EditSalon,
			new PageRouteFactory<BarberSalonEditPage>(services));
		Routing.RegisterRoute(
			BarberCabinetRoutes.SalonHours,
			new PageRouteFactory<BarberSalonHoursPage>(services));
		Routing.RegisterRoute(
			BarberCabinetRoutes.SalonBarbers,
			new PageRouteFactory<BarberSalonBarbersPage>(services));

		// Фото портфолио открывается нажатием на плитку в «Профиле» кабинета и живёт
		// поверх него: возврат оставляет и кабинет, и выбранный раздел на месте, а
		// раздел перечитывает карточку на Pop.
		Routing.RegisterRoute(
			BarberPhotoPage.Route,
			new PageRouteFactory<BarberPhotoPage>(services));

		// Регистрация живёт там же, рядом с формой входа: возврат с неё оставляет вкладку
		// «Профиль» на месте, а после успеха страница закрывается сама.
		Routing.RegisterRoute(
			RegisterPage.Route,
			new PageRouteFactory<RegisterPage>(services));

		// Запрос ссылки сброса пароля стоит рядом с формой входа: возврат оставляет вкладку
		// «Профиль» на месте, а сама ссылка из письма открывается уже в браузере.
		Routing.RegisterRoute(
			ForgotPasswordPage.Route,
			new PageRouteFactory<ForgotPasswordPage>(services));
		Routing.RegisterRoute(
			SecurityPage.Route,
			new PageRouteFactory<SecurityPage>(services));

		// Задание кода открывается тумблером «Безопасности» и живёт поверх её стека: возврат
		// оставляет загруженный профиль на месте, а после успеха страница снимается с `..`,
		// чтобы набор кода нельзя было открыть назад.
		Routing.RegisterRoute(
			PinSetupPage.Route,
			new PageRouteFactory<PinSetupPage>(services));
		Routing.RegisterRoute(
			MyReviewsPage.Route,
			new PageRouteFactory<MyReviewsPage>(services));
		Routing.RegisterRoute(
			EditReviewPage.Route,
			new PageRouteFactory<EditReviewPage>(services));

		// Конфликты очереди открываются поверх стека «Профиля»: список ведёт на сравнение,
		// а сравнение возвращает на предыдущий экран. Регистрация рядом с отзывами, потому
		// что именно их правка чаще всего и создаёт конфликт.
		Routing.RegisterRoute(
			SyncRoutes.Conflicts,
			new PageRouteFactory<SyncConflictsPage>(services));
		Routing.RegisterRoute(
			SyncRoutes.Conflict,
			new PageRouteFactory<SyncConflictPage>(services));
		Routing.RegisterRoute(
			OfflineRoutes.BookingConflict,
			new PageRouteFactory<BookingConflictPage>(services));
		Routing.RegisterRoute(
			OfflineRoutes.OfflineStatus,
			new PageRouteFactory<OfflineStatusPage>(services));

		// Избранное открывается кнопкой из «Профиля» и живёт поверх его стека: возврат
		// оставляет хаб с его сессией на месте, а строка списка ведёт в карточку мастера.
		Routing.RegisterRoute(
			FavoritesPage.Route,
			new PageRouteFactory<FavoritesPage>(services));

		// Админка открывается строкой из «Профиля» и живёт поверх его стека: возврат оставляет
		// вкладку на месте. Хаб — корень раздела, разделы открываются с него и возвращаются
		// на него же, поэтому перечитанная сводка и есть обновление после действия.
		Routing.RegisterRoute(
			AdminHubPage.Route,
			new PageRouteFactory<AdminHubPage>(services));

		// Разделы открываются строками хаба и возвращаются на него же: хаб перечитывает
		// сводку при появлении, поэтому счётчик очереди обновляется сам после решения.
		Routing.RegisterRoute(
			AdminReviewsPage.Route,
			new PageRouteFactory<AdminReviewsPage>(services));
		Routing.RegisterRoute(
			AdminReviewPage.Route,
			new PageRouteFactory<AdminReviewPage>(services));
		Routing.RegisterRoute(
			AdminPhotosPage.Route,
			new PageRouteFactory<AdminPhotosPage>(services));
		Routing.RegisterRoute(
			AdminMastersPage.Route,
			new PageRouteFactory<AdminMastersPage>(services));
		Routing.RegisterRoute(
			AdminMasterPage.Route,
			new PageRouteFactory<AdminMasterPage>(services));
		Routing.RegisterRoute(
			AdminRequestsPage.Route,
			new PageRouteFactory<AdminRequestsPage>(services));
		Routing.RegisterRoute(
			AdminRequestPage.Route,
			new PageRouteFactory<AdminRequestPage>(services));
		Routing.RegisterRoute(
			AdminSupportRequestsPage.Route,
			new PageRouteFactory<AdminSupportRequestsPage>(services));
		Routing.RegisterRoute(
			AdminSupportRequestPage.Route,
			new PageRouteFactory<AdminSupportRequestPage>(services));
	}
}
