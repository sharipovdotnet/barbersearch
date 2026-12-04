using BarberSearch.Mobile.Core.Auth.QuickSignIn;
using BarberSearch.Mobile.Core.Formatting;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BarberSearch.Mobile.Core.ViewModels;

/// <summary>
/// Владелец привязки, которому страница задания кода отдаёт готовый код.
/// </summary>
/// <remarks>
/// Страница получает экземпляр экрана, который её открыл, объектом маршрута: включение и смена
/// кода должны обновить тот же <c>Switch</c> и ту же строку состояния, а не второй, одноразовый
/// экземпляр. Это «Безопасность» для тумблера карточки и «Профиль» для предложения восстановить
/// быстрый вход после выхода. Интерфейс отделяет страницу от остальных зависимостей и позволяет
/// проверить её xunit без профиля, сессии и клиентов API.
/// </remarks>
public interface IPinSetupOwner
{
    /// <summary>
    /// Включает код или меняет его на уже существующей привязке.
    /// </summary>
    /// <param name="pin">Код из четырёх цифр.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Итог для строки ошибки и возврата <c>Switch</c>.</returns>
    Task<PinEnableResult> SetPinAsync(string pin, CancellationToken cancellationToken = default);
}

/// <summary>
/// Экран задания кода: первый набор, повтор и сохранение на сервере.
/// </summary>
/// <remarks>
/// <para>
/// Два шага вместо одного поля: код короткий, и опечатку в нём не видно, поэтому второй набор
/// и есть проверка «вы запомнили то, что ввели». Несовпадение возвращает к первому шагу без
/// запроса на сервер; совпадение уходит в <see cref="IPinSetupOwner.SetPinAsync"/> и после
/// успеха закрывает страницу.
/// </para>
/// <para>
/// Цифры не пишутся в лог, не показываются открыто и не копируются: на экране только четыре
/// точки, а строка кода живёт в памяти до сохранения. Скриншот экрана не блокируется — это
/// известное ограничение (подглядывание), записанное в <c>AGENT.md</c> §5.
/// </para>
/// </remarks>
public sealed partial class PinSetupViewModel : ObservableObject
{
    private readonly PinKeypad _keypad;

    private IPinSetupOwner? _owner;
    private string? _firstPin;
    private bool _isCompleted;

    /// <summary>
    /// Создаёт экран задания кода.
    /// </summary>
    /// <remarks>
    /// Владелец приходит объектом маршрута, а не из конструктора: страница получает тот же
    /// экземпляр «Безопасности», который её открыл, и не создаёт второй.
    /// </remarks>
    public PinSetupViewModel()
    {
        _keypad = new PinKeypad(CompletePinAsync);
        _keypad.InputStarted += OnInputStarted;
    }

    /// <summary>
    /// Код набран второй раз и сохранён: страница закрывается.
    /// </summary>
    public event EventHandler? Completed;

    /// <summary>
    /// Заголовок страницы.
    /// </summary>
    public static string Title => PinSignInText.Title;

    /// <summary>
    /// Объяснение под заголовком: где хранится код и что будет после трёх неудач.
    /// </summary>
    public static string Explanation => PinSignInText.SetupDescription;

    /// <summary>
    /// Подпись точек для чтения с экрана.
    /// </summary>
    public static string CodeHint => PinSignInText.CodeHint;

    /// <summary>
    /// Цифровая клавиатура и четыре точки.
    /// </summary>
    public PinKeypad Keypad => _keypad;

    /// <summary>
    /// Первый шаг: человек придумывает код.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StepText))]
    private bool _isFirstStep = true;

    /// <summary>
    /// Идёт сохранение: клавиатура и «Отмена» неактивны, подпись — «Сохраняем…».
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    [NotifyPropertyChangedFor(nameof(IsCancelEnabled))]
    private bool _isSaving;

    /// <summary>
    /// Строка ошибки: несовпадение кодов или отказ сервера.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string? _errorText;

    /// <summary>
    /// Подпись шага: «Придумайте код из 4 цифр» или «Повторите код».
    /// </summary>
    public string StepText => IsFirstStep ? PinSignInText.ChooseCode : PinSignInText.RepeatCode;

    /// <summary>
    /// Строка под клавиатурой: сохранение или ошибка.
    /// </summary>
    public string? StatusText => IsSaving ? PinSignInText.Saving : ErrorText;

    /// <summary>
    /// Есть что показать под клавиатурой.
    /// </summary>
    public bool HasStatus => !string.IsNullOrEmpty(StatusText);

    /// <summary>
    /// «Отмена» нажимается: пока идёт сохранение, страница не закрывается.
    /// </summary>
    public bool IsCancelEnabled => !IsSaving;

    /// <summary>
    /// Принимает владельца привязки из параметров маршрута.
    /// </summary>
    /// <param name="owner">Экземпляр экрана, открывшего страницу и сохраняющего код.</param>
    public void Initialize(IPinSetupOwner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        _owner = owner;
    }

    /// <summary>
    /// Первый набор запоминается, второй сравнивается и сохраняется.
    /// </summary>
    /// <param name="pin">Четыре набранные цифры.</param>
    private async Task CompletePinAsync(string pin)
    {
        if (_owner is null || _isCompleted || IsSaving)
        {
            _keypad.Clear();
            _keypad.IsKeypadEnabled = true;

            return;
        }

        if (IsFirstStep)
        {
            _firstPin = pin;
            IsFirstStep = false;
            ErrorText = null;
            _keypad.Clear();
            _keypad.IsKeypadEnabled = true;

            return;
        }

        if (!string.Equals(pin, _firstPin, StringComparison.Ordinal))
        {
            // Несовпадение — это не запрос, а повтор: назад к первому шагу, точки очищены,
            // сервер ничего не видел.
            _firstPin = null;
            IsFirstStep = true;
            ErrorText = PinSignInText.Mismatch;
            _keypad.Clear();
            _keypad.IsKeypadEnabled = true;

            return;
        }

        IsSaving = true;
        ErrorText = null;

        try
        {
            var result = await _owner.SetPinAsync(pin, CancellationToken.None);

            if (result is PinEnableResult.Success)
            {
                _isCompleted = true;
                _keypad.Clear();
                Completed?.Invoke(this, EventArgs.Empty);

                return;
            }

            ErrorText = result switch
            {
                PinEnableResult.TooMany => PinSignInText.TooMany,
                PinEnableResult.Network => PinSignInText.Network,
                _ => PinSignInText.EnableFailed,
            };

            // Оба набора остаются в силе: человек может повторить тот же повторный код,
            // и это не новый первый шаг.
            _keypad.Clear();
            _keypad.IsKeypadEnabled = true;
        }
        catch (OperationCanceledException)
        {
            ErrorText = PinSignInText.Network;
            _keypad.Clear();
            _keypad.IsKeypadEnabled = true;
        }
        catch (Exception)
        {
            // Сбой сервиса не должен ронять страницу: человек видит строку и может повторить.
            ErrorText = PinSignInText.EnableFailed;
            _keypad.Clear();
            _keypad.IsKeypadEnabled = true;
        }
        finally
        {
            IsSaving = false;
        }
    }

    /// <summary>
    /// Новый набор начинается — строка прошлой ошибки гаснет.
    /// </summary>
    private void OnInputStarted(object? sender, EventArgs e)
    {
        if (ErrorText is not null)
        {
            ErrorText = null;
        }
    }
}
