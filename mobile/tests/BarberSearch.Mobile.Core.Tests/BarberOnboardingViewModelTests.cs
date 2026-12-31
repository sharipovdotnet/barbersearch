using System.Net;
using BarberSearch.Contracts.Addresses.SuggestCities;
using BarberSearch.Contracts.Auth.Login;
using BarberSearch.Contracts.BarberRequests.GetMyBarberRequest;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.BarberRequests;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.ViewModels;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки онбординга мастера: предзаполнение из одобренной заявки, создание профиля,
/// обязательное продление пары токенов, шаг салона и обе ветки сбоя продления.
/// </summary>
/// <remarks>
/// Пара токенов после <c>201</c> обновляется всегда: в старом access-токене ещё нет
/// <c>barber_profile_id</c>, и без продления кабинет остался бы «без профиля». Сбой продления
/// не повторяет создание профиля — <c>POST</c> уже прошёл.
/// </remarks>
public sealed class BarberOnboardingViewModelTests
{
    private const string RefreshFailedTitle = "Профиль создан, но сессия не обновилась";

    private const string ExpiredTitle = "Профиль создан, войдите снова";

    private const string LockedHintText = "Перенесено из заявки — изменить нельзя.";

    private const string ValidPhone = "+79991234567";

    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Подсказка города с подписью, отличной от имени: поле обязано взять <c>City</c>, а не
    /// <c>Display</c> — сервер сравнивает город салона точно.
    /// </summary>
    private static readonly CitySuggestionResponse MoscowSuggestion = new(
        "fias-msk",
        "г. Москва",
        "Москва",
        "Москва",
        "Россия",
        55.7558,
        37.6173);

    [Fact]
    public async Task InitializeAsync_WithoutRequest_ShowsEmptyFormWithRussianSelected()
    {
        var harness = new Harness();

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(1, harness.Requests.MineCalls);
        Assert.False(viewModel.IsLoading);
        Assert.True(viewModel.ShowForm);
        Assert.False(viewModel.ShowReadError);
        Assert.False(viewModel.IsSignInRequired);
        Assert.True(viewModel.IsFormEnabled);
        Assert.Equal("Создать профиль", viewModel.SubmitButtonText);
        Assert.Equal(string.Empty, viewModel.DisplayName);
        Assert.Equal(string.Empty, viewModel.PhoneNumber);
        Assert.Equal(string.Empty, viewModel.ExperienceYears);
        Assert.True(viewModel.Languages.Single(option => option.Language == Language.Ru).IsSelected);
        Assert.False(viewModel.IsPrefilled);
        Assert.False(viewModel.IsDisplayNameLocked);
        Assert.False(viewModel.IsPhoneLocked);
        Assert.Equal(string.Empty, viewModel.LockedHint);
    }

