using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Navigation;
using BarberSearch.Mobile.Core.Offline;
using BarberSearch.Mobile.Core.Sync;
using BarberSearch.Mobile.Core.ViewModels;
using BarberSearch.Mobile.Theming;

namespace BarberSearch.Mobile.Pages;

/// <summary>
/// Вкладка «Профиль»: форма входа без сессии и хаб аккаунта с сессией.
/// </summary>
/// <remarks>
/// <para>
/// Страница создаётся заново вместе с Shell (смена языка пересобирает интерфейс), поэтому
/// подписка на singleton-сессию снимается при уходе со страницы. Обработку события держим
/// здесь, а не во ViewModel: <see cref="TokenSession.SessionEnded"/> приходит с сетевого
/// потока, а Core не знает про диспетчер MAUI — переключение на UI-поток и есть работа
/// страницы.
/// </para>
/// <para>
/// Разделы кабинета открываются обычными страницами Shell поверх стека «Профиля»: возврат
/// сохраняет вкладку и её состояние, а маршруты регистрируются в <c>AppShell</c>.
/// </para>
/// </remarks>
public partial class ProfilePage : ContentPage
{
    private readonly ProfileViewModel _viewModel;
    private readonly TokenSession _session;
    private readonly IOutboxEvents? _outboxEvents;
    private readonly ISyncEvents? _syncEvents;

    /// <summary>
    /// Область «страница видна»: из неё растёт автоповтор, пока вкладка на виду.
    /// </summary>
    private IDisposable? _visibility;

    /// <summary>
    /// Флаг одного перехода на страницу задания кода: двойной тап не открывает вторую.
    /// </summary>
    private bool _isOpeningPinSetup;

    /// <summary>
    /// Флаг открытого подтверждения выхода: второй тап не показывает ни второй диалог о
    /// неотправленном, ни второй диалог быстрого входа, пока первый ещё на экране.
    /// </summary>
    private bool _isConfirmingLogout;

    /// <summary>
    /// Создаёт экран и подписывается на завершение сессии и переходы в разделы.
    /// </summary>
    /// <param name="viewModel">Состояние экрана.</param>
    /// <param name="session">Сессия, чьё завершение возвращает форму входа.</param>
    /// <param name="themes">Сервис темы для переключателя «Системная / Светлая / Тёмная».</param>
    /// <param name="outboxEvents">
    /// События очереди: по ним строка конфликтов хаба пересчитывается без ручного обновления.
    /// Необязателен, чтобы прежние вызовы без подписки не менялись.
    /// </param>
    /// <param name="syncEvents">
    /// События канонического слоя: по профилю хаб тихо перечитывает свои данные. Стоит
    /// последним необязательным параметром, чтобы прежние вызовы не менялись.
    /// </param>
    public ProfilePage(
        ProfileViewModel viewModel,
        TokenSession session,
        ThemeService themes,
        IOutboxEvents? outboxEvents = null,
        ISyncEvents? syncEvents = null)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(themes);

        InitializeComponent();

        _viewModel = viewModel;
        _session = session;
        _outboxEvents = outboxEvents;
        _syncEvents = syncEvents;

        ThemeSwitch.Initialize(themes);

        BindingContext = viewModel;

