using BarberSearch.Mobile.Core.Auth.QuickSignIn;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки страницы задания кода: два набора, несовпадение без запроса, сохранение через
/// <see cref="IPinSetupOwner"/> и повторное нажатие во время сохранения.
/// </summary>
/// <remarks>
/// <para>
/// Владелец привязки подменён: страница получает экземпляр «Безопасности» объектом маршрута,
/// и тесту нужен только счётчик вызовов, код и заданный итог. Настоящий
/// <see cref="BarberSearch.Mobile.Core.Auth.QuickSignIn.PinSignInService"/> проверяется в
/// <c>PinSignInServiceTests</c>, а здесь — поведение экрана.
/// </para>
/// <para>
/// «Отмена» и системный «назад» живут в странице (Shell <c>..</c>) и ничего не зовут у
/// ViewModel; поэтому тест «Отмены» доказывает, что неполный набор не дошёл до сервиса и не
/// поднял <c>Completed</c>, — ровно то, что во ViewModel вообще может произойти.
/// </para>
/// </remarks>
public sealed class PinSetupViewModelTests
{
    private const string Pin = "1234";

    [Fact]
    public async Task Keypad_FirstFourDigits_MovesToSecondStep()
    {
        var owner = new FakeOwner();
        var viewModel = Create(owner);

        await EnterAsync(viewModel, Pin);

        Assert.False(viewModel.IsFirstStep);
        Assert.Equal(PinSignInText.RepeatCode, viewModel.StepText);
        Assert.Equal(0, owner.Calls);
        Assert.Null(viewModel.ErrorText);
        Assert.False(viewModel.HasStatus);

        // Точки очищаются для второго набора: первый код остался владельцу только в памяти.
        Assert.Equal(0, viewModel.Keypad.Length);
        Assert.True(viewModel.Keypad.IsKeypadEnabled);
    }

    [Fact]
    public async Task Keypad_Mismatch_ShowsMismatchReturnsToFirstStepAndCallsNothing()
    {
        var owner = new FakeOwner();
        var viewModel = Create(owner);

        await EnterAsync(viewModel, Pin);
        await EnterAsync(viewModel, "5678");

        // Несовпадение — не запрос, а повтор: сервер ничего не видел, шаг снова первый.
        Assert.Equal(PinSignInText.Mismatch, viewModel.ErrorText);
        Assert.Equal(PinSignInText.Mismatch, viewModel.StatusText);
        Assert.True(viewModel.HasStatus);
        Assert.True(viewModel.IsFirstStep);
        Assert.Equal(PinSignInText.ChooseCode, viewModel.StepText);
        Assert.Equal(0, owner.Calls);
        Assert.Equal(0, viewModel.Keypad.Length);
        Assert.True(viewModel.Keypad.IsKeypadEnabled);
    }

    [Fact]
    public async Task Keypad_Match_CallsSetPinOnceWithTypedCode()
    {
        var owner = new FakeOwner();
        var viewModel = Create(owner);
        var completed = 0;
        viewModel.Completed += (_, _) => completed++;

        await EnterAsync(viewModel, Pin);
        await EnterAsync(viewModel, Pin);

        Assert.Equal(1, owner.Calls);
        Assert.Equal(Pin, owner.LastPin);
        Assert.Equal(1, completed);
        Assert.False(viewModel.IsFirstStep);
        Assert.False(viewModel.IsSaving);
        Assert.False(viewModel.HasStatus);
        Assert.Equal(0, viewModel.Keypad.Length);
    }

    [Fact]
    public async Task SetPinFailure_KeepsSecondStepShowsErrorAndAllowsRetry()
    {
        var owner = new FakeOwner { Result = new PinEnableResult.Failed() };
        var viewModel = Create(owner);
        var completed = 0;
        viewModel.Completed += (_, _) => completed++;

        await EnterAsync(viewModel, Pin);
        await EnterAsync(viewModel, Pin);

        // Неудача не сбрасывает второй набор: человек повторяет тот же код, а не придумывает
        // первый заново. Точки очищены, строка ошибки на месте, клавиатура снова активна.
        Assert.Equal(1, owner.Calls);
        Assert.Equal(PinSignInText.EnableFailed, viewModel.ErrorText);
        Assert.False(viewModel.IsFirstStep);
        Assert.Equal(PinSignInText.RepeatCode, viewModel.StepText);
        Assert.Equal(0, viewModel.Keypad.Length);
        Assert.True(viewModel.Keypad.IsKeypadEnabled);
        Assert.Equal(0, completed);

        owner.Result = new PinEnableResult.Success();

        await EnterAsync(viewModel, Pin);

        Assert.Equal(2, owner.Calls);
        Assert.Equal(1, completed);
        Assert.Equal(0, viewModel.Keypad.Length);
    }

