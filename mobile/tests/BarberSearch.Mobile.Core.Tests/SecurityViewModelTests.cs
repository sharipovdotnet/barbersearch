using System.Net;
using BarberSearch.Contracts.Auth.Login;
using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Contracts.Auth.Register;
using BarberSearch.Contracts.Notifications.CreateTelegramLink;
using BarberSearch.Contracts.Users.Me;
using BarberSearch.Domain.Common;
using BarberSearch.Domain.Users;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Api.Auth;
using BarberSearch.Mobile.Core.Api.Telegram;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Auth.QuickSignIn;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.ViewModels;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки экрана «Безопасность»: смена пароля с повторным входом и письмо подтверждения.
/// </summary>
/// <remarks>
/// <para>
/// Смена пароля отзывает refresh-токены и ротирует <c>SecurityStamp</c>, поэтому успех
/// проверяется не только баннером, но и новой парой в сессии: без неё приложение осталось бы
/// с мёртвой сессией. Ошибки сверяются с вебом дословно.
/// </para>
/// <para>
/// Отправка письма сверяется с <c>account-security-page.tsx</c>: <c>429</c> проверяется
/// раньше кодов, и он же включает кулдаун, как и <c>auth.emailVerification.cooldown</c>.
/// </para>
/// </remarks>
public sealed class SecurityViewModelTests
{
    private const string UserEmail = "mobile-test@barbersearch.test";
    private const string CurrentPassword = "Mobile-test-1!";
    private const string NewPassword = "Mobile-test-2!";

    private const string PasswordChangedText =
        "Пароль изменён. Остальные сессии входа завершены — здесь вы остались.";

    private const string NetworkText = "Нет связи с сервером. Проверьте подключение и повторите попытку.";

