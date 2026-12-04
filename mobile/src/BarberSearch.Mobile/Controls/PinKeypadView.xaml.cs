using BarberSearch.Mobile.Core.Formatting;

namespace BarberSearch.Mobile.Controls;

/// <summary>
/// Четыре точки и цифровая клавиатура ввода 4-значного кода.
/// </summary>
/// <remarks>
/// <para>
/// Один вид на карточку «Профиля» и страницу задания кода: состояние ввода живёт в
/// <c>Core.ViewModels.PinKeypad</c>, а элемент управления только рисует точки и кнопки, поэтому
/// ViewModel остаётся без MAUI и проверяется xunit.
/// </para>
/// <para>
/// Подписи для экранного диктора ставятся здесь, а не в разметке: <c>PinSignInText.Digit</c> —
/// функция с числом, а разметка берёт только готовые строки. Смена языка пересобирает Shell,
/// поэтому contrôle создаётся заново и подписи рождаются на новом языке.
/// </para>
/// </remarks>
public partial class PinKeypadView : ContentView
{
    /// <summary>
    /// Создаёт клавиатуру и подписывает кнопки для экранного диктора.
    /// </summary>
    public PinKeypadView()
    {
        InitializeComponent();

        SetDigitDescription(Digit0, 0);
        SetDigitDescription(Digit1, 1);
        SetDigitDescription(Digit2, 2);
        SetDigitDescription(Digit3, 3);
        SetDigitDescription(Digit4, 4);
        SetDigitDescription(Digit5, 5);
        SetDigitDescription(Digit6, 6);
        SetDigitDescription(Digit7, 7);
        SetDigitDescription(Digit8, 8);
        SetDigitDescription(Digit9, 9);

        SemanticProperties.SetDescription(DeleteKey, PinSignInText.Delete);
    }

    /// <summary>
    /// Подписывает цифровую кнопку: «Цифра 7».
    /// </summary>
    /// <param name="button">Кнопка клавиатуры.</param>
    /// <param name="digit">Цифра от 0 до 9.</param>
    private static void SetDigitDescription(Button button, int digit) =>
        SemanticProperties.SetDescription(button, PinSignInText.Digit(digit));
}