    [Fact]
    public async Task Cancel_WithoutFullCode_CallsNothingAndNeverCompletes()
    {
        var owner = new FakeOwner();
        var viewModel = Create(owner);
        var completed = 0;
        viewModel.Completed += (_, _) => completed++;

        // «Отмена» закрывает страницу, не трогая ViewModel: код не ушёл на сервер, страница
        // ничего не сообщила. Проверяем это на наборе, который человек прервал.
        await EnterAsync(viewModel, "123");

        Assert.Equal(0, owner.Calls);
        Assert.Equal(0, completed);
        Assert.True(viewModel.IsCancelEnabled);
        Assert.True(viewModel.IsFirstStep);
        Assert.Equal(3, viewModel.Keypad.Length);
    }

    [Fact]
    public async Task Keypad_SecondTapWhileSaving_IsIgnored()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var owner = new FakeOwner { Gate = gate };
        var viewModel = Create(owner);
        var completed = 0;
        viewModel.Completed += (_, _) => completed++;

        await EnterAsync(viewModel, Pin);

        // Второй набор: четвёртая цифра уходит в сервис и ждёт ответа.
        await EnterAsync(viewModel, "123");
        var fourth = viewModel.Keypad.DigitCommand.ExecuteAsync("4");

        Assert.Equal(1, owner.Calls);
        Assert.True(viewModel.IsSaving);
        Assert.Equal(PinSignInText.Saving, viewModel.StatusText);
        Assert.False(viewModel.IsCancelEnabled);
        Assert.False(viewModel.Keypad.IsKeypadEnabled);

        // Пока сохранение идёт, ввод и «стереть» ничего не меняют и второй запрос не начинают.
        await viewModel.Keypad.DigitCommand.ExecuteAsync("5");
        viewModel.Keypad.DeleteCommand.Execute(null);
        await viewModel.Keypad.DigitCommand.ExecuteAsync("6");

        Assert.Equal(1, owner.Calls);
        Assert.Equal(4, viewModel.Keypad.Length);

        gate.SetResult();
        await fourth;

        Assert.Equal(1, owner.Calls);
        Assert.Equal(1, completed);
        Assert.False(viewModel.IsSaving);
        Assert.Equal(0, viewModel.Keypad.Length);
    }

    [Fact]
    public async Task Keypad_Success_RaisesCompletedExactlyOnce()
    {
        var owner = new FakeOwner();
        var viewModel = Create(owner);
        var completed = 0;
        viewModel.Completed += (_, _) => completed++;

        await EnterAsync(viewModel, Pin);
        await EnterAsync(viewModel, Pin);

        Assert.Equal(1, completed);
        Assert.Equal(1, owner.Calls);

        // После успеха страница закрывается: новые нажатия не начинают второй код и не
        // поднимают Completed ещё раз.
        await EnterAsync(viewModel, "1111");
        await EnterAsync(viewModel, Pin);

        Assert.Equal(1, completed);
        Assert.Equal(1, owner.Calls);
    }

    private static PinSetupViewModel Create(IPinSetupOwner owner)
    {
        var viewModel = new PinSetupViewModel();

        viewModel.Initialize(owner);

        return viewModel;
    }

    private static async Task EnterAsync(PinSetupViewModel viewModel, string pin)
    {
        foreach (var digit in pin)
        {
            await viewModel.Keypad.DigitCommand.ExecuteAsync(digit.ToString());
        }
    }

    /// <summary>
    /// Владелец привязки: считает вызовы, запоминает код и отдаёт заданный итог.
    /// </summary>
    /// <remarks>
    /// <see cref="Gate"/> задерживает ответ, чтобы тест увидел состояние «Сохраняем…» без
    /// пауз и таймеров; <c>null</c> — ответ приходит сразу.
    /// </remarks>
    private sealed class FakeOwner : IPinSetupOwner
    {
        public int Calls { get; private set; }

        public string? LastPin { get; private set; }

        public TaskCompletionSource? Gate { get; set; }

        public PinEnableResult Result { get; set; } = new PinEnableResult.Success();

        public async Task<PinEnableResult> SetPinAsync(
            string pin,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            LastPin = pin;

            if (Gate is not null)
            {
                await Gate.Task.ConfigureAwait(false);
            }

            return Result;
        }
    }
}