    [Fact]
    public async Task InitializeAsync_VerifiedEmail_HidesResendButton()
    {
        var harness = new Harness();

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.IsAuthenticated);
        Assert.True(harness.ViewModel.ShowContent);
        Assert.True(harness.ViewModel.IsEmailVerified);
        Assert.Equal("Адрес подтверждён.", harness.ViewModel.IsEmailVerifiedText);
        Assert.False(harness.ViewModel.ShowResendButton);
        Assert.False(harness.ViewModel.CanResend);
    }

    [Fact]
    public async Task InitializeAsync_UnverifiedEmail_ShowsResendButton()
    {
        var harness = new Harness(isEmailVerified: false);

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowResendButton);
        Assert.True(harness.ViewModel.CanResend);
        Assert.Equal("Отправить письмо ещё раз", harness.ViewModel.ResendButtonText);
        Assert.Contains("Подтвердите email по ссылке из письма в течение 3 дней", harness.ViewModel.VerificationDescription);
        Assert.Contains("иначе аккаунт будет заблокирован", harness.ViewModel.VerificationDescription);
    }

    [Fact]
    public async Task InitializeAsync_WithoutSession_MakesNoRequests()
    {
        var harness = new Harness(withTokens: false);

        await harness.ViewModel.InitializeAsync();

        Assert.Equal(0, harness.AccountApi.ProfileCalls);
        Assert.False(harness.ViewModel.IsAuthenticated);
        Assert.False(harness.ViewModel.ShowContent);
    }

    [Fact]
    public async Task InitializeAsync_LoadsTelegramState()
    {
        var harness = new Harness();
        harness.TelegramApi.State = _ => Task.FromResult(new TelegramLinkState(
            true,
            new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero),
            true,
            true));

        await harness.ViewModel.InitializeAsync();

        Assert.NotNull(harness.ViewModel.Telegram);
        Assert.True(harness.ViewModel.Telegram!.HasLoaded);
        Assert.True(harness.ViewModel.Telegram.IsLinked);
        Assert.Equal(1, harness.TelegramApi.StateCalls);
    }

    [Fact]
    public async Task ApplySignedOutState_ResetsTelegramCard()
    {
        var harness = new Harness();

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.Telegram!.HasLoaded);

        harness.ViewModel.ApplySignedOutState();

        Assert.False(harness.ViewModel.Telegram.HasLoaded);
        Assert.False(harness.ViewModel.Telegram.IsLinked);
        Assert.Null(harness.ViewModel.Telegram.LoadError);
        Assert.Null(harness.ViewModel.Telegram.ErrorMessage);
    }

    [Fact]
    public async Task InitializeAsync_Unauthorized_ClearsSession()
    {
        var harness = new Harness();
        harness.AccountApi.Profile = () => Task.FromException<MyProfileResponse>(
            ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.Session.IsAuthenticated);
        Assert.False(harness.ViewModel.IsAuthenticated);
    }

    [Fact]
    public async Task ChangePasswordAsync_EmptyFields_ShowsAllLocalErrors()
    {
        var harness = await CreateOpenedAsync();

        var outcome = await harness.ViewModel.ChangePasswordAsync();

        Assert.Equal(PasswordChangeOutcome.Failed, outcome);
        Assert.Equal("Введите текущий пароль.", harness.ViewModel.CurrentPasswordError);
        Assert.Equal("Введите новый пароль.", harness.ViewModel.NewPasswordError);
        Assert.Equal(0, harness.AccountApi.ChangePasswordCalls);
    }

    [Fact]
    public async Task ChangePasswordAsync_ShortPassword_ShowsMinimum()
    {
        var harness = await CreateOpenedAsync(current: CurrentPassword, next: "short-pass1", confirm: "short-pass1");

        await harness.ViewModel.ChangePasswordAsync();

        Assert.Equal("Минимум 12 символов.", harness.ViewModel.NewPasswordError);
        Assert.Equal(0, harness.AccountApi.ChangePasswordCalls);
    }

    [Fact]
    public async Task ChangePasswordAsync_LongPassword_ShowsMaximum()
    {
        var tooLong = new string('a', 129);
        var harness = await CreateOpenedAsync(current: CurrentPassword, next: tooLong, confirm: tooLong);

        await harness.ViewModel.ChangePasswordAsync();

        Assert.Equal("Максимум 128 символов.", harness.ViewModel.NewPasswordError);
        Assert.Equal(0, harness.AccountApi.ChangePasswordCalls);
    }

    [Fact]
    public async Task ChangePasswordAsync_SameAsCurrent_ShowsDifferenceError()
    {
        var harness = await CreateOpenedAsync(
            current: CurrentPassword,
            next: CurrentPassword,
            confirm: CurrentPassword);

        await harness.ViewModel.ChangePasswordAsync();

        Assert.Equal("Новый пароль должен отличаться от текущего.", harness.ViewModel.NewPasswordError);
    }

    [Fact]
    public async Task ChangePasswordAsync_ConfirmMismatch_ShowsMismatchError()
    {
        var harness = await CreateOpenedAsync(
            current: CurrentPassword,
            next: NewPassword,
            confirm: "Other-password-3!");

        await harness.ViewModel.ChangePasswordAsync();

        Assert.Equal("Пароли не совпадают.", harness.ViewModel.ConfirmPasswordError);
    }

    [Fact]
    public async Task ChangePasswordAsync_Success_ReloginsAndReplacesPair()
    {
        var harness = await CreateOpenedAsync(current: CurrentPassword, next: NewPassword, confirm: NewPassword);

        var outcome = await harness.ViewModel.ChangePasswordAsync();

        Assert.Equal(PasswordChangeOutcome.Changed, outcome);
        Assert.Equal(PasswordChangedText, harness.ViewModel.PasswordAnnouncement);

        // Поля очищены, форма закрыта: держать пароль в памяти дольше не для чего.
        Assert.Empty(harness.ViewModel.CurrentPassword);
        Assert.Empty(harness.ViewModel.NewPassword);
        Assert.False(harness.ViewModel.IsPasswordFormOpen);

        // Старая пара мертва, поэтому вход выполнен заново и сохранил новую пару.
        Assert.Equal(NewPassword, harness.AuthApi.LastPassword);
        Assert.Equal(UserEmail, harness.AuthApi.LastEmail);
        Assert.Equal("new-access-token", harness.Session.AccessToken);
        Assert.Equal("new-refresh-token", harness.Store.Tokens!.RefreshToken);
    }

    [Fact]
    public async Task ChangePasswordAsync_ReloginFails_AsksToSignInAgain()
    {
        var harness = await CreateOpenedAsync(current: CurrentPassword, next: NewPassword, confirm: NewPassword);
        harness.AuthApi.Login = () => Task.FromException<TokenResponse>(
            ApiError(HttpStatusCode.TooManyRequests, "auth.rateLimit"));

        var outcome = await harness.ViewModel.ChangePasswordAsync();

        // Пароль изменён, но пары нет: страница покажет сообщение и погасит сессию.
        Assert.Equal(PasswordChangeOutcome.NeedsSignIn, outcome);
        Assert.Null(harness.ViewModel.PasswordAnnouncement);
        Assert.True(harness.Session.IsAuthenticated);
    }

    [Fact]
    public async Task SignOutAsync_ClearsSession()
    {
        var harness = await CreateOpenedAsync();

        await harness.ViewModel.SignOutAsync();

        Assert.False(harness.Session.IsAuthenticated);
        Assert.Null(harness.Store.Tokens);
        Assert.False(harness.ViewModel.IsAuthenticated);
    }

    [Theory]
    [InlineData("auth.changePassword.invalidCurrentPassword", "Текущий пароль неверный.")]
    [InlineData("auth.password.required", "Введите новый пароль.")]
    [InlineData("auth.password.tooShort", "Минимум 12 символов.")]
    [InlineData("auth.password.tooLong", "Максимум 128 символов.")]
    [InlineData("auth.password.common", "Этот пароль слишком распространён.")]
    [InlineData("auth.password.equalsEmail", "Пароль не должен совпадать с email.")]
    [InlineData("auth.password.equalsName", "Пароль не должен совпадать с именем или фамилией.")]
    public async Task ChangePasswordAsync_ServerCode_ShowsWebText(string code, string expected)
    {
        var harness = await CreateOpenedAsync(current: CurrentPassword, next: NewPassword, confirm: NewPassword);
        harness.AccountApi.ChangePassword = () => Task.FromException(
            ApiError(HttpStatusCode.BadRequest, code));

        var outcome = await harness.ViewModel.ChangePasswordAsync();

        Assert.Equal(PasswordChangeOutcome.Failed, outcome);

        var shown = harness.ViewModel.CurrentPasswordError
            ?? harness.ViewModel.NewPasswordError
            ?? harness.ViewModel.PasswordFormError;

        Assert.Equal(expected, shown);
    }

    [Fact]
    public async Task ChangePasswordAsync_RateLimited_ShowsFormError()
    {
        var harness = await CreateOpenedAsync(current: CurrentPassword, next: NewPassword, confirm: NewPassword);
        harness.AccountApi.ChangePassword = () => Task.FromException(
            ApiError(HttpStatusCode.TooManyRequests, "auth.rateLimit"));

        await harness.ViewModel.ChangePasswordAsync();

        Assert.Equal(
            "Слишком много запросов. Подождите минуту и повторите.",
            harness.ViewModel.PasswordFormError);

        // Поля не очищены: человек поправит и повторит.
        Assert.Equal(NewPassword, harness.ViewModel.NewPassword);
    }

    [Fact]
    public async Task ChangePasswordAsync_NetworkFailure_ShowsNetworkText()
    {
        var harness = await CreateOpenedAsync(current: CurrentPassword, next: NewPassword, confirm: NewPassword);
        harness.AccountApi.ChangePassword = () => Task.FromException(new HttpRequestException("refused"));

        await harness.ViewModel.ChangePasswordAsync();

        Assert.Equal(
            "Нет связи с сервером. Проверьте подключение и повторите попытку.",
            harness.ViewModel.PasswordFormError);
    }

    [Fact]
    public async Task ChangePasswordAsync_Unauthorized_EndsSession()
    {
        var harness = await CreateOpenedAsync(current: CurrentPassword, next: NewPassword, confirm: NewPassword);
        harness.AccountApi.ChangePassword = () => Task.FromException(
            ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await harness.ViewModel.ChangePasswordAsync();

        Assert.False(harness.Session.IsAuthenticated);
    }

    [Fact]
    public async Task ChangePasswordAsync_DoubleTap_SendsOnce()
    {
        var harness = await CreateOpenedAsync(current: CurrentPassword, next: NewPassword, confirm: NewPassword);
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.AccountApi.ChangePassword = async () => await pending.Task;

        var first = harness.ViewModel.ChangePasswordAsync();
        var second = harness.ViewModel.ChangePasswordAsync();

        pending.SetResult();
        var outcomes = await Task.WhenAll(first, second);

        Assert.Equal(1, harness.AccountApi.ChangePasswordCalls);
        Assert.Equal(PasswordChangeOutcome.Failed, outcomes[1]);
    }

    [Fact]
    public async Task ResendVerificationAsync_Success_ShowsNoticeAndCooldown()
    {
        var harness = await CreateOpenedAsync(isEmailVerified: false);

        await harness.ViewModel.ResendVerificationCommand.ExecuteAsync(null);

        Assert.Equal(
            "Письмо отправлено на mobile-test@barbersearch.test.",
            harness.ViewModel.VerificationNotice);
        Assert.True(harness.ViewModel.IsCooldownActive);
        Assert.Equal("Повторить через 60 с", harness.ViewModel.ResendButtonText);
        Assert.False(harness.ViewModel.CanResend);
    }

    [Fact]
    public async Task ResendVerificationAsync_CooldownCode_ShowsTextAndStartsCooldown()
    {
        var harness = await CreateOpenedAsync(isEmailVerified: false);
        harness.AccountApi.Verification = () => Task.FromException(
            ApiError(HttpStatusCode.Conflict, "auth.emailVerification.cooldown"));

        await harness.ViewModel.ResendVerificationCommand.ExecuteAsync(null);

        Assert.Equal("Письмо уже отправлено. Повторите через минуту.", harness.ViewModel.VerificationError);
        Assert.True(harness.ViewModel.IsCooldownActive);
    }

    [Fact]
    public async Task ResendVerificationAsync_Unavailable_ShowsText()
    {
        var harness = await CreateOpenedAsync(isEmailVerified: false);
        harness.AccountApi.Verification = () => Task.FromException(
            ApiError(HttpStatusCode.Conflict, "auth.emailVerification.unavailable"));

        await harness.ViewModel.ResendVerificationCommand.ExecuteAsync(null);

        Assert.Equal("Отправка писем пока не настроена.", harness.ViewModel.VerificationError);
        Assert.False(harness.ViewModel.IsCooldownActive);
    }

    [Fact]
    public async Task ResendVerificationAsync_ServerError_ShowsSendFailedText()
    {
        var harness = await CreateOpenedAsync(isEmailVerified: false);
        harness.AccountApi.Verification = () => Task.FromException(
            ApiError(HttpStatusCode.InternalServerError, "internal.database"));

        await harness.ViewModel.ResendVerificationCommand.ExecuteAsync(null);

        Assert.Equal("Не удалось отправить письмо. Попробуйте позже.", harness.ViewModel.VerificationError);
    }

    [Fact]
    public async Task ResendVerificationAsync_RateLimited_ShowsCooldownTextAndStartsCooldown()
    {
        var harness = await CreateOpenedAsync(isEmailVerified: false);
        harness.AccountApi.Verification = () => Task.FromException(
            ApiError(HttpStatusCode.TooManyRequests, "auth.rateLimit"));

        await harness.ViewModel.ResendVerificationCommand.ExecuteAsync(null);

        Assert.Equal("Письмо уже отправлено. Повторите через минуту.", harness.ViewModel.VerificationError);
        Assert.True(harness.ViewModel.IsCooldownActive);
    }

    [Fact]
    public async Task ResendVerificationAsync_VerifiedAddress_SendsNothing()
    {
        var harness = await CreateOpenedAsync();

        await harness.ViewModel.ResendVerificationCommand.ExecuteAsync(null);

        Assert.Equal(0, harness.AccountApi.VerificationCalls);
        Assert.False(harness.ViewModel.ShowResendButton);
    }

    [Fact]
    public async Task TickCooldown_CountsDownAndRestoresButton()
    {
        var harness = await CreateOpenedAsync(isEmailVerified: false);
        await harness.ViewModel.ResendVerificationCommand.ExecuteAsync(null);

        for (var second = 1; second <= 60; second++)
        {
            harness.ViewModel.TickCooldown();
        }

        Assert.False(harness.ViewModel.IsCooldownActive);
        Assert.Equal("Отправить письмо ещё раз", harness.ViewModel.ResendButtonText);
        Assert.True(harness.ViewModel.CanResend);
    }

    [Fact]
    public async Task OpenPasswordForm_ThenCancel_ClearsFields()
    {
        var harness = await CreateOpenedAsync(current: CurrentPassword, next: NewPassword, confirm: NewPassword);

        harness.ViewModel.OpenPasswordFormCommand.Execute(null);

        Assert.True(harness.ViewModel.IsPasswordFormOpen);
        Assert.False(harness.ViewModel.ShowOpenPasswordButton);
        Assert.Empty(harness.ViewModel.CurrentPassword);

        harness.ViewModel.CancelPasswordChangeCommand.Execute(null);

        Assert.False(harness.ViewModel.IsPasswordFormOpen);
    }

    [Fact]
    public async Task StartAutoRetry_TransportFailure_RetriesUntilSuccess()
    {
        var harness = new Harness(autoRetry: FastRetry());
        var calls = 0;

        harness.AccountApi.Profile = () =>
        {
            calls++;

            return calls <= 3
                ? Task.FromException<MyProfileResponse>(new HttpRequestException("refused"))
                : Task.FromResult(ProfileOf(true));
        };

        await harness.ViewModel.InitializeAsync();

        Assert.True(harness.ViewModel.ShowError);

        harness.ViewModel.StartAutoRetry();
        await harness.ViewModel.AutoRetryCompletion;

        Assert.Equal(3, harness.ViewModel.AutoRetry.Attempts);
        Assert.True(harness.ViewModel.ShowContent);
        Assert.Equal(UserEmail, harness.ViewModel.Email);
        Assert.False(harness.ViewModel.ShowError);
        Assert.False(harness.ViewModel.IsAutoRetrying);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task StartAutoRetry_TerminalFailure_DoesNotStart(HttpStatusCode statusCode)
    {
        var harness = new Harness(autoRetry: FastRetry());
        harness.AccountApi.Profile = () => Task.FromException<MyProfileResponse>(
            ApiError(statusCode, "user.notFound"));

        await harness.ViewModel.InitializeAsync();

        harness.ViewModel.StartAutoRetry();

        Assert.Equal(0, harness.ViewModel.AutoRetry.Attempts);
        Assert.Equal(1, harness.AccountApi.ProfileCalls);
        Assert.False(harness.ViewModel.IsAutoRetrying);
    }

    [Fact]
    public async Task StopAutoRetry_WhileWaiting_StopsFurtherAttempts()
    {
        var harness = new Harness(autoRetry: StopAfterFirstAttemptRetry());
        harness.AccountApi.Profile = () => Task.FromException<MyProfileResponse>(
            new HttpRequestException("refused"));

        await harness.ViewModel.InitializeAsync();

        harness.ViewModel.StartAutoRetry();

        Assert.Equal(1, harness.ViewModel.AutoRetry.Attempts);
        Assert.True(harness.ViewModel.IsAutoRetrying);

        harness.ViewModel.StopAutoRetry();
        await harness.ViewModel.AutoRetryCompletion;

        Assert.Equal(1, harness.ViewModel.AutoRetry.Attempts);
        Assert.Equal(2, harness.AccountApi.ProfileCalls);
        Assert.False(harness.ViewModel.IsAutoRetrying);
    }

    [Fact]
    public async Task RetryCommand_WhileAutoRetrying_LoadsImmediatelyAndSuccessDoesNotRestart()
    {
        var harness = new Harness(autoRetry: HangingRetry());
        var calls = 0;

        harness.AccountApi.Profile = () =>
        {
            calls++;

            return calls == 1
                ? Task.FromException<MyProfileResponse>(new HttpRequestException("refused"))
                : Task.FromResult(ProfileOf(true));
        };

        await harness.ViewModel.InitializeAsync();

        harness.ViewModel.StartAutoRetry();

        Assert.True(harness.ViewModel.IsAutoRetrying);
        Assert.Equal(0, harness.ViewModel.AutoRetry.Attempts);

        // «Повторить» — это «повторить сейчас»: цикл останавливается, чтение идёт без паузы.
        await harness.ViewModel.RetryCommand.ExecuteAsync(null);

        Assert.Equal(2, harness.AccountApi.ProfileCalls);
        Assert.Equal(0, harness.ViewModel.AutoRetry.Attempts);
        Assert.False(harness.ViewModel.IsAutoRetrying);
        Assert.True(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.ShowError);
    }

    [Fact]
    public async Task RetryCommand_WhileAutoRetrying_LoadFailsRetryable_RestartsAndKeepsRetryingUntilSuccess()
    {
        var restartGate = new TaskCompletionSource();
        var silentAttempt = new TaskCompletionSource<MyProfileResponse>();
        var harness = new Harness(autoRetry: StopThenGateRetry(restartGate.Task));
        var calls = 0;

        harness.AccountApi.Profile = () =>
        {
            calls++;

            return calls switch
            {
                1 or 2 => Task.FromException<MyProfileResponse>(new HttpRequestException("refused")),
                3 => silentAttempt.Task,
                _ => Task.FromResult(ProfileOf(true)),
            };
        };

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        viewModel.StartAutoRetry();

        Assert.True(viewModel.IsAutoRetrying);

        await viewModel.RetryCommand.ExecuteAsync(null);

        Assert.Equal(2, calls);
        Assert.Equal(0, viewModel.AutoRetry.Attempts);
        Assert.True(viewModel.IsAutoRetrying);

        // Повторяемый сбой кнопки возвращает цикл к жизни: тихая попытка падает снова, и
        // цикл повторяет до успеха.
        restartGate.SetResult();
        silentAttempt.SetException(new HttpRequestException("refused"));

        await viewModel.AutoRetryCompletion;

        Assert.Equal(2, viewModel.AutoRetry.Attempts);
        Assert.Equal(4, calls);
        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.ShowError);
        Assert.False(viewModel.IsAutoRetrying);
    }

    [Fact]
    public async Task AutoRetry_FailedSilentAttempt_KeepsProfile()
    {
        var harness = new Harness(autoRetry: StopAfterFirstAttemptRetry());
        var calls = 0;
        var retry = new TaskCompletionSource<MyProfileResponse>();

        harness.AccountApi.Profile = () =>
        {
            calls++;

            return calls == 1
                ? Task.FromException<MyProfileResponse>(new HttpRequestException("refused"))
                : retry.Task;
        };

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowError);
        Assert.NotNull(viewModel.ErrorMessage);

        viewModel.StartAutoRetry();

        // Попытка висит: причина и «Повторить» остаются на месте, пока ответа нет — иначе
        // блок с кнопкой исчезал бы на каждой паузе.
        Assert.Equal(1, viewModel.AutoRetry.Attempts);
        Assert.True(viewModel.ShowError);
        Assert.Equal(NetworkText, viewModel.ErrorMessage);
        Assert.True(viewModel.IsAutoRetrying);
        Assert.False(viewModel.ShowLoading);

        retry.SetException(new HttpRequestException("refused"));

        Assert.True(viewModel.ShowError);
        Assert.Equal(NetworkText, viewModel.ErrorMessage);

        viewModel.StopAutoRetry();
        await viewModel.AutoRetryCompletion;

        Assert.False(viewModel.IsAutoRetrying);
    }

    [Fact]
    public async Task StopAutoRetry_DuringSilentAttempt_KeepsProfile()
    {
        var harness = new Harness(autoRetry: StopAfterFirstAttemptRetry());
        var calls = 0;
        var retry = new TaskCompletionSource<MyProfileResponse>();

        harness.AccountApi.Profile = () =>
        {
            calls++;

            return calls == 1
                ? Task.FromException<MyProfileResponse>(new HttpRequestException("refused"))
                : retry.Task;
        };

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        viewModel.StartAutoRetry();

        // Отменённая попытка не имеет права унести с собой причину: иначе экран остался бы
        // пустым и нажать было бы нечего.
        viewModel.StopAutoRetry();
        retry.SetCanceled();
        await viewModel.AutoRetryCompletion;

        Assert.True(viewModel.ShowError);
        Assert.Equal(NetworkText, viewModel.ErrorMessage);
        Assert.False(viewModel.IsAutoRetrying);
        Assert.False(viewModel.ShowLoading);
    }

    [Fact]
    public async Task AutoRetry_Timeout_ShowsNetworkText()
    {
        var harness = new Harness(autoRetry: FastRetry());
        var calls = 0;

        harness.AccountApi.Profile = () =>
        {
            calls++;

            return calls == 1
                ? Task.FromException<MyProfileResponse>(new TaskCanceledException("timeout"))
                : Task.FromResult(ProfileOf(true));
        };

        await harness.ViewModel.InitializeAsync();

        // Таймаут HttpClient приходит отменой, но токен жив: для человека это «нет связи».
        Assert.Equal(NetworkText, harness.ViewModel.ErrorMessage);

        harness.ViewModel.StartAutoRetry();
        await harness.ViewModel.AutoRetryCompletion;

        Assert.Equal(1, harness.ViewModel.AutoRetry.Attempts);
        Assert.True(harness.ViewModel.ShowContent);
        Assert.False(harness.ViewModel.IsAutoRetrying);
    }

    [Fact]
    public async Task AutoRetry_TerminalAfterRetryable_DoesNotRestart()
    {
        var harness = new Harness(autoRetry: FastRetry());
        var calls = 0;

        harness.AccountApi.Profile = () =>
        {
            calls++;

            return calls == 1
                ? Task.FromException<MyProfileResponse>(new HttpRequestException("refused"))
                : Task.FromException<MyProfileResponse>(
                    ApiError(HttpStatusCode.NotFound, "user.notFound"));
        };

        await harness.ViewModel.InitializeAsync();

        harness.ViewModel.StartAutoRetry();
        await harness.ViewModel.AutoRetryCompletion;

        Assert.Equal(1, harness.ViewModel.AutoRetry.Attempts);
        Assert.Equal("Не удалось загрузить профиль.", harness.ViewModel.ErrorMessage);
        Assert.False(harness.ViewModel.IsAutoRetrying);

        // Вид сбоя запомнен для неуспеха, а не для «повторяемого»: иначе старый транспорт
        // пережил бы 404 и новое появление страницы снова запустило бы цикл на отказе.
        harness.ViewModel.StartAutoRetry();

        Assert.Equal(1, harness.ViewModel.AutoRetry.Attempts);
        Assert.Equal(2, harness.AccountApi.ProfileCalls);
        Assert.False(harness.ViewModel.IsAutoRetrying);
    }

    [Fact]
    public async Task IsAutoRetrying_TogglesWithLoopState()
    {
        var harness = new Harness(autoRetry: HangingRetry());
        harness.AccountApi.Profile = () => Task.FromException<MyProfileResponse>(
            new HttpRequestException("refused"));

        await harness.ViewModel.InitializeAsync();

        harness.ViewModel.StartAutoRetry();
        Assert.True(harness.ViewModel.IsAutoRetrying);

        harness.ViewModel.StopAutoRetry();
        Assert.False(harness.ViewModel.IsAutoRetrying);

        await harness.ViewModel.AutoRetryCompletion;
    }

    [Fact]
    public async Task InitializeAsync_NoHardware_HidesQuickSignInCard()
    {
        var harness = new Harness();
        harness.QuickSignInKeys.Availability = SessionKeyAvailability.NoHardware;

        await harness.ViewModel.InitializeAsync();

        // Настройки, которой нет в телефоне, не показываем: как переключатель напоминаний
        // без push.json — карточки нет вовсе, а не неактивная с извинением.
        Assert.False(harness.ViewModel.ShowQuickSignInCard);
        Assert.False(harness.ViewModel.CanToggleQuickSignIn);
    }

    [Fact]
    public async Task InitializeAsync_NothingEnrolled_DisablesSwitchAndExplainsUnavailable()
    {
        var harness = new Harness();
        harness.QuickSignInKeys.Availability = SessionKeyAvailability.NothingEnrolled;

        await harness.ViewModel.InitializeAsync();

        // Датчик есть, но отпечатка нет: карточка показывает, что поправить в настройках
        // телефона, и не даёт нажать тумблер, который всё равно не сработает.
        Assert.True(harness.ViewModel.ShowQuickSignInCard);
        Assert.False(harness.ViewModel.CanToggleQuickSignIn);
        Assert.Equal(
            QuickSignInText.Unavailable(SessionKeyAvailability.NothingEnrolled),
            harness.ViewModel.QuickSignInStatus);
    }

    [Fact]
    public async Task InitializeAsync_EnabledWithoutBlob_ReadsSwitchFromHasSealedSession()
    {
        var harness = new Harness();

        // «Включено, а блоба нет» — разорванная привязка: флаг врёт, читать его тумблером
        // нельзя, иначе человек увидел бы быстрый вход, которого не существует.
        harness.QuickSignInSettings.Settings = new QuickSignInSettings
        {
            Enabled = true,
            Email = UserEmail,
            DisplayName = "Ева Клиентова",
        };

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.ViewModel.QuickSignInEnabled);
        Assert.Equal(QuickSignInText.Disabled, harness.ViewModel.QuickSignInStatus);
    }

    [Fact]
    public async Task SetQuickSignInEnabledAsync_Enable_UsesLoadedProfileWithoutRequest()
    {
        var harness = new Harness();

        await harness.ViewModel.InitializeAsync();

        await harness.ViewModel.SetQuickSignInEnabledAsync(true);

        Assert.True(harness.ViewModel.QuickSignInEnabled);
        Assert.Equal(QuickSignInText.Enabled, harness.ViewModel.QuickSignInStatus);
        Assert.True(harness.QuickSignInSettings.Settings.Enabled);
        Assert.Equal(UserEmail, harness.QuickSignInSettings.Settings.Email);
        Assert.Equal("Ева Клиентова", harness.QuickSignInSettings.Settings.DisplayName);

        // Включение берёт email и имя из уже загруженного профиля: до разблокировки сети нет,
        // и второго GET быть не должно.
        Assert.Equal(1, harness.AccountApi.ProfileCalls);
    }

    [Fact]
    public async Task SetQuickSignInEnabledAsync_Enable_RemembersBiometrics()
    {
        var harness = new Harness();

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.SetQuickSignInEnabledAsync(true);

        var intent = harness.QuickSignInIntent.Intent;

        Assert.NotNull(intent);
        Assert.Equal(QuickSignInMode.Biometrics, intent.Mode);
        Assert.Equal(UserEmail, intent.Email);
        Assert.NotEqual(Guid.Empty, intent.AccountId);
    }

    [Fact]
    public async Task SetQuickSignInEnabledAsync_Disable_ClearsRememberedChoice()
    {
        var harness = new Harness();

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.SetQuickSignInEnabledAsync(true);
        Assert.NotNull(harness.QuickSignInIntent.Intent);

        await harness.ViewModel.SetQuickSignInEnabledAsync(false);

        // Человек сам выключил режим: предложение включать его после следующего входа
        // противоречило бы этому выбору.
        Assert.Null(harness.QuickSignInIntent.Intent);
        Assert.Equal(1, harness.QuickSignInIntent.Clears);
    }

    [Fact]
    public async Task SetQuickSignInEnabledAsync_EnableFails_RestoresSwitchAndShowsText()
    {
        var harness = new Harness();
        harness.QuickSignInKeys.CreateSucceeds = false;

        await harness.ViewModel.InitializeAsync();

        await harness.ViewModel.SetQuickSignInEnabledAsync(true);

        // Неудачное подтверждение не «залипает»: тумблер возвращается в прежнее положение,
        // строка объясняет, что быстрый вход не включён, и настроек никто не записал.
        Assert.False(harness.ViewModel.QuickSignInEnabled);
        Assert.Equal(QuickSignInText.EnableFailed, harness.ViewModel.QuickSignInStatus);
        Assert.False(harness.QuickSignInSettings.Settings.Enabled);
        Assert.Equal(0, harness.QuickSignInSettings.Writes);
    }

    [Fact]
    public async Task InitializeAsync_WithProfile_ShowsPinCard()
    {
        var pinRig = await CreatePinRigAsync();
        var harness = new Harness(pinSignIn: pinRig.Service);

        await harness.ViewModel.InitializeAsync();

        // Карточка кода живёт внутри блока с профилем: включать код нечего, пока не известно,
        // какой email и имя положить в подсказку.
        Assert.True(harness.ViewModel.ShowPinCard);
        Assert.True(harness.ViewModel.CanTogglePin);
        Assert.False(harness.ViewModel.PinCodeEnabled);
        Assert.Equal(PinSignInText.SetCode, harness.ViewModel.PinButtonText);
    }

    [Fact]
    public async Task InitializeAsync_WithoutSession_HidesPinCard()
    {
        var pinRig = await CreatePinRigAsync();
        var harness = new Harness(withTokens: false, pinSignIn: pinRig.Service);

        await harness.ViewModel.InitializeAsync();

        Assert.False(harness.ViewModel.ShowPinCard);
        Assert.False(harness.ViewModel.CanTogglePin);
    }

    [Fact]
    public async Task SetPinEnabledAsync_On_RaisesPinSetupRequested()
    {
        var pinRig = await CreatePinRigAsync();
        var harness = new Harness(pinSignIn: pinRig.Service);
        await harness.ViewModel.InitializeAsync();
        var requests = 0;
        harness.ViewModel.PinSetupRequested += (_, _) => requests++;

        await harness.ViewModel.SetPinEnabledAsync(true);

        // Включение не регистрирует код само: оно открывает страницу задания, а тумблер
        // остаётся выключенным до успешного сохранения на ней.
        Assert.Equal(1, requests);
        Assert.False(harness.ViewModel.PinCodeEnabled);
        Assert.Equal(0, pinRig.Api.RegisterCalls);
        Assert.False(pinRig.Service.HasBinding);
    }

    [Fact]
    public async Task SetPinEnabledAsync_Off_CallsDisableAndShowsDisabled()
    {
        var pinRig = await CreatePinRigAsync(bound: true);
        var harness = new Harness(pinSignIn: pinRig.Service);
        await harness.ViewModel.InitializeAsync();
        Assert.True(harness.ViewModel.PinCodeEnabled);

        await harness.ViewModel.SetPinEnabledAsync(false);

        Assert.Equal(1, pinRig.Api.RevokeCalls);
        Assert.False(pinRig.Service.HasBinding);
        Assert.False(harness.ViewModel.PinCodeEnabled);
        Assert.Equal(PinSignInText.Disabled, harness.ViewModel.PinStatus);
    }

    [Fact]
    public async Task SetPinEnabledAsync_WithBiometricsOn_ForgetsBlobBeforeOpeningPage()
    {
        var pinRig = await CreatePinRigAsync();
        var harness = new Harness(pinSignIn: pinRig.Service);
        harness.QuickSignInSettings.Settings = new QuickSignInSettings
        {
            Enabled = true,
            Email = UserEmail,
            DisplayName = "Ева Клиентова",
        };
        harness.QuickSignInStore.Sealed = new StoredTokens("bio-access", "bio-refresh");
        await harness.ViewModel.InitializeAsync();
        Assert.True(harness.QuickSignIn.HasSealedSession);

        var forgottenBeforePage = false;
        harness.ViewModel.PinSetupRequested += (_, _) => forgottenBeforePage =
            !harness.QuickSignIn.HasSealedSession
            && harness.QuickSignInStore.Sealed is null
            && !harness.QuickSignInSettings.Settings.Enabled;

        await harness.ViewModel.SetPinEnabledAsync(true);

        // Режимы взаимоисключающие: биометрия забыта до открытия страницы кода, иначе можно
        // было бы получить «оба включены».
        Assert.True(forgottenBeforePage);
        Assert.False(harness.ViewModel.PinCodeEnabled);
        Assert.False(harness.QuickSignIn.HasSealedSession);
    }

    [Fact]
    public async Task SetQuickSignInEnabledAsync_WithPinOn_DisablesPinBeforeCreatingKey()
    {
        var pinRig = await CreatePinRigAsync(bound: true);
        var harness = new Harness(pinSignIn: pinRig.Service);
        await harness.ViewModel.InitializeAsync();
        Assert.True(harness.ViewModel.PinCodeEnabled);

        var pinWasGoneAtKeyCreation = false;
        harness.QuickSignInKeys.OnCreateKey = () => pinWasGoneAtKeyCreation =
            !pinRig.Service.HasBinding && pinRig.Devices.Device is null;

        await harness.ViewModel.SetQuickSignInEnabledAsync(true);

        Assert.True(pinWasGoneAtKeyCreation);
        Assert.Equal(1, pinRig.Api.RevokeCalls);
        Assert.False(harness.ViewModel.PinCodeEnabled);
        Assert.Equal(PinSignInText.Disabled, harness.ViewModel.PinStatus);
        Assert.True(harness.ViewModel.QuickSignInEnabled);
    }

    [Fact]
    public async Task SetPinAsync_TooManyRequests_RestoresSwitchAndShowsRateLimitText()
    {
        var pinRig = await CreatePinRigAsync();
        var harness = new Harness(pinSignIn: pinRig.Service);
        await harness.ViewModel.InitializeAsync();
        pinRig.Api.RegisterFailure = ApiError(
            HttpStatusCode.TooManyRequests,
            "auth.rateLimited");

        var result = await harness.ViewModel.SetPinAsync("1234");

        // 429 — это не «код не сохранён» без причины: строка говорит именно о лимите,
        // а тумблер возвращается в прежнее положение.
        Assert.IsType<PinEnableResult.TooMany>(result);
        Assert.False(harness.ViewModel.PinCodeEnabled);
        Assert.Equal(PinSignInText.TooMany, harness.ViewModel.PinStatus);
        Assert.False(pinRig.Service.HasBinding);
    }

    [Fact]
    public async Task SetPinAsync_FailedChange_RestoresSwitchToOnAndShowsEnableFailed()
    {
        var pinRig = await CreatePinRigAsync(bound: true);
        var harness = new Harness(pinSignIn: pinRig.Service);
        await harness.ViewModel.InitializeAsync();
        Assert.True(harness.ViewModel.PinCodeEnabled);
        pinRig.Api.RegisterFailure = ApiError(
            HttpStatusCode.Conflict,
            "quickSignIn.device.limit");

        var result = await harness.ViewModel.SetPinAsync("5678");

        Assert.IsType<PinEnableResult.Failed>(result);
        Assert.True(harness.ViewModel.PinCodeEnabled);
        Assert.Equal(PinSignInText.EnableFailed, harness.ViewModel.PinStatus);
    }

    [Fact]
    public async Task SetPinAsync_FirstEnable_ShowsEnabledAndTurnsSwitchOn()
    {
        var pinRig = await CreatePinRigAsync();
        var harness = new Harness(pinSignIn: pinRig.Service);
        await harness.ViewModel.InitializeAsync();

        var result = await harness.ViewModel.SetPinAsync("1234");

        Assert.IsType<PinEnableResult.Success>(result);
        Assert.True(pinRig.Service.HasBinding);
        Assert.True(harness.ViewModel.PinCodeEnabled);
        Assert.Equal(PinSignInText.Enabled, harness.ViewModel.PinStatus);
        Assert.Equal(PinSignInText.ChangeCode, harness.ViewModel.PinButtonText);
    }

    [Fact]
    public async Task SetPinAsync_FirstEnable_RemembersPin()
    {
        var pinRig = await CreatePinRigAsync();
        var harness = new Harness(pinSignIn: pinRig.Service);
        await harness.ViewModel.InitializeAsync();

        var result = await harness.ViewModel.SetPinAsync("1234");

        Assert.IsType<PinEnableResult.Success>(result);

        var intent = harness.QuickSignInIntent.Intent;

        Assert.NotNull(intent);
        Assert.Equal(QuickSignInMode.Pin, intent.Mode);
        Assert.Equal(UserEmail, intent.Email);
    }

    [Fact]
    public async Task SetPinEnabledAsync_Off_ClearsRememberedChoice()
    {
        var pinRig = await CreatePinRigAsync(bound: true);
        var harness = new Harness(pinSignIn: pinRig.Service);
        await harness.ViewModel.InitializeAsync();

        harness.QuickSignInIntent.Intent = new QuickSignInIntent
        {
            Mode = QuickSignInMode.Pin,
            AccountId = Guid.CreateVersion7(),
        };

        await harness.ViewModel.SetPinEnabledAsync(false);

        Assert.Null(harness.QuickSignInIntent.Intent);
        Assert.Equal(1, harness.QuickSignInIntent.Clears);
    }

    [Fact]
    public async Task ChangePasswordAsync_Success_ClearsRememberedChoice()
    {
        var harness = await CreateOpenedAsync(current: CurrentPassword, next: NewPassword, confirm: NewPassword);

        harness.QuickSignInIntent.Intent = new QuickSignInIntent
        {
            Mode = QuickSignInMode.Biometrics,
            AccountId = Guid.CreateVersion7(),
        };

        var outcome = await harness.ViewModel.ChangePasswordAsync();

        Assert.Equal(PasswordChangeOutcome.Changed, outcome);

        // Смена пароля — осознанный сброс: сервер отозвал привязки, и навязывать прежний
        // выбор после следующего входа нельзя.
        Assert.Null(harness.QuickSignInIntent.Intent);
        Assert.Equal(1, harness.QuickSignInIntent.Clears);
    }

    [Fact]
    public async Task SetPinAsync_Change_ShowsChanged()
    {
        var pinRig = await CreatePinRigAsync(bound: true);
        var harness = new Harness(pinSignIn: pinRig.Service);
        await harness.ViewModel.InitializeAsync();

        var result = await harness.ViewModel.SetPinAsync("5678");

        Assert.IsType<PinEnableResult.Success>(result);
        Assert.Equal(1, pinRig.Api.RegisterChangeCalls);
        Assert.True(harness.ViewModel.PinCodeEnabled);
        Assert.Equal(PinSignInText.Changed, harness.ViewModel.PinStatus);
    }

    [Fact]
    public async Task SetPinEnabledAsync_SecondTapWhileBusy_StartsNothing()
    {
        var pinRig = await CreatePinRigAsync();
        var harness = new Harness(pinSignIn: pinRig.Service);
        await harness.ViewModel.InitializeAsync();
        var requests = 0;
        harness.ViewModel.PinSetupRequested += (_, _) => requests++;

        await harness.ViewModel.SetPinEnabledAsync(true);
        await harness.ViewModel.SetPinEnabledAsync(true);

        // Пока страница задания открыта, тумблер занят: второй экран поверх первого
        // не открывается и второй запрос не начинается.
        Assert.Equal(1, requests);
        Assert.True(harness.ViewModel.IsPinBusy);
        Assert.False(harness.ViewModel.CanTogglePin);
        Assert.Equal(PinSignInText.Saving, harness.ViewModel.PinStatus);
        Assert.Equal(0, pinRig.Api.RegisterCalls);
    }

    [Fact]
    public async Task ChangePasswordAsync_Success_ForgetsPinAndBiometricBindings()
    {
        var pinRig = await CreatePinRigAsync(bound: true);
        var harness = new Harness(pinSignIn: pinRig.Service);
        await harness.ViewModel.InitializeAsync();

        // Биометрия включается после «Безопасности»: при живом коде её RefreshAsync снял бы
        // её сам, и проверка «обе привязки забыты» ничего бы не доказала.
        harness.QuickSignInSettings.Settings = new QuickSignInSettings
        {
            Enabled = true,
            Email = UserEmail,
            DisplayName = "Ева Клиентова",
        };
        harness.QuickSignInStore.Sealed = new StoredTokens("bio-access", "bio-refresh");
        await harness.QuickSignIn.RefreshAsync();

        Assert.True(pinRig.Service.HasBinding);
        Assert.True(harness.QuickSignIn.HasSealedSession);
        var pinWrites = pinRig.PinSettings.Writes;
        var quickWrites = harness.QuickSignInSettings.Writes;

        harness.ViewModel.OpenPasswordFormCommand.Execute(null);
        harness.ViewModel.CurrentPassword = CurrentPassword;
        harness.ViewModel.NewPassword = NewPassword;
        harness.ViewModel.ConfirmPassword = NewPassword;

        var outcome = await harness.ViewModel.ChangePasswordAsync();

        // Сервер отозвал привязки в одной транзакции с refresh-токенами; локальная уборка
        // должна убрать обе, иначе карточка предложила бы мёртвый код и мёртвый блоб.
        Assert.Equal(PasswordChangeOutcome.Changed, outcome);
        Assert.False(pinRig.Service.HasBinding);
        Assert.Null(pinRig.Devices.Device);
        Assert.Equal(new PinSignInSettings(), pinRig.PinSettings.Settings);
        Assert.True(pinRig.PinSettings.Writes > pinWrites);
        Assert.False(harness.QuickSignIn.HasSealedSession);
        Assert.Null(harness.QuickSignInStore.Sealed);
        Assert.Equal(new QuickSignInSettings(), harness.QuickSignInSettings.Settings);
        Assert.True(harness.QuickSignInSettings.Writes > quickWrites);
        Assert.False(harness.ViewModel.PinCodeEnabled);
        Assert.False(harness.ViewModel.QuickSignInEnabled);
    }

    /// <summary>
    /// Стенд кода: его собственная сессия вошла, а привязка либо уже есть, либо ещё нет.
    /// </summary>
    /// <remarks>
    /// Регистрация кода требует сессии, поэтому сервис «Безопасности» получает вошедший стенд:
    /// иначе успешное включение было бы неотличимо от отказа.
    /// </remarks>
    private static async Task<PinSignInRig> CreatePinRigAsync(bool bound = false)
    {
        var rig = new PinSignInRig();
        await rig.SignInAsync();

        if (bound)
        {
            await rig.Service.EnableAsync("1234", UserEmail, "Ева Клиентова");
        }

        return rig;
    }

    private static async Task<Harness> CreateOpenedAsync(
        bool isEmailVerified = true,
        string current = "",
        string next = "",
        string confirm = "")
    {
        var harness = new Harness(isEmailVerified: isEmailVerified);

        await harness.ViewModel.InitializeAsync();

        harness.ViewModel.OpenPasswordFormCommand.Execute(null);
        harness.ViewModel.CurrentPassword = current;
        harness.ViewModel.NewPassword = next;
        harness.ViewModel.ConfirmPassword = confirm;

        return harness;
    }

    private static MyProfileResponse ProfileOf(bool isEmailVerified) =>
        new(
            Guid.CreateVersion7(),
            UserEmail,
            "Ева",
            "Клиентова",
            "+70000000003",
            null,
            UserRole.Customer,
            null,
            isEmailVerified,
            false,
            new DateTimeOffset(2026, 1, 10, 9, 0, 0, TimeSpan.Zero),
            null,
            false,
            PhotoModerationStatus.Approved,
            null,
            new DateTimeOffset(2026, 1, 10, 9, 0, 0, TimeSpan.Zero),
            TelegramUsername: null,
            IsTelegramUsernameVerified: false,
            MaxUsername: null);

    private static BarberSearchApiException ApiError(HttpStatusCode statusCode, string errorCode) =>
        new(statusCode, "Request failed.", [errorCode], new Dictionary<string, string[]>());

    /// <summary>
    /// Цикл с мгновенной паузой: секунды расписания в тесте не тратятся.
    /// </summary>
    private static AutoRetryLoop FastRetry() =>
        new(
            static (_, _) => Task.CompletedTask,
            [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)]);

    /// <summary>
    /// Цикл, у которого первая пауза проходит сразу, а вторая висит до остановки: так видно
    /// состояние между попытками, не ожидая реального времени.
    /// </summary>
    private static AutoRetryLoop StopAfterFirstAttemptRetry()
    {
        var waits = 0;

        return new AutoRetryLoop(
            (_, cancellationToken) => Interlocked.Increment(ref waits) == 1
                ? Task.CompletedTask
                : WaitForCancellationAsync(cancellationToken),
            [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)]);
    }

    /// <summary>
    /// Цикл, у которого первая пауза висит до остановки, а следующая ждёт внешнего сигнала:
    /// так видно и работу цикла до нажатия кнопки, и его перезапуск после неё, без таймеров.
    /// </summary>
    private static AutoRetryLoop StopThenGateRetry(Task restartGate)
    {
        var waits = 0;

        return new AutoRetryLoop(
            (_, cancellationToken) =>
            {
                var wait = Interlocked.Increment(ref waits);

                return wait == 1
                    ? WaitForCancellationAsync(cancellationToken)
                    : wait == 2
                        ? restartGate
                        : Task.CompletedTask;
            },
            [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)]);
    }

    /// <summary>
    /// Цикл, который висит на первой же паузе: проверяется остановка до всякой попытки.
    /// </summary>
    private static AutoRetryLoop HangingRetry() =>
        new(
            (_, cancellationToken) => WaitForCancellationAsync(cancellationToken),
            [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)]);

    /// <summary>
    /// Ожидание, которое заканчивается только отменой: Stop проверяется без таймеров.
    /// </summary>
    private static Task WaitForCancellationAsync(CancellationToken cancellationToken)
    {
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        cancellationToken.Register(() => pending.TrySetCanceled(cancellationToken));

        return pending.Task;
    }

    /// <summary>
    /// Собранный экран: сессия с парой, фальшивые клиенты и открытый ViewModel.
    /// </summary>
    private sealed class Harness
    {
        public Harness(
            bool withTokens = true,
            bool isEmailVerified = true,
            AutoRetryLoop? autoRetry = null,
            PinSignInService? pinSignIn = null)
        {
            Store = new FakeTokenStore
            {
                Tokens = withTokens ? new StoredTokens("access-1", "refresh-1") : null,
            };
            Session = new TokenSession(Store);

            QuickSignInStore = new FakeSealedTokenStore(QuickSignInSettings);
            QuickSignIn = new QuickSignInService(
                QuickSignInStore,
                QuickSignInSettings,
                Session,
                QuickSignInKeys);

            AccountApi.Profile = () => Task.FromResult(ProfileOf(isEmailVerified));

            ViewModel = new SecurityViewModel(
                AccountApi,
                AuthApi,
                Session,
                QuickSignIn,
                autoRetry,
                pinSignIn,
                QuickSignInIntent,
                telegramApi: TelegramApi);
        }

        public FakeQuickSignInIntentStore QuickSignInIntent { get; } = new();

        public FakeTokenStore Store { get; }

        public TokenSession Session { get; }

        public FakeQuickSignInSettingsStore QuickSignInSettings { get; } = new();

        public FakeSealedTokenStore QuickSignInStore { get; }

        public FakeSessionKeyProvider QuickSignInKeys { get; } = new();

        public QuickSignInService QuickSignIn { get; }

        public FakeAccountApi AccountApi { get; } = new();

        public FakeAuthApi AuthApi { get; } = new();

        public FakeClientTelegramApi TelegramApi { get; } = new();

        public SecurityViewModel ViewModel { get; }
    }

    /// <summary>
    /// Подменённый клиент привязки Telegram: экран только читает состояние.
    /// </summary>
    private sealed class FakeClientTelegramApi : IClientTelegramApi
    {
        public int StateCalls { get; private set; }

        public Func<CancellationToken, Task<TelegramLinkState>> State { get; set; } =
            static _ => Task.FromResult(new TelegramLinkState(false, null, true, true));

        public Task<TelegramLinkState> GetStateAsync(CancellationToken cancellationToken = default)
        {
            StateCalls++;

            return State(cancellationToken);
        }

        public Task<TelegramLinkResponse> CreateLinkAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран безопасности не проверяет выдачу кода Telegram.");

        public Task UnlinkAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран безопасности не проверяет отвязку Telegram.");
    }

    /// <summary>
    /// Подменённый клиент аккаунта: смена пароля и письмо подтверждения.
    /// </summary>
    private sealed class FakeAccountApi : IAccountApi
    {
        public int ProfileCalls { get; private set; }

        public int ChangePasswordCalls { get; private set; }

        public int VerificationCalls { get; private set; }

        public Func<Task<MyProfileResponse>> Profile { get; set; } = () => Task.FromResult(ProfileOf(true));

        public Func<Task> ChangePassword { get; set; } = () => Task.CompletedTask;

        public Func<Task> Verification { get; set; } = () => Task.CompletedTask;

        public Task<MeResponse> GetMeAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран безопасности не проверяет сессию через /auth/me.");

        public Task<MyProfileResponse> GetMyProfileAsync(CancellationToken cancellationToken = default)
        {
            ProfileCalls++;

            return Profile();
        }

        public Task UpdateProfileAsync(
            Guid userId,
            string firstName,
            string lastName,
            string? phoneNumber,
            string? avatarUrl,
            CancellationToken cancellationToken = default,
            DateTimeOffset? expectedUpdatedAt = null,
            string? telegramUsername = null,
             string? maxUsername = null) =>
            throw new NotSupportedException("Экран безопасности не сохраняет личные данные.");

        public Task ChangePasswordAsync(
            string currentPassword,
            string newPassword,
            CancellationToken cancellationToken = default)
        {
            ChangePasswordCalls++;

            return ChangePassword();
        }

        public Task RequestEmailChangeAsync(
            string newEmail,
            string currentPassword,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран безопасности не меняет email.");

        public Task RequestEmailVerificationAsync(CancellationToken cancellationToken = default)
        {
            VerificationCalls++;

            return Verification();
        }
    }

    /// <summary>
    /// Подменённый клиент входа: запоминает email и пароль повторного входа.
    /// </summary>
    private sealed class FakeAuthApi : IAuthApi
    {
        public Func<Task<TokenResponse>> Login { get; set; } =
            () => Task.FromResult(new TokenResponse("new-access-token", "Bearer", 900, "new-refresh-token", 1209600));

        public string? LastEmail { get; private set; }

        public string? LastPassword { get; private set; }

        public Task<Guid> RegisterAsync(
            RegisterRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран безопасности не регистрирует.");

        public Task RequestPasswordResetAsync(
            string email,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран безопасности не просит ссылку сброса.");

        public Task<TokenResponse> LoginAsync(
            string email,
            string password,
            CancellationToken cancellationToken = default)
        {
            LastEmail = email;
            LastPassword = password;

            return Login();
        }

        public Task<TokenResponse> RefreshAsync(
            string refreshToken,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран безопасности не продлевает пару.");

        public Task LogoutAsync(string? refreshToken, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Экран безопасности не выходит через /auth/logout.");
    }

    /// <summary>
    /// Подменённое хранилище пары.
    /// </summary>
    private sealed class FakeTokenStore : ITokenStore
    {
        public StoredTokens? Tokens { get; set; }

        public Task<StoredTokens?> ReadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Tokens);

        public Task SaveAsync(StoredTokens tokens, CancellationToken cancellationToken = default)
        {
            Tokens = tokens;

            return Task.CompletedTask;
        }

        public Task ClearAsync(CancellationToken cancellationToken = default)
        {
            Tokens = null;

            return Task.CompletedTask;
        }
    }
}