    [Fact]
    public async Task InitializeAsync_ApprovedRequest_PrefillsAndLocksFields()
    {
        var harness = new Harness();

        harness.Requests.Mine = _ => Task.FromResult(new MyBarberRequestResponse(
            BarberCabinetData.Request()));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowForm);
        Assert.Equal("Тимур Мастеров", viewModel.DisplayName);
        Assert.Equal("+79991234567", viewModel.PhoneNumber);
        Assert.Equal("8", viewModel.ExperienceYears);
        Assert.Equal("Стригу с 2014 года.", viewModel.Bio);
        Assert.True(viewModel.IsDisplayNameLocked);
        Assert.True(viewModel.IsPhoneLocked);
        Assert.True(viewModel.IsExperienceLocked);
        Assert.True(viewModel.IsBioLocked);
        Assert.True(viewModel.IsPrefilled);
        Assert.Equal(LockedHintText, viewModel.LockedHint);
    }

    [Fact]
    public async Task InitializeAsync_ApprovedRequestWithoutPhone_LeavesFieldEditableAndRequired()
    {
        var harness = new Harness();

        // Старая одобренная заявка: телефона в ней ещё не было, и профиль без него
        // сервер не создаст — поле остаётся пустым, доступным и обязательным.
        harness.Requests.Mine = _ => Task.FromResult(new MyBarberRequestResponse(
            BarberCabinetData.Request() with { PhoneNumber = null }));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowForm);
        Assert.Equal(string.Empty, viewModel.PhoneNumber);
        Assert.False(viewModel.IsPhoneLocked);

        // Имя из заявки уже стоит, поэтому отправка упирается именно в телефон.
        await viewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal("Укажите рабочий телефон.", viewModel.PhoneNumberError);
        Assert.True(viewModel.HasPhoneNumberError);
        Assert.Empty(harness.Profile.CreateRequests);
    }

    [Fact]
    public async Task InitializeAsync_NotApprovedRequest_DoesNotPrefill()
    {
        var harness = new Harness();

        harness.Requests.Mine = _ => Task.FromResult(new MyBarberRequestResponse(
            BarberCabinetData.Request(BarberRequestStatus.Pending)));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(string.Empty, viewModel.DisplayName);
        Assert.Equal(string.Empty, viewModel.ExperienceYears);
        Assert.False(viewModel.IsPrefilled);
        Assert.False(viewModel.IsDisplayNameLocked);
    }

    [Fact]
    public async Task InitializeAsync_Unauthorized_RequiresSignIn()
    {
        var harness = new Harness();

        harness.Requests.Mine = _ => Task.FromException<MyBarberRequestResponse>(
            BarberCabinetApiError.Create(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.IsSignInRequired);
        Assert.False(viewModel.ShowForm);
        Assert.False(viewModel.ShowReadError);
        Assert.Null(viewModel.ReadError);
        Assert.Equal(0, viewModel.ReadAutoRetry.Attempts);
    }

    [Fact]
    public async Task InitializeAsync_TransportFailure_RetriesUntilRequestIsRead()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = new Harness(readRetry: BarberCabinetRetry.Gated(gate.Task));
        var calls = 0;

        harness.Requests.Mine = _ =>
        {
            calls++;

            return calls == 1
                ? Task.FromException<MyBarberRequestResponse>(new HttpRequestException("offline"))
                : Task.FromResult(new MyBarberRequestResponse(BarberCabinetData.Request()));
        };

        harness.ViewModel.StartAutoRetry();

        await harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(
            "Нет связи с сервером. Проверьте подключение и повторите попытку.",
            viewModel.ReadError);
        Assert.True(viewModel.ShowReadError);

        gate.SetResult();

        await viewModel.ReadRetryCompletion;

        Assert.Equal(2, calls);
        Assert.Null(viewModel.ReadError);
        Assert.True(viewModel.ShowForm);
        Assert.Equal("Тимур Мастеров", viewModel.DisplayName);
    }

    [Fact]
    public async Task SubmitAsync_Valid_CreatesProfileRefreshesTokensAndShowsSalonStep()
    {
        var harness = new Harness();

        await harness.PrepareFormAsync();

        var viewModel = harness.ViewModel;

        viewModel.DisplayName = "  Тимур Мастеров  ";
        viewModel.PhoneNumber = "  +79991234567  ";
        viewModel.ExperienceYears = " 8 ";
        viewModel.Bio = "  Стригу с 2014 года.  ";

        await viewModel.SubmitCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Profile.CreateRequests);

        Assert.Equal("Тимур Мастеров", request.DisplayName);
        Assert.Equal("+79991234567", request.PhoneNumber);
        Assert.Equal(8, request.YearsOfExperience);
        Assert.Equal("Стригу с 2014 года.", request.Bio);
        Assert.Equal([Language.Ru], request.Languages);

        // Сразу после создания пара обязательна: иначе в токене нет barber_profile_id.
        Assert.Equal(["old-refresh"], harness.Auth.RefreshRequests);
        Assert.Equal("new-access", harness.Session.AccessToken);
        Assert.Equal("new-refresh", harness.Store.Tokens?.RefreshToken);

        Assert.True(viewModel.HasCreatedProfile);
        Assert.True(viewModel.IsSalonStep);
        Assert.False(viewModel.IsRefreshingSession);
        Assert.False(viewModel.ShowForm);
        Assert.Equal("Добавьте место приёма", viewModel.SalonStepTitle);
        Assert.True(viewModel.IsFormEnabled == false);
    }

    [Fact]
    public async Task SubmitAsync_TelegramUsername_SendsCanonicalValue()
    {
        var harness = new Harness();

        await harness.PrepareFormAsync();

        var viewModel = harness.ViewModel;

        viewModel.DisplayName = "Тимур Мастеров";
        viewModel.ExperienceYears = "8";
        viewModel.TelegramUsername = "  @Ivan_Barber  ";

        await viewModel.SubmitCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Profile.CreateRequests);

        Assert.Equal("ivan_barber", request.TelegramUsername);
    }

    [Fact]
    public async Task SubmitAsync_EmptyTelegramUsername_SendsNull()
    {
        var harness = new Harness();

        await harness.PrepareFormAsync();

        var viewModel = harness.ViewModel;

        viewModel.DisplayName = "Тимур Мастеров";
        viewModel.ExperienceYears = "8";

        await viewModel.SubmitCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Profile.CreateRequests);

        Assert.Null(request.TelegramUsername);
    }

    [Theory]
    [InlineData("ivan")]
    [InlineData("иван_барбер")]
    [InlineData("ivan-barber")]
    public async Task SubmitAsync_InvalidTelegramUsername_ShowsFieldErrorWithoutRequest(
        string value)
    {
        var harness = new Harness();

        await harness.PrepareFormAsync();

        var viewModel = harness.ViewModel;

        viewModel.DisplayName = "Тимур Мастеров";
        viewModel.ExperienceYears = "8";
        viewModel.TelegramUsername = value;

        await viewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(
            "Имя пользователя Telegram — от 5 до 32 латинских букв, цифр и подчёркивания.",
            viewModel.TelegramUsernameError);
        Assert.True(viewModel.HasTelegramUsernameError);
        Assert.Empty(harness.Profile.CreateRequests);
    }

    [Fact]
    public async Task SubmitAsync_ServerTelegramCode_LandsOnTelegramField()
    {
        var harness = new Harness();

        await harness.PrepareFormAsync();

        harness.Profile.Create = _ => Task.FromException<Guid>(
            BarberCabinetApiError.Create(
                HttpStatusCode.BadRequest,
                "barberProfile.telegramUsername"));

        var viewModel = harness.ViewModel;

        viewModel.DisplayName = "Тимур Мастеров";
        viewModel.ExperienceYears = "8";

        await viewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(
            "Имя пользователя Telegram — от 5 до 32 латинских букв, цифр и подчёркивания.",
            viewModel.TelegramUsernameError);
        Assert.True(viewModel.HasTelegramUsernameError);
        Assert.Null(viewModel.FormError);
    }

    [Fact]
    public async Task SubmitAsync_MaxUsername_SendsCanonicalValue()
    {
        var harness = new Harness();

        await harness.PrepareFormAsync();

        var viewModel = harness.ViewModel;

        viewModel.DisplayName = "Тимур Мастеров";
        viewModel.ExperienceYears = "8";
        viewModel.MaxUsername = "  @Ivan_Max  ";

        await viewModel.SubmitCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Profile.CreateRequests);

        Assert.Equal("ivan_max", request.MaxUsername);
    }

    [Fact]
    public async Task SubmitAsync_EmptyMaxUsername_SendsNull()
    {
        var harness = new Harness();

        await harness.PrepareFormAsync();

        var viewModel = harness.ViewModel;

        viewModel.DisplayName = "Тимур Мастеров";
        viewModel.ExperienceYears = "8";

        await viewModel.SubmitCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Profile.CreateRequests);

        Assert.Null(request.MaxUsername);
    }

    [Theory]
    [InlineData("ivan")]
    [InlineData("иван_макс")]
    [InlineData("ivan-max")]
    public async Task SubmitAsync_InvalidMaxUsername_ShowsFieldErrorWithoutRequest(
        string value)
    {
        var harness = new Harness();

        await harness.PrepareFormAsync();

        var viewModel = harness.ViewModel;

        viewModel.DisplayName = "Тимур Мастеров";
        viewModel.ExperienceYears = "8";
        viewModel.MaxUsername = value;

        await viewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(
            "Имя пользователя Max — от 5 до 32 латинских букв, цифр и подчёркивания.",
            viewModel.MaxUsernameError);
        Assert.True(viewModel.HasMaxUsernameError);
        Assert.Empty(harness.Profile.CreateRequests);
    }

    [Fact]
    public async Task SubmitAsync_ServerMaxCode_LandsOnMaxField()
    {
        var harness = new Harness();

        await harness.PrepareFormAsync();

        harness.Profile.Create = _ => Task.FromException<Guid>(
            BarberCabinetApiError.Create(
                HttpStatusCode.BadRequest,
                "barberProfile.maxUsername"));

        var viewModel = harness.ViewModel;

        viewModel.DisplayName = "Тимур Мастеров";
        viewModel.ExperienceYears = "8";

        await viewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(
            "Имя пользователя Max — от 5 до 32 латинских букв, цифр и подчёркивания.",
            viewModel.MaxUsernameError);
        Assert.True(viewModel.HasMaxUsernameError);
        Assert.Null(viewModel.FormError);
    }

    [Fact]
    public async Task SubmitAsync_InvalidPhone_ShowsFieldErrorWithoutRequest()
    {
        var harness = new Harness();

        await harness.PrepareFormAsync();

        var viewModel = harness.ViewModel;

        viewModel.DisplayName = "Тимур";
        viewModel.ExperienceYears = "8";
        viewModel.PhoneNumber = "+7";

        await viewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(
            "Телефон — российский мобильный в формате +7 999 123-45-67.",
            viewModel.PhoneNumberError);
        Assert.True(viewModel.HasPhoneNumberError);
        Assert.Empty(harness.Profile.CreateRequests);
    }

    [Fact]
    public async Task SubmitAsync_ServerPhoneCode_LandsOnPhoneField()
    {
        var harness = new Harness();

        await harness.PrepareFormAsync();

        harness.Profile.Create = _ => Task.FromException<Guid>(
            BarberCabinetApiError.Create(
                HttpStatusCode.BadRequest,
                "barberProfile.phoneNumber"));

        var viewModel = harness.ViewModel;

        viewModel.DisplayName = "Тимур";
        viewModel.ExperienceYears = "8";

        await viewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(
            "Телефон — российский мобильный в формате +7 999 123-45-67.",
            viewModel.PhoneNumberError);
        Assert.True(viewModel.HasPhoneNumberError);
        Assert.Null(viewModel.FormError);
    }

    [Fact]
    public async Task SubmitAsync_RefreshFailure_ShowsRetryStateWithoutRecreatingProfile()
    {
        var harness = new Harness();
        var sessionEnded = 0;

        harness.Session.SessionEnded += (_, _) => Interlocked.Increment(ref sessionEnded);

        await harness.PrepareFormAsync();

        harness.Auth.Refresh = _ => Task.FromException<TokenResponse>(
            new HttpRequestException("offline"));

        var viewModel = harness.ViewModel;

        viewModel.DisplayName = "Тимур";
        viewModel.ExperienceYears = "8";

        await viewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Single(harness.Profile.CreateRequests);
        Assert.True(viewModel.IsSessionRefreshFailed);
        Assert.True(viewModel.ShowSessionState);
        Assert.Equal(RefreshFailedTitle, viewModel.SessionStateTitle);
        Assert.StartsWith("Повторять форму не нужно", viewModel.SessionStateDescription, StringComparison.Ordinal);
        Assert.True(viewModel.CanRetrySession);
        Assert.False(viewModel.ShowForm);
        Assert.False(viewModel.IsSessionExpired);
        Assert.True(viewModel.HasCreatedProfile);

        // Временный сбой не стирает пару: следующий запрос сможет обменять её снова.
        Assert.Equal(0, sessionEnded);
        Assert.True(harness.Session.IsAuthenticated);
        Assert.Equal("old-access", harness.Session.AccessToken);
        Assert.Equal("old-refresh", harness.Session.RefreshToken);
        Assert.Equal("old-refresh", harness.Store.Tokens?.RefreshToken);
        Assert.Single(harness.Auth.RefreshRequests);
    }

    [Fact]
    public async Task RetrySession_AfterTemporaryFailure_OpensSalonStep()
    {
        var harness = new Harness();
        var sessionEnded = 0;

        harness.Session.SessionEnded += (_, _) => Interlocked.Increment(ref sessionEnded);

        await harness.PrepareFormAsync();

        harness.Auth.Refresh = _ => Task.FromException<TokenResponse>(
            new HttpRequestException("offline"));

        var viewModel = harness.ViewModel;

        viewModel.DisplayName = "Тимур";
        viewModel.ExperienceYears = "8";

        await viewModel.SubmitCommand.ExecuteAsync(null);

        harness.Auth.Refresh = _ => Task.FromResult(BarberCabinetData.Tokens());

        await viewModel.RetrySessionCommand.ExecuteAsync(null);

        Assert.False(viewModel.IsSessionRefreshFailed);
        Assert.False(viewModel.IsSessionExpired);
        Assert.True(viewModel.IsSalonStep);
        Assert.False(viewModel.CanRetrySession);
        Assert.Equal(2, harness.Auth.RefreshRequests.Count);
        Assert.Single(harness.Profile.CreateRequests);

        // Финальный токен — результат успешного повторного обмена, а не первого сбоя.
        Assert.Equal(0, sessionEnded);
        Assert.Equal("new-access", harness.Session.AccessToken);
        Assert.Equal("new-refresh", harness.Session.RefreshToken);
        Assert.Equal("new-refresh", harness.Store.Tokens?.RefreshToken);
        Assert.Equal(["old-refresh", "old-refresh"], harness.Auth.RefreshRequests);
    }

    [Theory]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(503)]
    public async Task SubmitAsync_TemporaryRefreshFailure_KeepsSessionAndRetrySucceeds(int statusCode)
    {
        var harness = new Harness();
        var sessionEnded = 0;

        harness.Session.SessionEnded += (_, _) => Interlocked.Increment(ref sessionEnded);

        await harness.PrepareFormAsync();

        harness.Auth.Refresh = _ => Task.FromException<TokenResponse>(
            new BarberSearchApiException(
                (HttpStatusCode)statusCode,
                "Request failed.",
                [],
                new Dictionary<string, string[]>()));

        var viewModel = harness.ViewModel;

        viewModel.DisplayName = "Тимур";
        viewModel.ExperienceYears = "8";

        await viewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Single(harness.Profile.CreateRequests);
        Assert.True(viewModel.IsSessionRefreshFailed);
        Assert.False(viewModel.IsSessionExpired);
        Assert.True(viewModel.CanRetrySession);
        Assert.Equal(0, sessionEnded);
        Assert.True(harness.Session.IsAuthenticated);
        Assert.Equal("old-access", harness.Session.AccessToken);
        Assert.Equal("old-refresh", harness.Session.RefreshToken);
        Assert.Equal("old-refresh", harness.Store.Tokens?.RefreshToken);

        // После временной ошибки повтор идёт через тот же обмен и приносит собственную пару.
        harness.Auth.Refresh = _ => Task.FromResult(
            BarberCabinetData.Tokens("retry-access", "retry-refresh"));

        await viewModel.RetrySessionCommand.ExecuteAsync(null);

        Assert.False(viewModel.IsSessionRefreshFailed);
        Assert.False(viewModel.IsSessionExpired);
        Assert.True(viewModel.IsSalonStep);
        Assert.Equal(0, sessionEnded);
        Assert.Equal("retry-access", harness.Session.AccessToken);
        Assert.Equal("retry-refresh", harness.Session.RefreshToken);
        Assert.Equal("retry-refresh", harness.Store.Tokens?.RefreshToken);
        Assert.Equal(["old-refresh", "old-refresh"], harness.Auth.RefreshRequests);
        Assert.Equal(1, harness.Auth.MaxConcurrentRefreshCalls);
        Assert.Single(harness.Profile.CreateRequests);
    }

    [Fact]
    public async Task SubmitAsync_RefreshUnauthorized_ShowsSignInState()
    {
        var harness = new Harness();
        var sessionEnded = 0;

        harness.Session.SessionEnded += (_, _) => Interlocked.Increment(ref sessionEnded);

        await harness.PrepareFormAsync();

        harness.Auth.Refresh = _ => Task.FromException<TokenResponse>(
            BarberCabinetApiError.Create(HttpStatusCode.Unauthorized, "auth.refresh.reused"));

        var viewModel = harness.ViewModel;

        viewModel.DisplayName = "Тимур";
        viewModel.ExperienceYears = "8";

        await viewModel.SubmitCommand.ExecuteAsync(null);

        Assert.True(viewModel.IsSessionExpired);
        Assert.Equal(ExpiredTitle, viewModel.SessionStateTitle);
        Assert.False(viewModel.CanRetrySession);
        Assert.False(viewModel.ShowForm);
        Assert.False(viewModel.IsSessionRefreshFailed);
        Assert.Single(harness.Profile.CreateRequests);

        // 401 от refresh завершает сессию один раз: пара и хранилище очищены, профиль
        // повторно не создаётся.
        Assert.Equal(1, sessionEnded);
        Assert.False(harness.Session.IsAuthenticated);
        Assert.Null(harness.Session.AccessToken);
        Assert.Null(harness.Session.RefreshToken);
        Assert.Null(harness.Store.Tokens);
        Assert.Single(harness.Auth.RefreshRequests);
    }

    [Fact]
    public async Task SubmitAsync_WhenHandlerRefreshIsInFlight_WaitsAndPerformsOwnSequentialExchange()
    {
        var firstRefreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstRefresh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = new Harness();
        var sessionEnded = 0;

        harness.Session.SessionEnded += (_, _) => Interlocked.Increment(ref sessionEnded);

        await harness.PrepareFormAsync();

        harness.Auth.Refresh = async refreshToken =>
        {
            if (refreshToken == "old-refresh")
            {
                firstRefreshStarted.TrySetResult();
                await releaseFirstRefresh.Task.ConfigureAwait(false);

                return BarberCabinetData.Tokens("handler-access", "handler-refresh");
            }

            return BarberCabinetData.Tokens("onboarding-access", "onboarding-refresh");
        };

        var terminal = new ScriptedHandler(request =>
            request.Headers.Authorization?.Parameter == "old-access"
                ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                : new HttpResponseMessage(HttpStatusCode.OK));

        using var client = CreateHandlerClient(harness, terminal);

        // Обработчик получает 401 со старым access-токеном и держит общий обмен на затворе.
        var handlerRequest = client.GetAsync("api/auth/me");

        await firstRefreshStarted.Task.WaitAsync(TestTimeout);

        var viewModel = harness.ViewModel;

        viewModel.DisplayName = "Тимур";
        viewModel.ExperienceYears = "8";

        // Профиль создаётся (201), а обязательный обмен онбординга не стартует параллельно:
        // он ждёт уже идущий обмен обработчика.
        var submit = viewModel.SubmitCommand.ExecuteAsync(null);

        try
        {
            Assert.True(viewModel.IsRefreshingSession);
            Assert.Equal(["old-refresh"], harness.Auth.RefreshRequests);
            Assert.Equal(1, harness.Auth.ActiveRefreshCalls);
            Assert.Equal(1, harness.Auth.MaxConcurrentRefreshCalls);

            releaseFirstRefresh.SetResult();

            using var handlerResponse = await handlerRequest.WaitAsync(TestTimeout);

            await submit.WaitAsync(TestTimeout);

            Assert.Equal(HttpStatusCode.OK, handlerResponse.StatusCode);

            // Обмены последовательные: обработчик предъявил старую пару, онбординг — уже
            // ротированную им. Финальный токен — результат собственного обмена онбординга.
            Assert.Equal(["old-refresh", "handler-refresh"], harness.Auth.RefreshRequests);
            Assert.Equal(1, harness.Auth.MaxConcurrentRefreshCalls);
            Assert.Equal(0, harness.Auth.ActiveRefreshCalls);
            Assert.All(
                harness.Auth.RefreshCancellationTokens,
                token => Assert.Equal(CancellationToken.None, token));
            Assert.Equal("onboarding-access", harness.Session.AccessToken);
            Assert.Equal("onboarding-refresh", harness.Session.RefreshToken);
            Assert.Equal("onboarding-refresh", harness.Store.Tokens?.RefreshToken);

            Assert.True(viewModel.HasCreatedProfile);
            Assert.True(viewModel.IsSalonStep);
            Assert.False(viewModel.IsRefreshingSession);
            Assert.False(viewModel.IsSessionExpired);
            Assert.False(viewModel.IsSessionRefreshFailed);
            Assert.Equal(0, sessionEnded);
            Assert.Single(harness.Profile.CreateRequests);
        }
        finally
        {
            // Неудачная проверка не должна оставлять обмен навсегда висеть на затворе.
            releaseFirstRefresh.TrySetResult();
        }
    }

    [Fact]
    public async Task SubmitAsync_AfterCompletedHandlerRefresh_StillPerformsOwnExchange()
    {
        var harness = new Harness();
        var sessionEnded = 0;

        harness.Session.SessionEnded += (_, _) => Interlocked.Increment(ref sessionEnded);

        await harness.PrepareFormAsync();

        harness.Auth.Refresh = refreshToken => Task.FromResult(refreshToken == "old-refresh"
            ? BarberCabinetData.Tokens("handler-access", "handler-refresh")
            : BarberCabinetData.Tokens("onboarding-access", "onboarding-refresh"));

        var terminal = new ScriptedHandler(request =>
            request.Headers.Authorization?.Parameter == "old-access"
                ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                : new HttpResponseMessage(HttpStatusCode.OK));

        using var client = CreateHandlerClient(harness, terminal);

        using (var handlerResponse = await client.GetAsync("api/auth/me").WaitAsync(TestTimeout))
        {
            Assert.Equal(HttpStatusCode.OK, handlerResponse.StatusCode);
        }

        // Обмен обработчика уже завершён до создания профиля.
        Assert.Equal(["old-refresh"], harness.Auth.RefreshRequests);
        Assert.Equal("handler-access", harness.Session.AccessToken);

        var viewModel = harness.ViewModel;

        viewModel.DisplayName = "Тимур";
        viewModel.ExperienceYears = "8";

        await viewModel.SubmitCommand.ExecuteAsync(null);

        // Чужой успешный обмен не поглощает обязательный обмен онбординга: тот идёт
        // следом и приносит собственный токен.
        Assert.Equal(["old-refresh", "handler-refresh"], harness.Auth.RefreshRequests);
        Assert.Equal("onboarding-access", harness.Session.AccessToken);
        Assert.Equal("onboarding-refresh", harness.Session.RefreshToken);
        Assert.Equal("onboarding-refresh", harness.Store.Tokens?.RefreshToken);
        Assert.Equal(1, harness.Auth.MaxConcurrentRefreshCalls);
        Assert.Equal(0, sessionEnded);
        Assert.True(viewModel.HasCreatedProfile);
        Assert.True(viewModel.IsSalonStep);
        Assert.False(viewModel.IsRefreshingSession);
        Assert.Single(harness.Profile.CreateRequests);
    }

    [Fact]
    public async Task SubmitAsync_AlreadyExists_CountsAsSuccessAndRequestsCabinet()
    {
        var harness = new Harness();
        var requested = 0;

        await harness.PrepareFormAsync();

        harness.Profile.Create = _ => Task.FromException<Guid>(
            BarberCabinetApiError.Create(
                HttpStatusCode.Conflict,
                "barberProfile.create.alreadyExists"));

        var viewModel = harness.ViewModel;

        viewModel.CabinetRequested += (_, _) => requested++;
        viewModel.DisplayName = "Тимур";
        viewModel.ExperienceYears = "8";

        await viewModel.SubmitCommand.ExecuteAsync(null);

        Assert.Equal(1, requested);
        Assert.True(viewModel.HasCreatedProfile);
        Assert.False(viewModel.IsSalonStep);
        Assert.Null(viewModel.FormError);
        Assert.Null(viewModel.DisplayNameError);

        // Профиль уже существует: создавать его заново нельзя, но пару всё равно обновляем.
        Assert.Single(harness.Auth.RefreshRequests);
    }

    [Fact]
    public async Task SalonStep_SearchAndAdd_AttachesFirstSalonAsPrimary()
    {
        var harness = new Harness();

        await harness.ReachSalonStepAsync();

        var viewModel = harness.ViewModel;

        viewModel.CatalogQuery = "Ha";

        await viewModel.CatalogOperation;

        Assert.True(viewModel.ShowCatalogResults);

        viewModel.SelectedCatalogSalon = viewModel.Catalog[0];

        Assert.True(viewModel.CanAddSalon);

        await viewModel.AddSalonCommand.ExecuteAsync(null);

        var attach = Assert.Single(harness.Profile.SalonAttaches);

        Assert.Equal(BarberCabinetData.CreatedProfileId, attach.ProfileId);
        Assert.Equal(BarberCabinetFixtures.OtherSalonId, attach.SalonId);
        Assert.True(attach.IsPrimary);
        Assert.True(viewModel.SalonAdded);
        Assert.Equal("Салон добавлен.", viewModel.SalonAddedText);
        Assert.Null(viewModel.SelectedCatalogSalon);
        Assert.Empty(viewModel.Catalog);
        Assert.False(viewModel.CanAddSalon);
    }

    [Fact]
    public async Task GoToCabinet_AfterSalonStep_RaisesCabinetRequested()
    {
        var harness = new Harness();
        var requested = 0;

        await harness.ReachSalonStepAsync();

        harness.ViewModel.CabinetRequested += (_, _) => requested++;

        harness.ViewModel.GoToCabinetCommand.Execute(null);

        Assert.Equal(1, requested);
    }

    [Fact]
    public async Task SalonStep_CityTyping_TwoCharacters_QueriesSuggestionsAndOpensList()
    {
        var harness = new Harness();

        await harness.ReachSalonStepAsync();

        harness.Search.CitySuggestions = _ => Task.FromResult<IReadOnlyList<CitySuggestionResponse>>(
            [MoscowSuggestion]);

        var viewModel = harness.ViewModel;

        viewModel.CatalogCity = "  Мо  ";

        await viewModel.CityQueryCompletion;

        // В запрос уходит очищенная строка: пробелы по краям не должны ломать подсказки.
        Assert.Equal("Мо", Assert.Single(harness.Search.CityQueries));
        Assert.True(viewModel.CitySuggestions.IsVisible);
        Assert.Equal(
            MoscowSuggestion.Display,
            Assert.Single(viewModel.CitySuggestions.Items).Display);
    }

    [Fact]
    public async Task SalonStep_CityTyping_OneCharacter_ClosesListWithoutRequest()
    {
        var harness = new Harness();

        await harness.ReachSalonStepAsync();

        harness.Search.CitySuggestions = _ => Task.FromResult<IReadOnlyList<CitySuggestionResponse>>(
            [MoscowSuggestion]);

        var viewModel = harness.ViewModel;

        viewModel.CatalogCity = "Мо";

        await viewModel.CityQueryCompletion;

        Assert.True(viewModel.CitySuggestions.IsVisible);

        viewModel.CatalogCity = "М";

        await viewModel.CityQueryCompletion;

        // Одна буква — уже не запрос: сервер ответил бы 400, а список закрывается.
        Assert.Equal("Мо", Assert.Single(harness.Search.CityQueries));
        Assert.False(viewModel.CitySuggestions.IsVisible);
        Assert.Empty(viewModel.CitySuggestions.Items);
    }

    [Fact]
    public async Task UseCitySuggestion_WritesBareCityAndClosesList()
    {
        var harness = new Harness();

        await harness.ReachSalonStepAsync();

        harness.Search.CitySuggestions = _ => Task.FromResult<IReadOnlyList<CitySuggestionResponse>>(
            [MoscowSuggestion]);

        var viewModel = harness.ViewModel;

        viewModel.CatalogCity = "Мо";

        await viewModel.CityQueryCompletion;

        Assert.True(viewModel.CitySuggestions.IsVisible);

        viewModel.UseCitySuggestionCommand.Execute(MoscowSuggestion);

        // В поле — голое имя города, а не подпись строки: сервер сравнивает Salon.City точно.
        Assert.Equal("Москва", viewModel.CatalogCity);
        Assert.NotEqual(MoscowSuggestion.Display, viewModel.CatalogCity);
        Assert.False(viewModel.CitySuggestions.IsVisible);
        Assert.Empty(viewModel.CitySuggestions.Items);

        await viewModel.CityQueryCompletion;

        // Выбор запоминается до подстановки: для «Москва» нового запроса нет и список не оживает.
        Assert.Equal("Мо", Assert.Single(harness.Search.CityQueries));
        Assert.False(viewModel.CitySuggestions.IsVisible);
    }

    [Fact]
    public async Task CitySuggestions_Failure_StaysSilentAndCatalogStillWorks()
    {
        var harness = new Harness();

        await harness.ReachSalonStepAsync();

        harness.Search.CitySuggestions = _ => Task.FromException<IReadOnlyList<CitySuggestionResponse>>(
            new HttpRequestException("refused"));

        var viewModel = harness.ViewModel;

        viewModel.CatalogCity = "Мо";

        await viewModel.CityQueryCompletion;

        // Подсказки — улучшение ввода: отказ не показывает ошибку и не мешает каталогу.
        Assert.False(viewModel.CitySuggestions.IsVisible);
        Assert.Empty(viewModel.CitySuggestions.Items);
        Assert.Null(viewModel.CatalogError);

        viewModel.CatalogQuery = "Ha";

        await viewModel.CatalogOperation;

        Assert.True(viewModel.ShowCatalogResults);
        Assert.Null(viewModel.CatalogError);

        viewModel.SelectedCatalogSalon = viewModel.Catalog[0];

        await viewModel.AddSalonCommand.ExecuteAsync(null);

        Assert.True(viewModel.SalonAdded);
        Assert.Single(harness.Profile.SalonAttaches);
    }

    [Fact]
    public async Task AddSalon_ClosesCitySuggestions()
    {
        var harness = new Harness();

        await harness.ReachSalonStepAsync();

        harness.Search.CitySuggestions = _ => Task.FromResult<IReadOnlyList<CitySuggestionResponse>>(
            [MoscowSuggestion]);

        var viewModel = harness.ViewModel;

        viewModel.CatalogCity = "Мо";

        await viewModel.CityQueryCompletion;

        Assert.True(viewModel.CitySuggestions.IsVisible);

        viewModel.CatalogQuery = "Ha";

        await viewModel.CatalogOperation;

        viewModel.SelectedCatalogSalon = viewModel.Catalog[0];

        await viewModel.AddSalonCommand.ExecuteAsync(null);

        // Салон привязан: открытый список подсказок не должен оставаться на шаге.
        Assert.True(viewModel.SalonAdded);
        Assert.False(viewModel.CitySuggestions.IsVisible);
        Assert.Empty(viewModel.CitySuggestions.Items);
    }

    [Fact]
    public async Task StopAutoRetry_ClosesCitySuggestions()
    {
        var harness = new Harness();

        await harness.ReachSalonStepAsync();

        harness.Search.CitySuggestions = _ => Task.FromResult<IReadOnlyList<CitySuggestionResponse>>(
            [MoscowSuggestion]);

        var viewModel = harness.ViewModel;

        viewModel.CatalogCity = "Мо";

        await viewModel.CityQueryCompletion;

        Assert.True(viewModel.CitySuggestions.IsVisible);

        viewModel.StopAutoRetry();

        // Уход со страницы закрывает список вместе с фоновыми чтениями.
        Assert.False(viewModel.CitySuggestions.IsVisible);
        Assert.Empty(viewModel.CitySuggestions.Items);
    }

    /// <summary>
    /// Собирает настоящую цепочку <see cref="HttpClient"/> → <see cref="AuthenticatedHttpHandler"/>
    /// → сценарный последний обработчик поверх сессии и координатора онбординга.
    /// </summary>
    /// <param name="harness">Онбординг с сессией и общим координатором.</param>
    /// <param name="terminal">Последний обработчик, отвечающий по сценарию.</param>
    /// <returns>Клиент с тем же координатором, что и у онбординга.</returns>
    private static HttpClient CreateHandlerClient(Harness harness, HttpMessageHandler terminal)
    {
        var handler = new AuthenticatedHttpHandler(harness.Coordinator, harness.Session)
        {
            InnerHandler = terminal,
        };

        return new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5243/") };
    }

    /// <summary>
    /// Последний обработчик цепочки: отвечает по сценарию теста.
    /// </summary>
    /// <param name="respond">Ответ на отправленный запрос.</param>
    private sealed class ScriptedHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    /// <summary>
    /// Собранный онбординг: подменённые клиенты, сессия с парой и пауза каталога.
    /// </summary>
    private sealed class Harness
    {
        public Harness(
            Func<TimeSpan, CancellationToken, Task>? delay = null,
            AutoRetryLoop? readRetry = null,
            AutoRetryLoop? catalogRetry = null)
        {
            Store.Tokens = new StoredTokens("old-access", "old-refresh");
            Session = new TokenSession(Store);
            Coordinator = new TokenRefreshCoordinator(Auth, Session);
            CitySuggestions = new CitySuggestions(Search, static (_, _) => Task.CompletedTask);

            ViewModel = new BarberOnboardingViewModel(
                Profile,
                Requests,
                Session,
                Coordinator,
                Search,
                CitySuggestions,
                delay ?? (static (_, _) => Task.CompletedTask),
                readRetry,
                catalogRetry);
        }

        public FakeBarberProfileApi Profile { get; } = new();

        public FakeBarberRequestsApi Requests { get; } = new();

        public FakeAuthApi Auth { get; } = new();

        public FakeBarberSearchApi Search { get; } = new();

        public CitySuggestions CitySuggestions { get; }

        public FakeTokenStore Store { get; } = new();

        public TokenSession Session { get; }

        public TokenRefreshCoordinator Coordinator { get; }

        public BarberOnboardingViewModel ViewModel { get; }

        /// <summary>
        /// Читает заявку и заполняет форму минимально верными значениями.
        /// </summary>
        /// <returns>Задача подготовки.</returns>
        public async Task PrepareFormAsync()
        {
            await ViewModel.InitializeAsync();

            // Заявки по умолчанию нет, поэтому телефон вводится как в пустой форме:
            // без него сервер профиль не создаст.
            ViewModel.PhoneNumber = ValidPhone;
        }

        /// <summary>
        /// Создаёт профиль и доходит до шага «Добавьте место приёма».
        /// </summary>
        /// <returns>Задача подготовки.</returns>
        public async Task ReachSalonStepAsync()
        {
            await ViewModel.InitializeAsync();

            ViewModel.DisplayName = "Тимур Мастеров";
            ViewModel.ExperienceYears = "8";
            ViewModel.PhoneNumber = ValidPhone;

            await ViewModel.SubmitCommand.ExecuteAsync(null);
        }
    }
}
