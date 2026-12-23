using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Navigation;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Pages;

/// <summary>
/// Экран состояния локальных данных и офлайн-режима.
/// </summary>
/// <remarks>
/// <para>
/// Страница живёт поверх стека «Профиля»: возврат оставляет хаб на месте. Она только показывает
/// агрегаты из <see cref="OfflineStatusViewModel"/> и выводит подтверждение перед отложенным
/// сбросом. Сам сброс — флаг в Core, поэтому <c>DisplayAlertAsync</c> и переход на UI-поток
/// остаются здесь, а не во ViewModel'и.
/// </para>
/// <para>
/// Никаких прямых обращений к сессии, очереди или файлам страница не делает: все данные уже
/// обезличены ViewModel'ью, а после сброса вход сохраняется.
/// </para>
/// </remarks>
public partial class OfflineStatusPage : ContentPage
{
    /// <summary>
    /// Маршрут экрана в Shell.
    /// </summary>
    public const string Route = OfflineRoutes.OfflineStatus;

    private readonly OfflineStatusViewModel _viewModel;

    /// <summary>
    /// Флаг открытого подтверждения сброса: второй тап не показывает второй диалог, пока
    /// первый ещё на экране.
    /// </summary>
    private bool _isConfirmingReset;

    /// <summary>
    /// Создаёт экран состояния локальных данных.
    /// </summary>
    /// <param name="viewModel">Состояние экрана.</param>
    public OfflineStatusPage(OfflineStatusViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        InitializeComponent();

        _viewModel = viewModel;

        BindingContext = viewModel;
    }

    /// <summary>
    /// Перечитывает состояние при каждом появлении экрана.
    /// </summary>
    /// <remarks>
    /// Состояние могло измениться после инициализации в фоне или после сброса; чтение локальное
    /// и не обращается к сети. <c>InitializeAsync</c> сам проглатывает сбои хранилищ, поэтому
    /// <c>async void</c> здесь безопасен.
    /// </remarks>
    protected override async void OnAppearing()
    {
        base.OnAppearing();

        await _viewModel.InitializeAsync();
    }

    /// <summary>
    /// Подтверждает и запрашивает отложенный сброс локальных данных.
    /// </summary>
    /// <remarks>
    /// Диалог — платформенный вызов, поэтому он на странице. Предупреждение дословно говорит,
    /// что неотправленные изменения будут потеряны; «Отмена» не ставит флаг. После запроса
    /// показывается сообщение о следующем запуске, а вход в аккаунт не прерывается.
    /// </remarks>
    private async void OnResetClicked(object? sender, EventArgs e)
    {
        if (_isConfirmingReset || _viewModel.IsResetPending || !_viewModel.ShowResetAction)
        {
            return;
        }

        _isConfirmingReset = true;

        try
        {
            var accepted = await DisplayAlertAsync(
                Loc.T("Сбросить локальные данные"),
                _viewModel.ResetConfirmationText,
                Loc.T("Сбросить"),
                Loc.T("Отмена"));

            if (!accepted)
            {
                return;
            }

            await _viewModel.ResetLocalDataCommand.ExecuteAsync(null);

            if (_viewModel.IsResetPending)
            {
                await DisplayAlertAsync(
                    Loc.T("Сбросить локальные данные"),
                    _viewModel.ResetNoticeText,
                    Loc.T("Понятно"));
            }
        }
        finally
        {
            _isConfirmingReset = false;
        }
    }
}
