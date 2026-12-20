using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Support;

namespace BarberSearch.Mobile.Pages;

/// <summary>
/// Вкладка «Сообщения»: хаб раздела с карточкой «Поддержка».
/// </summary>
/// <remarks>
/// <para>
/// Хаб повторяет веб-структуру <c>/account/messages</c>: здесь только перечень внутренних
/// страниц, а чат, история и деталь обращения открываются поверх стека «Сообщений»
/// (чат — отдельной страницей <see cref="SupportPage"/>).
/// </para>
/// <para>
/// Состояние входа — единственное, что решает, показать гейт или карточки: за содержимым
/// раздела хаб не ходит. Подписка на singleton-сессию снимается при уходе со страницы,
/// а <see cref="TokenSession.SessionEnded"/> приходит с сетевого потока, поэтому смена
/// состояния переносится на UI-поток.
/// </para>
/// <para>
/// При каждом появлении хаб тихо просит обновить счётчик непрочитанных: возврат из чата
/// снова показывает вкладку, и бейдж должен сняться после прочтения. Запрос идёт через
/// singleton-сервис, который сам гасит ошибки сети и не бросает.
/// </para>
/// </remarks>
public partial class MessagesPage : ContentPage
{
    private readonly TokenSession _session;
    private readonly ISupportUnreadService _unread;

    /// <summary>
    /// Флаг одного перехода: двойное нажатие не открывает экран дважды.
    /// </summary>
    private bool _isNavigating;

    /// <summary>
    /// Создаёт хаб сообщений.
    /// </summary>
    /// <param name="session">Сессия, определяющая, показать гейт или список разделов.</param>
    /// <param name="unread">Счётчик непрочитанных для бейджа вкладки.</param>
    public MessagesPage(TokenSession session, ISupportUnreadService unread)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(unread);

        InitializeComponent();

        _session = session;
        _unread = unread;

        ApplySessionState();
    }

    /// <summary>
    /// Перечитывает состояние входа при появлении вкладки.
    /// </summary>
    /// <remarks>
    /// <see cref="TokenSession.EnsureLoadedAsync"/> нужен на первом запуске: до загрузки
    /// <see cref="TokenSession.IsAuthenticated"/> видит только память и показал бы гейт
    /// при живой сохранённой паре.
    /// </remarks>
    protected override async void OnAppearing()
    {
        base.OnAppearing();

        _session.SessionEnded -= OnSessionEnded;
        _session.SessionEnded += OnSessionEnded;

        try
        {
            await _session.EnsureLoadedAsync();
        }
        catch (OperationCanceledException)
        {
            return;
        }

        ApplySessionState();

        // Вкладка снова видна (в том числе после возврата из чата): перечитываем число
        // непрочитанных, а сервис сам гасит ошибки и обновляет бейдж событием.
        _ = _unread.RefreshAsync();
    }

    /// <summary>
    /// Снимает подписку на сессию, пока вкладка не видна.
    /// </summary>
    protected override void OnDisappearing()
    {
        _session.SessionEnded -= OnSessionEnded;

        base.OnDisappearing();
    }

    /// <summary>
    /// Показывает гейт без сессии и список разделов с сессией.
    /// </summary>
    private void ApplySessionState()
    {
        var isSignedIn = _session.IsAuthenticated;

        SignInGate.IsVisible = !isSignedIn;
        MessagesHub.IsVisible = isSignedIn;
    }

    /// <summary>
    /// Показывает гейт входа и прячет карточки разделов.
    /// </summary>
    private void ApplySignedOutState()
    {
        SignInGate.IsVisible = true;
        MessagesHub.IsVisible = false;
    }

    /// <summary>
    /// Возвращает гейт входа, когда сессия завершилась без участия экрана.
    /// </summary>
    /// <param name="sender">Источник события.</param>
    /// <param name="e">Аргументы события.</param>
    private void OnSessionEnded(object? sender, EventArgs e) =>
        Dispatcher.Dispatch(ApplySignedOutState);

    /// <summary>
    /// Открывает страницу «Поддержка» поверх стека «Сообщений».
    /// </summary>
    /// <remarks>
    /// Создание страницы поддержки занимает заметное время, поэтому строка сразу включает
    /// индикатор на месте шеврона: он подтверждает нажатие и закрывает переход второму тапу
    /// через <see cref="_isNavigating"/>. Пауза в один кадр нужна, чтобы индикатор успел
    /// отрисоваться до того, как Shell займёт UI созданием страницы, — <c>Task.Yield</c>
    /// этого не гарантирует. Индикатор и флаг сбрасываются в <c>finally</c>, поэтому сбой
    /// навигации или возврат на вкладку не оставляют строку со спиннером навсегда.
    /// </remarks>
    /// <param name="sender">Карточка раздела.</param>
    /// <param name="e">Аргументы события.</param>
    private async void OnSupportTapped(object? sender, TappedEventArgs e)
    {
        if (_isNavigating)
        {
            return;
        }

        _isNavigating = true;

        try
        {
            SupportChevron.IsVisible = false;
            SupportSpinner.IsRunning = true;
            SupportSpinner.IsVisible = true;

            // Пауза в один кадр: индикатор должен отрисоваться раньше, чем Shell начнёт
            // создавать страницу поддержки.
            await Task.Delay(16);

            await Shell.Current.GoToAsync(SupportPage.Route);
        }
        finally
        {
            // Сброс в finally: сбой навигации или возврат на вкладку не оставляют строку
            // со спиннером навсегда.
            SupportSpinner.IsRunning = false;
            SupportSpinner.IsVisible = false;
            SupportChevron.IsVisible = true;

            _isNavigating = false;
        }
    }

    /// <summary>
    /// Уводит на вкладку «Профиль», где стоит форма входа.
    /// </summary>
    /// <param name="sender">Кнопка «Войти».</param>
    /// <param name="e">Аргументы события.</param>
    private async void OnSignInClicked(object? sender, EventArgs e)
    {
        if (_isNavigating)
        {
            return;
        }

        _isNavigating = true;

        try
        {
            await Shell.Current.GoToAsync("//profile");
        }
        finally
        {
            _isNavigating = false;
        }
    }
}
