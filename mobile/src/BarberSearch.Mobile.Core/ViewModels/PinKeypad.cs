using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels;

/// <summary>
/// Цифровая клавиатура ввода 4-значного кода: четыре точки и кнопки 1..9, 0 и «стереть».
/// </summary>
/// <remarks>
/// <para>
/// Одна реализация на карточку «Профиля» и страницу задания кода: обе показывают одни и те же
/// четыре точки и одну и ту же сетку кнопок, и разойтись в поведении они не должны. Экран
/// (XAML) только рисует <c>HasDigit1..4</c> и привязывает команды, а весь ввод живёт здесь,
/// поэтому проверяется xunit без MAUI.
/// </para>
/// <para>
/// Ввод — не <c>Entry</c>: системная клавиатура даёт автозаполнение, подсказки и буфер обмена, а
/// код набирается четырьмя нажатиями по нашим кнопкам. Четвёртая цифра сама зовёт владельца
/// через <c>completed</c>; пока владелец не вернёт управление, клавиатура неактивна
/// (<see cref="IsKeypadEnabled"/>), поэтому пятое нажатие и повторный набор невозможны.
/// </para>
/// </remarks>
public sealed partial class PinKeypad : ObservableObject
{
    /// <summary>
    /// Длина кода: ровно четыре цифры, как в контракте сервера.
    /// </summary>
    public const int PinLength = 4;

    private readonly Func<string, Task> _completed;
    private readonly StringBuilder _digits = new();

    /// <summary>
    /// Создаёт клавиатуру, которая отдаёт набранный код владельцу по четвёртой цифре.
    /// </summary>
    /// <param name="completed">
    /// Что сделать с готовым кодом. Владелец сам решает, очистить ли точки и включить ли
    /// клавиатуру снова: успех одной попытки и её неудача оставляют экран в разных состояниях.
    /// </param>
    public PinKeypad(Func<string, Task> completed)
    {
        ArgumentNullException.ThrowIfNull(completed);

        _completed = completed;
    }

    /// <summary>
    /// Клавиатура принимает нажатия.
    /// </summary>
    /// <remarks>
    /// Выключается на время проверки кода и сохранения нового: повторное нажатие ничего не
    /// запускает, а кнопки гаснут.
    /// </remarks>
    [ObservableProperty]
    private bool _isKeypadEnabled = true;

    /// <summary>
    /// Первая точка заполнена.
    /// </summary>
    public bool HasDigit1 => _digits.Length >= 1;

    /// <summary>
    /// Вторая точка заполнена.
    /// </summary>
    public bool HasDigit2 => _digits.Length >= 2;

    /// <summary>
    /// Третья точка заполнена.
    /// </summary>
    public bool HasDigit3 => _digits.Length >= 3;

    /// <summary>
    /// Четвёртая точка заполнена.
    /// </summary>
    public bool HasDigit4 => _digits.Length >= 4;

    /// <summary>
    /// Человек начал новый код: владелец убирает строку прошлой ошибки.
    /// </summary>
    /// <remarks>
    /// Событие, а не свойство: владельцу важен момент «точек было ноль, стала одна», а не
    /// каждое нажатие. Строка «Неверный код.» не должна висеть над новым набором.
    /// </remarks>
    public event EventHandler? InputStarted;

    /// <summary>
    /// Сколько цифр уже набрано.
    /// </summary>
    public int Length => _digits.Length;

    /// <summary>
    /// Очищает набранные цифры и опустошает все четыре точки.
    /// </summary>
    public void Clear()
    {
        if (_digits.Length == 0)
        {
            return;
        }

        _digits.Clear();
        NotifyDigitsChanged();
    }

    /// <summary>
    /// Добавляет цифру; четвёртая запускает проверку через владельца.
    /// </summary>
    /// <param name="digit">Одна ASCII-цифра.</param>
    [RelayCommand]
    private async Task DigitAsync(string digit)
    {
        if (!IsKeypadEnabled || _digits.Length >= PinLength)
        {
            return;
        }

        if (digit is not { Length: 1 } || !char.IsAsciiDigit(digit[0]))
        {
            return;
        }

        _digits.Append(digit[0]);
        NotifyDigitsChanged();

        if (_digits.Length == 1)
        {
            InputStarted?.Invoke(this, EventArgs.Empty);
        }

        if (_digits.Length < PinLength)
        {
            return;
        }

        // Клавиатура выключается до ожидания: пока идёт проверка, нажатия не принимаются.
        IsKeypadEnabled = false;

        await _completed(_digits.ToString());
    }

    /// <summary>
    /// Убирает последнюю цифру.
    /// </summary>
    [RelayCommand]
    private void Delete()
    {
        if (!IsKeypadEnabled || _digits.Length == 0)
        {
            return;
        }

        _digits.Length--;
        NotifyDigitsChanged();
    }

    /// <summary>
    /// Поднимает уведомления по всем четырём точкам.
    /// </summary>
    /// <remarks>
    /// Привязки точечные (<c>HasDigit1..4</c>), а не «всё состояние разом»: экран перерисовывает
    /// ровно ту точку, которая изменилась, и не зависит от строки точек.
    /// </remarks>
    private void NotifyDigitsChanged()
    {
        OnPropertyChanged(nameof(HasDigit1));
        OnPropertyChanged(nameof(HasDigit2));
        OnPropertyChanged(nameof(HasDigit3));
        OnPropertyChanged(nameof(HasDigit4));
        OnPropertyChanged(nameof(Length));
    }
}