        _viewModel.EditProfileRequested += OnEditProfileRequested;
        _viewModel.ReviewsRequested += OnReviewsRequested;
        _viewModel.FavoritesRequested += OnFavoritesRequested;
        _viewModel.SecurityRequested += OnSecurityRequested;
        _viewModel.PinSetupRequested += OnPinSetupRequested;
        _viewModel.RegisterRequested += OnRegisterRequested;
        _viewModel.ForgotPasswordRequested += OnForgotPasswordRequested;
        _viewModel.BarberRequestRequested += OnBarberRequestRequested;
        _viewModel.AdminRequested += OnAdminRequested;
        _viewModel.BarberCabinetRequested += OnBarberCabinetRequested;
        _viewModel.ConflictsRequested += OnConflictsRequested;
        _viewModel.OfflineStatusRequested += OnOfflineStatusRequested;
    }

    /// <summary>
    /// Проверяет сессию и тихо обновляет профиль при каждом появлении вкладки.
    /// </summary>
    /// <remarks>
    /// Именно при появлении, а не в конструкторе: после выхода или сбоя сети повторный
    /// переход на вкладку — это и есть «попробовать ещё раз», отдельной кнопки не нужно.
    /// Область видимости создаётся до первой загрузки: сбой, пришедший из неё, уже может
    /// запустить автоповтор. <c>InitializeAsync</c> сам гасит отмену и ошибки, поэтому
    /// <c>async void</c> здесь безопасен и является единственной допустимой формой
    /// переопределения.
    /// </remarks>
    protected override async void OnAppearing()
    {
        base.OnAppearing();

        _session.SessionEnded -= OnSessionEnded;
        _session.SessionEnded += OnSessionEnded;

        _outboxEvents?.Changed -= OnOutboxChanged;
        _outboxEvents?.Changed += OnOutboxChanged;

        _syncEvents?.Changed -= OnSyncChanged;
        _syncEvents?.Changed += OnSyncChanged;

        _visibility?.Dispose();
        _visibility = PageVisibility.Watch(
            this,
            OnPageShown,
            _viewModel.StopAutoRetry);

        await _viewModel.InitializeAsync();
    }

    /// <summary>
    /// Снимает подписку на singleton-сессию и останавливает автоповтор, пока страница не на экране.
    /// </summary>
    /// <remarks>
    /// <see cref="IDisposable.Dispose"/> сам сообщает «скрыта» и снимает подписку на окно,
    /// поэтому отдельного вызова <c>StopAutoRetry</c> здесь нет.
    /// </remarks>
    protected override void OnDisappearing()
    {
        _visibility?.Dispose();
        _visibility = null;

        _session.SessionEnded -= OnSessionEnded;

        _outboxEvents?.Changed -= OnOutboxChanged;
        _syncEvents?.Changed -= OnSyncChanged;

        base.OnDisappearing();
    }

    /// <summary>
    /// Возвращает экран к форме входа, когда сессия завершилась без участия этого экрана.
    /// </summary>
    /// <remarks>
    /// Признак «это не собственный выход» снимается здесь же, до перехода на UI-поток: событие
    /// приходит во время очистки пары, а к моменту выполнения отложенного действия флаг
    /// <c>IsSigningOut</c> уже сброшен — на телефоне это дало бы «Сессия истекла» после «Выйти».
    /// </remarks>
    private void OnSessionEnded(object? sender, EventArgs e)
    {
        var isExpired = !_viewModel.IsSigningOut;

        Dispatcher.Dispatch(() => _viewModel.ApplySessionEndedState(isExpired));
    }

    /// <summary>
    /// Сообщает, что страница видна, и пересчитывает строку конфликтов.
    /// </summary>
    /// <remarks>
    /// Возврат из фона не вызывает <see cref="OnAppearing"/>, поэтому счётчик обновляется
    /// здесь же, на UI-потоке. Чтение очереди локальное, ошибок наружу не бросает.
    /// </remarks>
    private void OnPageShown()
    {
        _viewModel.StartAutoRetry();
        _viewModel.RefreshLocalDataState();
        _ = _viewModel.RefreshConflictCountAsync();
    }

    /// <summary>
    /// Передаёт событие очереди ViewModel в UI-потоке.
    /// </summary>
    /// <remarks>
    /// Событие приходит с того потока, где изменилась очередь (часто фонового); счётчик
    /// строки хаба должен меняться в UI-потоке. Задача не ожидается: ViewModel сама
    /// проглатывает сбой чтения, а страница не должна блокироваться.
    /// </remarks>
    private void OnOutboxChanged(object? sender, OutboxChangedEventArgs e) =>
        Dispatcher.Dispatch(() => _ = _viewModel.OnOutboxChangedAsync(e));

    /// <summary>
    /// Передаёт delta-событие ViewModel в UI-потоке.
    /// </summary>
    /// <param name="sender">Источник событий.</param>
    /// <param name="e">Какой ресурс изменился.</param>
    private void OnSyncChanged(object? sender, SyncAppliedEventArgs e) =>
        Dispatcher.Dispatch(() => _ = _viewModel.OnSyncAppliedAsync(e.Resource));

    /// <summary>
    /// Открывает список конфликтов outbox.
    /// </summary>
    /// <remarks>
    /// Список живёт поверх стека «Профиля», как «Личные данные»: возврат оставляет хаб на
    /// месте. Цикл автоповтора останавливается до перехода — push-навигация Shell может не
    /// вызвать <see cref="OnDisappearing"/>.
    /// </remarks>
    private async void OnConflictsRequested(object? sender, EventArgs e)
    {
        _viewModel.StopAutoRetry();

        await Shell.Current.GoToAsync(SyncRoutes.Conflicts);
    }

    /// <summary>
    /// Открывает экран состояния локальных данных и офлайн-режима.
    /// </summary>
    /// <remarks>
    /// Экран живёт поверх стека «Профиля», как список конфликтов: возврат оставляет хаб на
    /// месте. Цикл автоповтора останавливается до перехода — push-навигация Shell может не
    /// вызвать <see cref="OnDisappearing"/>.
    /// </remarks>
    private async void OnOfflineStatusRequested(object? sender, EventArgs e)
    {
        _viewModel.StopAutoRetry();

        await Shell.Current.GoToAsync(OfflineRoutes.OfflineStatus);
    }

    /// <summary>
    /// Открывает экран личных данных.
    /// </summary>
    /// <remarks>
    /// Цикл автоповтора останавливается до перехода: push-навигация Shell может не вызвать
    /// <see cref="OnDisappearing"/>, и тогда повтор продолжал бы ходить в сеть под уже
    /// открытым дочерним экраном — без человека, который его видит.
    /// </remarks>
    private async void OnEditProfileRequested(object? sender, EventArgs e)
    {
        _viewModel.StopAutoRetry();

        await Shell.Current.GoToAsync(AccountProfilePage.Route);
    }

    /// <summary>
    /// Открывает список своих отзывов.
    /// </summary>
    private async void OnReviewsRequested(object? sender, EventArgs e)
    {
        // Та же причина, что и у «Личных данных»: push может не вызвать OnDisappearing.
        _viewModel.StopAutoRetry();

        await Shell.Current.GoToAsync(MyReviewsPage.Route);
    }

    /// <summary>
    /// Открывает экран безопасности.
    /// </summary>
    private async void OnSecurityRequested(object? sender, EventArgs e)
    {
        // Та же причина, что и у «Личных данных»: push может не вызвать OnDisappearing.
        _viewModel.StopAutoRetry();

        await Shell.Current.GoToAsync(SecurityPage.Route);
    }

    /// <summary>
    /// Открывает страницу задания кода из предложения восстановить быстрый вход.
    /// </summary>
    /// <remarks>
    /// Владелец — этот же экземпляр «Профиля»: страница сохраняет код через него, поэтому
    /// возврат сразу гасит предложение и не ждёт повторного чтения. Один переход за раз:
    /// событие могло прийти от двойного нажатия.
    /// </remarks>
    private async void OnPinSetupRequested(object? sender, EventArgs e)
    {
        if (_isOpeningPinSetup)
        {
            return;
        }

        _isOpeningPinSetup = true;

        try
        {
            _viewModel.StopAutoRetry();

            await Shell.Current.GoToAsync(
                PinSetupPage.Route,
                new Dictionary<string, object> { ["owner"] = _viewModel });
        }
        finally
        {
            _isOpeningPinSetup = false;
        }
    }

    /// <summary>
    /// Выходит из аккаунта, предупредив о неотправленных изменениях и отключении быстрого входа.
    /// </summary>
    /// <remarks>
    /// Диалог спрашивает страница, а не ViewModel: <c>DisplayAlertAsync</c> — платформенный
    /// вызов, а Core про MAUI не знает. Перед выходом число неотправленных операций
    /// перечитывается заново: предупреждение нужно, только когда очередь действительно
    /// непустая. «Отмена» оставляет и сессию, и очередь; «Выйти» идёт дальше, к следующему
    /// диалогу (быстрый вход), а очистку очереди выполняет уже команда выхода. Предупреждение
    /// о быстром входе показывается только когда привязка жива: без неё выход ничего не теряет.
    /// </remarks>
    private async void OnLogoutTapped(object? sender, TappedEventArgs e)
    {
        if (_viewModel.IsSigningOut || _isConfirmingLogout)
        {
            return;
        }

        _isConfirmingLogout = true;

        try
        {
            // Счётчик читается до первого диалога: выход мог пройти пока экран был скрыт,
            // а очередь успела появиться или опустеть.
            await _viewModel.RefreshUnsentAsync();

            if (_viewModel.HasUnsentChanges)
            {
                var accepted = await DisplayAlertAsync(
                    Loc.T("Выйти из аккаунта?"),
                    Loc.T(
                        "Есть неотправленные изменения ({0}). Если выйти из аккаунта, они будут потеряны.",
                        _viewModel.UnsentCount),
                    Loc.T("Выйти"),
                    Loc.T("Отмена"));

                if (!accepted)
                {
                    return;
                }
            }

            if (_viewModel.HasQuickSignInBinding)
            {
                var accepted = await DisplayAlertAsync(
                    Loc.T("Выйти из аккаунта?"),
                    Loc.T(
                        "Быстрый вход по биометрии или коду будет отключён. После входа его нужно будет включить снова."),
                    Loc.T("Выйти"),
                    Loc.T("Отмена"));

                if (!accepted)
                {
                    return;
                }
            }
        }
        finally
        {
            _isConfirmingLogout = false;
        }

        await _viewModel.LogoutCommand.ExecuteAsync(null);
    }

    /// <summary>
    /// Открывает список избранных мастеров.
    /// </summary>
    /// <remarks>
    /// Экран живёт поверх стека «Профиля», как «Мои отзывы»: возврат оставляет вкладку и
    /// загруженный профиль на месте. Цикл хаба останавливается до перехода — push-навигация
    /// Shell может не вызвать <see cref="OnDisappearing"/>.
    /// </remarks>
    private async void OnFavoritesRequested(object? sender, EventArgs e)
    {
        _viewModel.StopAutoRetry();

        await Shell.Current.GoToAsync(FavoritesPage.Route);
    }

    /// <summary>
    /// Открывает экран регистрации: он живёт поверх стека «Профиля».
    /// </summary>
    private async void OnRegisterRequested(object? sender, EventArgs e)
    {
        // Та же причина, что и у «Личных данных»: push может не вызвать OnDisappearing.
        _viewModel.StopAutoRetry();

        await Shell.Current.GoToAsync(RegisterPage.Route);
    }

    /// <summary>
    /// Открывает запрос ссылки для сброса забытого пароля.
    /// </summary>
    /// <remarks>
    /// Экран живёт поверх стека «Профиля»: возврат с него оставляет форму входа вместе с
    /// введённым адресом, а ссылка из письма открывается уже в браузере.
    /// </remarks>
    private async void OnForgotPasswordRequested(object? sender, EventArgs e)
    {
        // Та же причина, что и у «Личных данных»: push может не вызвать OnDisappearing.
        _viewModel.StopAutoRetry();

        await Shell.Current.GoToAsync(ForgotPasswordPage.Route);
    }

    /// <summary>
    /// Открывает экран заявки на роль мастера.
    /// </summary>
    /// <remarks>
    /// Перед переходом останавливаются оба цикла хаба — профиля и заявки: push-навигация Shell
    /// может не вызвать <see cref="OnDisappearing"/>, и тогда тихие чтения продолжали бы ходить
    /// в сеть под открытой страницей заявки.
    /// </remarks>
    private async void OnBarberRequestRequested(object? sender, EventArgs e)
    {
        _viewModel.StopAutoRetry();

        await Shell.Current.GoToAsync(BarberRequestPage.Route);
    }

    /// <summary>
    /// Открывает хаб администрирования.
    /// </summary>
    /// <remarks>
    /// Хаб — не вкладка, а страница поверх стека «Профиля»: администрирование нужно редко,
    /// и пятая вкладка занимала бы место у всех остальных ролей. Возврат оставляет вкладку
    /// с её сессией и профилем на месте. Создание страницы хаба занимает заметное время,
    /// поэтому строка сразу включает индикатор: <see cref="ProfileViewModel.IsAdminOpening"/>
    /// подтверждает нажатие и закрывает переход второму тапу. Пауза в один кадр нужна, чтобы
    /// индикатор успел отрисоваться до того, как Shell займёт UI созданием страницы, —
    /// <c>Task.Yield</c> этого не гарантирует. Флаг сбрасывается в <c>finally</c>, поэтому
    /// сбой навигации или возврат на вкладку не оставляют строку со спиннером навсегда.
    /// </remarks>
    private async void OnAdminRequested(object? sender, EventArgs e)
    {
        if (_viewModel.IsAdminOpening)
        {
            return;
        }

        _viewModel.IsAdminOpening = true;

        try
        {
            // Та же причина, что и у «Личных данных»: push может не вызвать OnDisappearing.
            _viewModel.StopAutoRetry();

            await Task.Delay(16);

            await Shell.Current.GoToAsync(AdminHubPage.Route);
        }
        finally
        {
            // Сброс в finally: сбой навигации или возврат на вкладку не оставляют строку
            // со спиннером навсегда.
            _viewModel.IsAdminOpening = false;
        }
    }

    /// <summary>
    /// Открывает кабинет мастера.
    /// </summary>
    /// <remarks>
    /// Кабинет — не вкладка, а страница поверх стека «Профиля»: роль мастера редкая. Оба
    /// цикла хаба останавливаются до перехода — push-навигация Shell может не вызвать
    /// <see cref="OnDisappearing"/>, и тихие чтения продолжили бы ходить в сеть под кабинетом.
    /// Создание страницы кабинета занимает заметное время, поэтому строка сразу включает
    /// индикатор: <see cref="ProfileViewModel.IsCabinetOpening"/> подтверждает нажатие и
    /// закрывает переход второму тапу. Пауза в один кадр нужна, чтобы индикатор успел
    /// отрисоваться до того, как Shell займёт UI созданием страницы, — <c>Task.Yield</c>
    /// этого не гарантирует.
    /// </remarks>
    private async void OnBarberCabinetRequested(object? sender, EventArgs e)
    {
        if (_viewModel.IsCabinetOpening)
        {
            return;
        }

        _viewModel.IsCabinetOpening = true;

        try
        {
            _viewModel.StopAutoRetry();

            await Task.Delay(16);

            await Shell.Current.GoToAsync(BarberCabinetRoutes.Cabinet);
        }
        finally
        {
            // Сброс в finally: сбой навигации или возврат на вкладку не оставляют строку
            // со спиннером навсегда.
            _viewModel.IsCabinetOpening = false;
        }
    }

    /// <summary>
    /// Передаёт переключатель «Присылать напоминания» команде ViewModel.
    /// </summary>
    /// <remarks>
    /// Привязка <c>IsToggled</c> односторонняя: значение приходит от ViewModel, а команда
    /// вызывается только тогда, когда положение изменил человек. Событие, поднятое самой
    /// привязкой, отличается тем, что новое положение уже совпадает с состоянием ViewModel, —
    /// его и пропускаем, иначе первое появление вкладки регистрировало бы устройство дважды.
    /// </remarks>
    private async void OnNotificationsToggled(object? sender, ToggledEventArgs e)
    {
        if (_viewModel.NotificationsEnabled == e.Value)
        {
            return;
        }

        await _viewModel.ToggleNotificationsCommand.ExecuteAsync(e.Value);
    }
}
