using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Views.Barber;

/// <summary>
/// Секция «Часы работы» салона: неделя, выходные и снятие рамки.
/// </summary>
/// <remarks>
/// <para>
/// Разметка секции одна на две страницы: правку данных салона и отдельную страницу часов.
/// Поэтому здесь только то, что одинаково на обеих, — форма недели, «Повторить» и
/// «Сбросить часы»; заголовок, описание и кнопка сохранения принадлежат родительской странице.
/// </para>
/// <para>
/// Подтверждение снятия спрашивает code-behind, а не ViewModel: <c>DisplayAlert</c> —
/// платформенный диалог, и разметка задаёт вопрос до записи, оставляя команду
/// (<see cref="SalonHoursViewModel.ClearCommand"/>) в Core, где её видит тест. Так же
/// подтверждаются открепление мастера и отмена записи.
/// </para>
/// </remarks>
public partial class SalonHoursSectionView : ContentView
{
    /// <summary>
    /// Создаёт секцию часов.
    /// </summary>
    public SalonHoursSectionView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Спрашивает подтверждение и снимает часы работы салона.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Снятие убирает ограничение со всех мастеров салона сразу, поэтому случайное касание не
    /// должно это делать молча. Сами графики мастеров не меняются: сервер только перестаёт
    /// резать слоты по рамке.
    /// </para>
    /// <para>
    /// Диалог показывается на текущей странице Shell: ContentView не является страницей и
    /// своего <c>DisplayAlert</c> не имеет. Если страницы нет (экран уже ушёл), нажатие просто
    /// ничего не делает.
    /// </para>
    /// </remarks>
    /// <param name="sender">Кнопка «Сбросить часы».</param>
    /// <param name="e">Аргументы события.</param>
    private async void OnClearHoursClicked(object? sender, EventArgs e)
    {
        var page = Shell.Current?.CurrentPage;

        if (page is null)
        {
            return;
        }

        var accepted = await page.DisplayAlertAsync(
            Loc.T("Сбросить часы?"),
            Loc.T(
                "Мастера снова смогут работать в любое время: рамка перестанет ограничивать их графики. Сами графики останутся прежними."),
            Loc.T("Сбросить"),
            Loc.T("Отмена"));

        if (!accepted || BindingContext is not SalonHoursViewModel hours)
        {
            return;
        }

        if (hours.ClearCommand.CanExecute(null))
        {
            hours.ClearCommand.Execute(null);
        }
    }
}
