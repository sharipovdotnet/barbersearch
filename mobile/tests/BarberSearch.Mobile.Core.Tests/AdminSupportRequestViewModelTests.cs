using System.Net;
using BarberSearch.Contracts.Common;
using BarberSearch.Contracts.SupportRequests.Admin;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Domain.Users;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Admin;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.ViewModels.Admin;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки карточки обращения в поддержку: чтение, тихое обновление по таймеру страницы,
/// отметка прочтения, ответ, закрытие и переоткрытие.
/// </summary>
/// <remarks>
/// Карточка повторяет веб (<c>support-detail.tsx</c>): шапка, переписка, контекст клиента,
/// шаблоны ответа и объявления. Проверяется, что тихий опрос не трогает черновик и
/// раскрытый контекст, запоздавшие ответы отбрасываются поколениями, а ключ идемпотентности
/// переиспользуется только после повторяемых сбоев.
/// </remarks>
public sealed class AdminSupportRequestViewModelTests
{
    private static readonly Guid RequestId = Guid.Parse("9e500000-0000-4000-8000-0000000000a1");
    private static readonly Guid OtherRequestId = Guid.Parse("9e500000-0000-4000-8000-0000000000a2");
    private static readonly Guid CustomerId = Guid.Parse("9e500000-0000-4000-8000-0000000000b1");
    private static readonly Guid MessageId = Guid.Parse("9e500000-0000-4000-8000-0000000000c1");
    private static readonly Guid OperatorMessageId = Guid.Parse("9e500000-0000-4000-8000-0000000000c2");
    private static readonly Guid AuthorId = Guid.Parse("9e500000-0000-4000-8000-0000000000d1");
    private static readonly Guid BookingId = Guid.Parse("9e500000-0000-4000-8000-0000000000e1");

    private static readonly DateTimeOffset Now =
        new(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset CreatedAt =
        new(2026, 11, 15, 10, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset LastMessageAt =
        new(2026, 11, 19, 18, 30, 0, TimeSpan.Zero);

    private const string NetworkText =
        "Нет связи с сервером. Проверьте подключение и повторите попытку.";

    private const string TooManyText =
        "Слишком много запросов. Подождите минуту и повторите.";

    private const string SendFailedText =
        "Не удалось отправить ответ. Попробуйте ещё раз.";

    [Fact]
    public async Task InitializeAsync_WithoutId_DoesNothing()
    {
        var harness = new Harness();

        await harness.ViewModel.InitializeAsync();
        await harness.ViewModel.AutoRefreshAsync();
        await harness.ViewModel.RetryReadCommand.ExecuteAsync(null);

        Assert.Equal(0, harness.Api.GetCalls);
        Assert.False(harness.ViewModel.ShowContent);
        Assert.True(harness.ViewModel.ShowLoading);
    }

    [Fact]
    public async Task InitializeAsync_FirstLoad_ShowsLoadingThenContent()
    {
        var harness = new Harness();
        var pending = new TaskCompletionSource<AdminSupportRequestDetailResponse>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        harness.Api.GetRequest = _ => pending.Task;
        harness.ViewModel.Initialize(RequestId);

        var load = harness.ViewModel.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowLoading);
        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.CanSend);
        Assert.False(viewModel.CanAct);
        Assert.False(viewModel.ShowComposer);
        Assert.False(viewModel.ShowClosedNotice);

        pending.SetResult(Detail(messages: [Message()], bookings: [Booking()]));
        await load;

        Assert.False(viewModel.ShowLoading);
        Assert.True(viewModel.ShowContent);
        Assert.True(viewModel.CanAct);
        Assert.True(viewModel.ShowComposer);
        Assert.False(viewModel.ShowClosedNotice);
        Assert.Equal(RequestId, Assert.Single(harness.Api.GetIds));
    }

    [Fact]
    public async Task InitializeAsync_LoadsHeaderMessagesAndCustomerContext()
    {
        var harness = new Harness();
        var detail = Detail(
            messages:
            [
                Message(),
                Message(
                    id: OperatorMessageId,
                    sender: SupportMessageSender.Operator,
                    body: "Проверяю информацию.",
                    author: Author()),
            ],
            bookings: [Booking()]);

        await harness.InitializeWithDetailAsync(detail);

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowContent);
        Assert.True(viewModel.ShowComposer);
        Assert.Equal("Ева Клиентова", viewModel.CustomerName);
        Assert.Equal("eva@example.com", viewModel.CustomerEmail);
        Assert.Equal("ЕК", viewModel.Initials);
        Assert.Equal("Оплата", viewModel.TopicLabel);
        Assert.Equal("Ожидает ответа поддержки", viewModel.StatusLabel);
        Assert.Equal(SupportText.HistoryCreated(CreatedAt, TimeZoneInfo.Local), viewModel.CreatedText);
        Assert.StartsWith("Создано ", viewModel.CreatedText, StringComparison.Ordinal);
        Assert.Equal("Клиент", viewModel.RoleText);
        Assert.Equal(
            AccountText.Moment(CreatedAt, TimeZoneInfo.Local, Now),
            viewModel.RegistrationText);
        Assert.Equal("Да", viewModel.EmailVerifiedText);
        Assert.Equal("Активен", viewModel.AccessText);
        Assert.True(viewModel.IsAwaitingSupport);
        Assert.False(viewModel.IsAwaitingCustomer);
        Assert.False(viewModel.IsClosed);
        Assert.Equal(2, viewModel.Messages.Count);
        Assert.Equal("Не могу отменить запись", viewModel.Messages[0].Body);
        Assert.Equal("Оператор: Админ Поддержки", viewModel.Messages[1].AuthorLabel);
        Assert.True(viewModel.HasRecentBookings);
        Assert.False(viewModel.HasNoRecentBookings);
        Assert.Equal("Стрижка", Assert.Single(viewModel.RecentBookings).ServiceName);
        Assert.Equal("12 дек. 12:00", viewModel.RecentBookings[0].TimeText);
        Assert.False(viewModel.IsCustomerContextVisible);
        Assert.False(viewModel.CanSend);
    }

    [Fact]
    public async Task InitializeAsync_BlankNameAndBlockedCustomer_UsesEmailAndBlockedLabels()
    {
        var harness = new Harness();
        var detail = Detail(
            fullName: "   ",
            isActive: false,
            isEmailVerified: false);

        await harness.InitializeWithDetailAsync(detail);

        var viewModel = harness.ViewModel;

        Assert.Equal("eva@example.com", viewModel.CustomerName);
        Assert.Equal("eva@example.com", viewModel.CustomerEmail);
        Assert.Equal("E", viewModel.Initials);
        Assert.Equal("Нет", viewModel.EmailVerifiedText);
        Assert.Equal("Заблокирован", viewModel.AccessText);
        Assert.Equal("Клиент", viewModel.RoleText);
        Assert.True(viewModel.HasNoRecentBookings);
        Assert.False(viewModel.HasRecentBookings);
    }

    [Fact]
    public async Task InitializeAsync_SecondAppearance_RefreshesSilentlyKeepingDraftAndContext()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail(messages: [Message()]));

        var viewModel = harness.ViewModel;

        viewModel.Draft = "Черновик";
        viewModel.ToggleCustomerContextCommand.Execute(null);

        var pending = new TaskCompletionSource<AdminSupportRequestDetailResponse>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Api.GetRequest = _ => pending.Task;

        var second = viewModel.InitializeAsync();

        // Возврат на страницу — тихое чтение: карточка остаётся, индикатор не появляется.
        Assert.False(viewModel.ShowLoading);
        Assert.True(viewModel.ShowContent);
        Assert.Equal("Черновик", viewModel.Draft);
        Assert.True(viewModel.IsCustomerContextVisible);
        Assert.Single(viewModel.Messages);

        pending.SetResult(Detail(
            status: SupportRequestStatus.AwaitingCustomer,
            messages:
            [
                Message(),
                Message(
                    id: OperatorMessageId,
                    sender: SupportMessageSender.Operator,
                    body: "Ответ",
                    author: Author()),
            ]));

        await second;

        Assert.False(viewModel.ShowLoading);
        Assert.True(viewModel.ShowContent);
        Assert.Equal(2, viewModel.Messages.Count);
        Assert.Equal("Ожидает ответа клиента", viewModel.StatusLabel);
        Assert.True(viewModel.IsAwaitingCustomer);
        Assert.Equal("Черновик", viewModel.Draft);
        Assert.True(viewModel.IsCustomerContextVisible);
        Assert.Equal(2, harness.Api.GetCalls);
    }

    [Fact]
    public async Task Initialize_AnotherRequest_ResetsCardDraftAndContext()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail(messages: [Message()], bookings: [Booking()]));

        var viewModel = harness.ViewModel;

        viewModel.Draft = "Черновик";
        viewModel.ToggleCustomerContextCommand.Execute(null);

        harness.Api.GetRequest = _ => Task.FromResult(Detail(
            id: OtherRequestId,
            fullName: "Пётр Петров",
            email: "petr@example.com"));

        viewModel.Initialize(OtherRequestId);

        // Initialize только сбрасывает экран: запрос уходит из InitializeAsync.
        Assert.Equal(1, harness.Api.GetCalls);
        Assert.True(viewModel.ShowLoading);
        Assert.False(viewModel.ShowContent);
        Assert.Empty(viewModel.Messages);
        Assert.Empty(viewModel.RecentBookings);
        Assert.False(viewModel.HasRecentBookings);
        Assert.True(viewModel.HasNoRecentBookings);
        Assert.Equal(string.Empty, viewModel.CustomerName);
        Assert.Equal(string.Empty, viewModel.CustomerEmail);
        Assert.Equal(string.Empty, viewModel.StatusLabel);
        Assert.Equal(string.Empty, viewModel.CreatedText);
        Assert.Equal(string.Empty, viewModel.Draft);
        Assert.False(viewModel.IsCustomerContextVisible);
        Assert.False(viewModel.IsClosed);
        Assert.False(viewModel.IsAwaitingSupport);
        Assert.Null(viewModel.ReadError);
        Assert.Null(viewModel.ReplyError);
        Assert.Null(viewModel.ActionError);
        Assert.Null(viewModel.Announcement);

        await viewModel.InitializeAsync();

        Assert.Equal(2, harness.Api.GetCalls);
        Assert.Equal(OtherRequestId, harness.Api.GetIds[^1]);
        Assert.True(viewModel.ShowContent);
        Assert.Equal("Пётр Петров", viewModel.CustomerName);
        Assert.Equal("petr@example.com", viewModel.CustomerEmail);
    }

    [Fact]
    public async Task InitializeAsync_Unauthorized_ClearsSessionAndShowsSignIn()
    {
        var harness = new Harness();
        harness.Api.GetRequest = _ => Task.FromException<AdminSupportRequestDetailResponse>(
            ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await harness.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.False(harness.Session.IsAuthenticated);
        Assert.Null(harness.Store.Tokens);
        Assert.True(viewModel.ShowSignInRequired);
        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.ShowError);
        Assert.False(viewModel.IsBusy);
        Assert.Empty(viewModel.Messages);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "error.other", true)]
    [InlineData(HttpStatusCode.BadRequest, "auth.forbidden", true)]
    [InlineData(HttpStatusCode.NotFound, "error.other", false)]
    [InlineData(HttpStatusCode.BadRequest, "support.request.notFound", false)]
    public async Task InitializeAsync_RejectedRead_ShowsTerminalState(
        HttpStatusCode statusCode,
        string errorCode,
        bool forbidden)
    {
        var harness = new Harness();
        harness.Api.GetRequest = _ => Task.FromException<AdminSupportRequestDetailResponse>(
            ApiError(statusCode, errorCode));

        await harness.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(forbidden, viewModel.ShowForbidden);
        Assert.Equal(!forbidden, viewModel.ShowNotFound);
        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.ShowError);
        Assert.False(viewModel.ShowLoading);
        Assert.Null(viewModel.ReadError);
        Assert.NotNull(harness.Store.Tokens);
    }

    [Fact]
    public async Task InitializeAsync_TransportError_ShowsReadError()
    {
        var harness = new Harness();
        harness.Api.GetRequest = _ => Task.FromException<AdminSupportRequestDetailResponse>(
            new HttpRequestException("refused"));

        await harness.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowError);
        Assert.False(viewModel.ShowContent);
        Assert.Equal(NetworkText, viewModel.ReadError);
        Assert.False(viewModel.CanSend);
        Assert.False(viewModel.CanAct);
    }

    [Fact]
    public async Task RetryReadCommand_AfterError_LoadsCard()
    {
        var harness = new Harness();
        harness.Api.GetRequest = _ => Task.FromException<AdminSupportRequestDetailResponse>(
            ApiError(HttpStatusCode.InternalServerError, "internal.database"));

        await harness.InitializeAsync();
        Assert.True(harness.ViewModel.ShowError);

        harness.Api.GetRequest = _ => Task.FromResult(Detail());
        await harness.ViewModel.RetryReadCommand.ExecuteAsync(null);

        var viewModel = harness.ViewModel;

        Assert.False(viewModel.ShowError);
        Assert.True(viewModel.ShowContent);
        Assert.Null(viewModel.ReadError);
        Assert.Equal(2, harness.Api.GetCalls);
    }

    [Fact]
    public async Task StartAutoRetry_TransportFailure_RetriesUntilSuccess()
    {
        var harness = new Harness(autoRetry: FastRetry());
        var calls = 0;

        harness.Api.GetRequest = _ =>
        {
            calls++;

            return calls <= 2
                ? Task.FromException<AdminSupportRequestDetailResponse>(
                    new HttpRequestException("refused"))
                : Task.FromResult(Detail());
        };

        await harness.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.True(viewModel.ShowError);
        Assert.False(viewModel.IsAutoRetrying);

        viewModel.StartAutoRetry();
        await viewModel.AutoRetryCompletion;

        Assert.Equal(2, viewModel.AutoRetry.Attempts);
        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.ShowError);
        Assert.False(viewModel.IsAutoRetrying);
        Assert.Null(viewModel.ReadError);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task StartAutoRetry_TerminalFailure_DoesNotStart(HttpStatusCode statusCode)
    {
        var harness = new Harness(autoRetry: FastRetry());
        harness.Api.GetRequest = _ => Task.FromException<AdminSupportRequestDetailResponse>(
            ApiError(statusCode, "error.terminal"));

        await harness.InitializeAsync();

        harness.ViewModel.StartAutoRetry();

        Assert.Equal(0, harness.ViewModel.AutoRetry.Attempts);
        Assert.False(harness.ViewModel.IsAutoRetrying);
    }

    [Fact]
    public async Task StopAutoRetry_StopsLoopWithoutAttempt()
    {
        var harness = new Harness(autoRetry: HangingRetry());
        harness.Api.GetRequest = _ => Task.FromException<AdminSupportRequestDetailResponse>(
            new HttpRequestException("refused"));

        await harness.InitializeAsync();

        var viewModel = harness.ViewModel;

        viewModel.StartAutoRetry();
        Assert.True(viewModel.IsAutoRetrying);

        viewModel.StopAutoRetry();

        Assert.False(viewModel.IsAutoRetrying);
        await viewModel.AutoRetryCompletion;
        Assert.Equal(0, viewModel.AutoRetry.Attempts);
    }

    [Fact]
    public async Task ApplySignedOutState_StopsAutoRetryAndShowsSignIn()
    {
        var harness = new Harness(autoRetry: HangingRetry());
        harness.Api.GetRequest = _ => Task.FromException<AdminSupportRequestDetailResponse>(
            new HttpRequestException("refused"));

        await harness.InitializeAsync();
        harness.ViewModel.StartAutoRetry();

        harness.ViewModel.ApplySignedOutState();

        var viewModel = harness.ViewModel;

        Assert.False(viewModel.IsAutoRetrying);
        Assert.True(viewModel.ShowSignInRequired);
        Assert.False(viewModel.ShowError);
        Assert.False(viewModel.ShowLoading);
        Assert.False(viewModel.ShowContent);
        Assert.Null(viewModel.ReadError);
        Assert.False(viewModel.IsBusy);

        await viewModel.AutoRetryCompletion;
        Assert.Equal(0, viewModel.AutoRetry.Attempts);
    }

    [Fact]
    public async Task InitializeAsync_UnreadDetail_MarksReadOncePerScreenLifetime()
    {
        var harness = new Harness();
        harness.Api.GetRequest = _ => Task.FromResult(Detail(hasUnread: true, messages: [Message()]));

        await harness.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(1, harness.Api.MarkReadCalls);
        Assert.Equal(RequestId, Assert.Single(harness.Api.MarkReadIds));
        Assert.True(viewModel.ShowContent);

        // Возврат на страницу с тем же непрочитанным не повторяет отметку.
        await viewModel.InitializeAsync();
        Assert.Equal(1, harness.Api.MarkReadCalls);

        // Опрос с уже снятым флагом запроса не делает.
        harness.Api.GetRequest = _ => Task.FromResult(Detail(hasUnread: false));
        await viewModel.AutoRefreshAsync();
        Assert.Equal(1, harness.Api.MarkReadCalls);
        Assert.True(viewModel.ShowContent);
    }

    [Fact]
    public async Task InitializeAsync_ReadDetail_MarksReadNever()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail(hasUnread: false, messages: [Message()]));

        Assert.Equal(0, harness.Api.MarkReadCalls);
        Assert.True(harness.ViewModel.ShowContent);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(500)]
    public async Task InitializeAsync_MarkReadFailure_IsSilent(int statusCode)
    {
        var harness = new Harness();
        harness.Api.GetRequest = _ => Task.FromResult(Detail(hasUnread: true, messages: [Message()]));
        harness.Api.MarkRead = _ => Task.FromException(
            statusCode == 0
                ? new HttpRequestException("refused")
                : ApiError((HttpStatusCode)statusCode, "error.temporary"));

        await harness.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(1, harness.Api.MarkReadCalls);
        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.ShowError);
        Assert.Null(viewModel.ReadError);
        Assert.Null(viewModel.RefreshError);
    }

    [Fact]
    public async Task InitializeAsync_MarkReadUnauthorized_SignsOut()
    {
        var harness = new Harness();
        harness.Api.GetRequest = _ => Task.FromResult(Detail(hasUnread: true, messages: [Message()]));
        harness.Api.MarkRead = _ => Task.FromException(
            ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await harness.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(1, harness.Api.MarkReadCalls);
        Assert.True(viewModel.ShowSignInRequired);
        Assert.False(viewModel.ShowContent);
        Assert.False(harness.Session.IsAuthenticated);
        Assert.Null(harness.Store.Tokens);
    }

    [Fact]
    public async Task InitializeAsync_MarkReadForbidden_ShowsForbidden()
    {
        var harness = new Harness();
        harness.Api.GetRequest = _ => Task.FromResult(Detail(hasUnread: true, messages: [Message()]));
        harness.Api.MarkRead = _ => Task.FromException(
            ApiError(HttpStatusCode.Forbidden, "auth.forbidden"));

        await harness.InitializeAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(1, harness.Api.MarkReadCalls);
        Assert.True(viewModel.ShowForbidden);
        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.ShowError);
        Assert.Null(viewModel.RefreshError);
    }

    [Fact]
    public async Task AutoRefreshAsync_NotInitializedOrNotLoaded_DoesNothing()
    {
        var harness = new Harness();

        await harness.ViewModel.AutoRefreshAsync();
        Assert.Equal(0, harness.Api.GetCalls);

        harness.ViewModel.Initialize(RequestId);
        await harness.ViewModel.AutoRefreshAsync();
        Assert.Equal(0, harness.Api.GetCalls);
    }

    [Fact]
    public async Task AutoRefreshAsync_WhileInitialLoading_DoesNothing()
    {
        var harness = new Harness();
        var pending = new TaskCompletionSource<AdminSupportRequestDetailResponse>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        harness.Api.GetRequest = _ => pending.Task;
        harness.ViewModel.Initialize(RequestId);

        var load = harness.ViewModel.InitializeAsync();

        await harness.ViewModel.AutoRefreshAsync();

        Assert.Equal(1, harness.Api.GetCalls);

        pending.SetResult(Detail());
        await load;

        Assert.True(harness.ViewModel.ShowContent);
    }

    [Fact]
    public async Task AutoRefreshAsync_WhileErrorOrTerminalState_DoesNothing()
    {
        var harness = new Harness();
        harness.Api.GetRequest = _ => Task.FromException<AdminSupportRequestDetailResponse>(
            new HttpRequestException("refused"));

        await harness.InitializeAsync();
        Assert.True(harness.ViewModel.ShowError);

        await harness.ViewModel.AutoRefreshAsync();

        Assert.Equal(1, harness.Api.GetCalls);
        Assert.True(harness.ViewModel.ShowError);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "support.request.notFound", true)]
    [InlineData(HttpStatusCode.Forbidden, "auth.forbidden", false)]
    public async Task AutoRefreshAsync_TerminalFailure_UpdatesStateAndStopsPolling(
        HttpStatusCode statusCode,
        string errorCode,
        bool notFound)
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail());

        harness.Api.GetRequest = _ => Task.FromException<AdminSupportRequestDetailResponse>(
            ApiError(statusCode, errorCode));

        await harness.ViewModel.AutoRefreshAsync();

        var viewModel = harness.ViewModel;

        Assert.Equal(notFound, viewModel.ShowNotFound);
        Assert.Equal(!notFound, viewModel.ShowForbidden);
        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.ShowError);

        // После перехода состояния опрос больше не ходит в API.
        await viewModel.AutoRefreshAsync();
        Assert.Equal(2, harness.Api.GetCalls);
    }

    [Fact]
    public async Task AutoRefreshAsync_Unauthorized_SignsOut()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail());

        harness.Api.GetRequest = _ => Task.FromException<AdminSupportRequestDetailResponse>(
            ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await harness.ViewModel.AutoRefreshAsync();

        Assert.True(harness.ViewModel.ShowSignInRequired);
        Assert.False(harness.ViewModel.ShowContent);
        Assert.False(harness.Session.IsAuthenticated);
        Assert.Null(harness.Store.Tokens);
    }

    [Fact]
    public async Task AutoRefreshAsync_AlreadyRefreshing_DoesNothing()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail());

        var pending = new TaskCompletionSource<AdminSupportRequestDetailResponse>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Api.GetRequest = _ => pending.Task;

        var first = harness.ViewModel.AutoRefreshAsync();
        await harness.ViewModel.AutoRefreshAsync();

        Assert.Equal(2, harness.Api.GetCalls);

        pending.SetResult(Detail());
        await first;

        Assert.False(harness.ViewModel.HasRefreshError);
        Assert.True(harness.ViewModel.ShowContent);
    }

    [Fact]
    public async Task AutoRefreshAsync_WhileSending_DoesNothing()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail());

        var viewModel = harness.ViewModel;
        var pending = new TaskCompletionSource<AdminSupportMessageResponse>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Api.Send = (_, _, _) => pending.Task;

        viewModel.Draft = "Ответ";
        var send = viewModel.SendCommand.ExecuteAsync(null);

        Assert.True(viewModel.IsSending);
        Assert.True(viewModel.IsBusy);
        Assert.False(viewModel.CanAct);

        await viewModel.AutoRefreshAsync();
        Assert.Equal(1, harness.Api.GetCalls);

        pending.SetException(ApiError(HttpStatusCode.BadRequest, "support.message.empty"));
        await send;

        Assert.False(viewModel.IsSending);
    }

    [Fact]
    public async Task AutoRefreshAsync_WhileActing_DoesNothing()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail());

        var viewModel = harness.ViewModel;
        var pending = new TaskCompletionSource<AdminSupportRequestDetailResponse>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Api.Close = _ => pending.Task;

        var close = viewModel.CloseAsync();

        Assert.True(viewModel.IsActing);
        Assert.True(viewModel.IsBusy);

        await viewModel.AutoRefreshAsync();
        Assert.Equal(1, harness.Api.GetCalls);

        pending.SetResult(Detail(status: SupportRequestStatus.Closed));
        await close;

        Assert.False(viewModel.IsActing);
        Assert.True(viewModel.IsClosed);
    }

    [Fact]
    public async Task AutoRefreshAsync_Success_UpdatesSilentlyKeepingDraftAndContext()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail(messages: [Message()]));

        var viewModel = harness.ViewModel;

        viewModel.Draft = "Черновик";
        viewModel.ToggleCustomerContextCommand.Execute(null);

        harness.Api.GetRequest = _ => Task.FromResult(Detail(
            status: SupportRequestStatus.AwaitingCustomer,
            messages:
            [
                Message(),
                Message(
                    id: OperatorMessageId,
                    sender: SupportMessageSender.Operator,
                    body: "Ответ",
                    author: Author()),
            ],
            bookings: [Booking()]));

        await viewModel.AutoRefreshAsync();

        Assert.False(viewModel.ShowLoading);
        Assert.True(viewModel.ShowContent);
        Assert.Equal("Черновик", viewModel.Draft);
        Assert.True(viewModel.IsCustomerContextVisible);
        Assert.Equal(2, viewModel.Messages.Count);
        Assert.True(viewModel.IsAwaitingCustomer);
        Assert.Equal("Ожидает ответа клиента", viewModel.StatusLabel);
        Assert.True(viewModel.HasRecentBookings);
        Assert.Equal(2, harness.Api.GetCalls);
        Assert.False(viewModel.HasRefreshError);
    }

    [Fact]
    public async Task AutoRefreshAsync_Failure_KeepsContentAndSetsRefreshError()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail(messages: [Message()]));

        var viewModel = harness.ViewModel;

        harness.Api.GetRequest = _ => Task.FromException<AdminSupportRequestDetailResponse>(
            new HttpRequestException("refused"));

        await viewModel.AutoRefreshAsync();

        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.ShowLoading);
        Assert.False(viewModel.ShowError);
        Assert.Equal(NetworkText, viewModel.RefreshError);
        Assert.True(viewModel.HasRefreshError);
        Assert.Single(viewModel.Messages);

        harness.Api.GetRequest = _ => Task.FromResult(Detail(messages: [Message()]));
        await viewModel.AutoRefreshAsync();

        Assert.Null(viewModel.RefreshError);
        Assert.False(viewModel.HasRefreshError);
        Assert.True(viewModel.ShowContent);
    }

    [Fact]
    public async Task AutoRefreshAsync_StaleGeneration_DoesNotOverwriteNewRequest()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail(messages: [Message()]));

        var viewModel = harness.ViewModel;
        var pending = new TaskCompletionSource<AdminSupportRequestDetailResponse>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Api.GetRequest = _ => pending.Task;

        var stale = viewModel.AutoRefreshAsync();

        harness.Api.GetRequest = _ => Task.FromResult(Detail(
            id: OtherRequestId,
            fullName: "Пётр Петров",
            email: "petr@example.com",
            messages:
            [
                Message(
                    id: OperatorMessageId,
                    sender: SupportMessageSender.Operator,
                    body: "Новое обращение",
                    author: Author()),
            ]));

        viewModel.Initialize(OtherRequestId);
        await viewModel.InitializeAsync();

        Assert.True(viewModel.ShowContent);

        pending.SetResult(Detail(
            id: RequestId,
            messages:
            [
                Message(),
                Message(
                    id: Guid.NewGuid(),
                    sender: SupportMessageSender.Operator,
                    body: "Старый ответ",
                    author: Author()),
            ]));

        await stale;

        Assert.Equal("Пётр Петров", viewModel.CustomerName);
        Assert.Equal("petr@example.com", viewModel.CustomerEmail);
        Assert.Equal(
            "Новое обращение",
            Assert.Single(viewModel.Messages).Body);
        Assert.DoesNotContain(viewModel.Messages, item => item.Body == "Старый ответ");
        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.ShowLoading);
    }

    [Fact]
    public async Task Send_Success_TrimsBodyClearsDraftAnnouncesAndReloads()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail(messages: [Message()]));

        var viewModel = harness.ViewModel;
        viewModel.Draft = "   Привет клиенту   ";

        harness.Api.GetRequest = _ => Task.FromResult(Detail(
            status: SupportRequestStatus.AwaitingCustomer,
            messages:
            [
                Message(),
                Message(
                    id: OperatorMessageId,
                    sender: SupportMessageSender.Operator,
                    body: "Привет клиенту",
                    author: Author()),
            ]));

        await viewModel.SendCommand.ExecuteAsync(null);

        var sent = Assert.Single(harness.Api.Sends);

        Assert.Equal(RequestId, sent.RequestId);
        Assert.Equal("Привет клиенту", sent.Body);
        Assert.Equal(32, sent.ClientMessageId.Length);
        Assert.DoesNotContain("-", sent.ClientMessageId, StringComparison.Ordinal);
        Assert.Equal(2, harness.Api.GetCalls);
        Assert.Equal(string.Empty, viewModel.Draft);
        Assert.Equal("Ответ отправлен.", viewModel.Announcement);
        Assert.True(viewModel.HasAnnouncement);
        Assert.Null(viewModel.ReplyError);
        Assert.False(viewModel.HasReplyError);
        Assert.False(viewModel.IsSending);
        Assert.False(viewModel.IsBusy);
        Assert.True(viewModel.IsAwaitingCustomer);
        Assert.Equal("Ожидает ответа клиента", viewModel.StatusLabel);
        Assert.Equal(2, viewModel.Messages.Count);
        Assert.Equal("Оператор: Админ Поддержки", viewModel.Messages[1].AuthorLabel);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(429)]
    [InlineData(500)]
    public async Task Send_RetryableFailure_KeepsDraftAndClientMessageId(int statusCode)
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail());

        var viewModel = harness.ViewModel;
        viewModel.Draft = "  Привет  ";

        harness.Api.Send = (_, _, _) => Task.FromException<AdminSupportMessageResponse>(
            statusCode == 0
                ? new HttpRequestException("refused")
                : ApiError((HttpStatusCode)statusCode, "error.temporary"));

        await viewModel.SendCommand.ExecuteAsync(null);

        var first = Assert.Single(harness.Api.Sends);

        Assert.Equal("Привет", first.Body);
        Assert.Equal(1, harness.Api.GetCalls);
        Assert.Equal("  Привет  ", viewModel.Draft);
        Assert.False(viewModel.IsSending);
        Assert.True(viewModel.HasReplyError);
        Assert.NotNull(viewModel.ReplyError);
        Assert.Equal(
            statusCode switch
            {
                0 => NetworkText,
                429 => TooManyText,
                _ => SendFailedText,
            },
            viewModel.ReplyError);
        Assert.Null(viewModel.Announcement);

        // Повтор с тем же черновиком несёт тот же ключ: дубль не создаётся.
        harness.Api.Send = (_, body, _) => Task.FromResult(Message(
            id: OperatorMessageId,
            sender: SupportMessageSender.Operator,
            body: body,
            author: Author()));
        harness.Api.GetRequest = _ => Task.FromResult(Detail(
            status: SupportRequestStatus.AwaitingCustomer,
            messages:
            [
                Message(),
                Message(
                    id: OperatorMessageId,
                    sender: SupportMessageSender.Operator,
                    body: "Привет",
                    author: Author()),
            ]));

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.Equal(2, harness.Api.SendCalls);
        Assert.Equal(first.ClientMessageId, harness.Api.Sends[1].ClientMessageId);
        Assert.Equal("Привет", harness.Api.Sends[1].Body);
        Assert.Equal(string.Empty, viewModel.Draft);
        Assert.Equal("Ответ отправлен.", viewModel.Announcement);
        Assert.Null(viewModel.ReplyError);
    }

    [Fact]
    public async Task Send_NonRetryableValidationFailure_ResetsClientMessageId()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail());

        var viewModel = harness.ViewModel;
        viewModel.Draft = "  Слишком длинное  ";

        harness.Api.Send = (_, _, _) => Task.FromException<AdminSupportMessageResponse>(
            ApiError(HttpStatusCode.BadRequest, "support.message.tooLong"));

        await viewModel.SendCommand.ExecuteAsync(null);

        var first = Assert.Single(harness.Api.Sends);

        Assert.Equal(
            "Слишком длинное сообщение: максимум 2000 символов.",
            viewModel.ReplyError);
        Assert.Equal("  Слишком длинное  ", viewModel.Draft);
        Assert.Equal(1, harness.Api.GetCalls);

        // Неисправимый 4xx забывает ключ: следующая попытка — новое сообщение.
        harness.Api.Send = (_, _, _) => Task.FromException<AdminSupportMessageResponse>(
            new HttpRequestException("refused"));

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.Equal(2, harness.Api.SendCalls);
        Assert.NotEqual(first.ClientMessageId, harness.Api.Sends[1].ClientMessageId);
        Assert.Equal(1, harness.Api.GetCalls);
    }

    [Fact]
    public async Task Send_ConflictClosed_ReloadsCardSilently()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail(messages: [Message()]));

        var viewModel = harness.ViewModel;
        viewModel.Draft = "Ответ";

        harness.Api.Send = (_, _, _) => Task.FromException<AdminSupportMessageResponse>(
            ApiError(HttpStatusCode.Conflict, "support.request.closed"));
        harness.Api.GetRequest = _ => Task.FromResult(Detail(
            status: SupportRequestStatus.Closed,
            messages: [Message()]));

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.Equal(2, harness.Api.GetCalls);
        Assert.Equal("Обращение закрыто. Обновите карточку.", viewModel.ReplyError);
        Assert.Equal("Ответ", viewModel.Draft);
        Assert.True(viewModel.IsClosed);
        Assert.True(viewModel.ShowClosedNotice);
        Assert.False(viewModel.ShowComposer);
        Assert.False(viewModel.CanSend);
        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.HasRefreshError);
        Assert.False(viewModel.IsSending);
        Assert.True(viewModel.CanAct);
    }

    [Fact]
    public async Task Send_Unauthorized_SignsOut()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail());

        var viewModel = harness.ViewModel;
        viewModel.Draft = "Ответ";

        harness.Api.Send = (_, _, _) => Task.FromException<AdminSupportMessageResponse>(
            ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.True(viewModel.ShowSignInRequired);
        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.IsSending);
        Assert.False(viewModel.IsBusy);
        Assert.False(harness.Session.IsAuthenticated);
        Assert.Null(harness.Store.Tokens);
        Assert.Null(viewModel.ReplyError);
    }

    [Fact]
    public async Task Send_Forbidden_ShowsForbidden()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail());

        var viewModel = harness.ViewModel;
        viewModel.Draft = "Ответ";

        harness.Api.Send = (_, _, _) => Task.FromException<AdminSupportMessageResponse>(
            ApiError(HttpStatusCode.Forbidden, "auth.forbidden"));

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.True(viewModel.ShowForbidden);
        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.IsSending);
        Assert.False(viewModel.IsBusy);
        Assert.Null(viewModel.ReplyError);
        Assert.Equal(RequestId, harness.Api.Sends[0].RequestId);
    }

    [Fact]
    public async Task Send_Guards_NoRequestWhenEmptyOrClosed()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail(status: SupportRequestStatus.Closed));

        var viewModel = harness.ViewModel;

        Assert.False(viewModel.ShowComposer);
        Assert.True(viewModel.ShowClosedNotice);
        Assert.False(viewModel.CanSend);

        viewModel.Draft = "Ответ";

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.Equal(0, harness.Api.SendCalls);
        Assert.False(viewModel.CanSend);

        harness.Api.GetRequest = _ => Task.FromResult(Detail());
        viewModel.Initialize(RequestId);
        await viewModel.InitializeAsync();

        viewModel.Draft = "   ";

        Assert.False(viewModel.CanSend);
        Assert.True(viewModel.ShowComposer);

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.Equal(0, harness.Api.SendCalls);
    }

    [Fact]
    public async Task Send_WhileSending_SecondRequestIgnored()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail());

        var viewModel = harness.ViewModel;
        var pending = new TaskCompletionSource<AdminSupportMessageResponse>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Api.Send = (_, _, _) => pending.Task;

        viewModel.Draft = "Ответ";

        var first = viewModel.SendCommand.ExecuteAsync(null);

        Assert.True(viewModel.IsSending);
        Assert.False(viewModel.CanSend);
        Assert.False(viewModel.CanAct);

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.Equal(1, harness.Api.SendCalls);

        pending.SetException(ApiError(HttpStatusCode.BadRequest, "support.message.empty"));
        await first;

        Assert.False(viewModel.IsSending);
        Assert.True(viewModel.CanSend);
        Assert.True(viewModel.CanAct);
    }

    [Fact]
    public async Task Close_Success_UpdatesCardAndAnnouncement()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail(messages: [Message()]));

        var viewModel = harness.ViewModel;
        harness.Api.Close = _ => Task.FromResult(Detail(
            status: SupportRequestStatus.Closed,
            messages: [Message()]));

        await viewModel.CloseAsync();

        Assert.Equal(1, harness.Api.CloseCalls);
        Assert.Equal(RequestId, Assert.Single(harness.Api.ClosedRequestIds));
        Assert.True(viewModel.IsClosed);
        Assert.False(viewModel.IsAwaitingSupport);
        Assert.Equal("Закрыто", viewModel.StatusLabel);
        Assert.Equal("Обращение закрыто.", viewModel.Announcement);
        Assert.True(viewModel.HasAnnouncement);
        Assert.Null(viewModel.ActionError);
        Assert.False(viewModel.IsActing);
        Assert.False(viewModel.IsBusy);
        Assert.True(viewModel.ShowClosedNotice);
        Assert.False(viewModel.ShowComposer);
        Assert.False(viewModel.CanSend);
        Assert.True(viewModel.CanAct);
        Assert.True(viewModel.ShowContent);
    }

    [Fact]
    public async Task Reopen_Success_UpdatesCardAndAnnouncement()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail(
            status: SupportRequestStatus.Closed,
            messages: [Message()]));

        var viewModel = harness.ViewModel;

        harness.Api.Reopen = _ => Task.FromResult(Detail(
            status: SupportRequestStatus.AwaitingSupport,
            messages: [Message()]));

        await viewModel.ReopenAsync();

        Assert.Equal(1, harness.Api.ReopenCalls);
        Assert.Equal(RequestId, Assert.Single(harness.Api.ReopenedRequestIds));
        Assert.False(viewModel.IsClosed);
        Assert.True(viewModel.IsAwaitingSupport);
        Assert.Equal("Ожидает ответа поддержки", viewModel.StatusLabel);
        Assert.Equal("Обращение переоткрыто.", viewModel.Announcement);
        Assert.True(viewModel.HasAnnouncement);
        Assert.Null(viewModel.ActionError);
        Assert.False(viewModel.IsActing);
        Assert.False(viewModel.ShowClosedNotice);
        Assert.True(viewModel.ShowComposer);
        Assert.True(viewModel.CanAct);
        Assert.True(viewModel.ShowContent);
    }

    [Fact]
    public async Task CloseAndReopen_Guards_WrongStatusAndBusy()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail());

        var viewModel = harness.ViewModel;

        // Активное обращение не переоткрывается.
        await viewModel.ReopenAsync();
        Assert.Equal(0, harness.Api.ReopenCalls);

        var pending = new TaskCompletionSource<AdminSupportRequestDetailResponse>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Api.Close = _ => pending.Task;

        var close = viewModel.CloseAsync();

        Assert.True(viewModel.IsActing);
        Assert.False(viewModel.CanAct);
        Assert.False(viewModel.CanSend);

        // Пока запрос летит, ни закрытие, ни переоткрытие не уходят.
        await viewModel.CloseAsync();
        await viewModel.ReopenAsync();

        Assert.Equal(1, harness.Api.CloseCalls);
        Assert.Equal(0, harness.Api.ReopenCalls);

        pending.SetResult(Detail(status: SupportRequestStatus.Closed));
        await close;

        Assert.True(viewModel.IsClosed);

        // Закрытое обращение повторно не закрывается.
        await viewModel.CloseAsync();
        Assert.Equal(1, harness.Api.CloseCalls);
        Assert.False(viewModel.IsActing);
    }

    [Fact]
    public async Task Close_TransportFailure_SetsActionErrorAndKeepsCard()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail());

        var viewModel = harness.ViewModel;
        harness.Api.Close = _ => Task.FromException<AdminSupportRequestDetailResponse>(
            new HttpRequestException("refused"));

        await viewModel.CloseAsync();

        Assert.Equal(NetworkText, viewModel.ActionError);
        Assert.True(viewModel.HasActionError);
        Assert.False(viewModel.IsClosed);
        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.IsActing);
        Assert.Null(viewModel.Announcement);
        Assert.Equal(1, harness.Api.CloseCalls);
        Assert.Equal(1, harness.Api.GetCalls);
    }

    [Fact]
    public async Task Reopen_ServerFailure_UsesReopenFallbackText()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail(status: SupportRequestStatus.Closed));

        var viewModel = harness.ViewModel;
        harness.Api.Reopen = _ => Task.FromException<AdminSupportRequestDetailResponse>(
            ApiError(HttpStatusCode.InternalServerError, "internal.database"));

        await viewModel.ReopenAsync();

        Assert.Equal(
            "Не удалось переоткрыть обращение. Попробуйте ещё раз.",
            viewModel.ActionError);
        Assert.True(viewModel.HasActionError);
        Assert.True(viewModel.IsClosed);
        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.IsActing);
        Assert.Equal(1, harness.Api.GetCalls);
    }

    [Fact]
    public async Task Close_Conflict_TriggersSilentReload()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail());

        var viewModel = harness.ViewModel;

        harness.Api.Close = _ => Task.FromException<AdminSupportRequestDetailResponse>(
            ApiError(HttpStatusCode.Conflict, "support.request.invalidStatus"));
        harness.Api.GetRequest = _ => Task.FromResult(Detail(status: SupportRequestStatus.Closed));

        await viewModel.CloseAsync();

        Assert.Equal(2, harness.Api.GetCalls);
        Assert.Equal(
            "Обращение уже изменилось. Обновите карточку.",
            viewModel.ActionError);
        Assert.True(viewModel.IsClosed);
        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.HasRefreshError);
        Assert.False(viewModel.IsActing);
        Assert.Null(viewModel.Announcement);
    }

    [Fact]
    public async Task Close_Unauthorized_SignsOut()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail(messages: [Message()]));

        var viewModel = harness.ViewModel;
        harness.Api.Close = _ => Task.FromException<AdminSupportRequestDetailResponse>(
            ApiError(HttpStatusCode.Unauthorized, "auth.unauthorized"));

        await viewModel.CloseAsync();

        Assert.True(viewModel.ShowSignInRequired);
        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.IsActing);
        Assert.False(viewModel.IsBusy);
        Assert.False(harness.Session.IsAuthenticated);
        Assert.Null(harness.Store.Tokens);
        Assert.Null(viewModel.ActionError);
        Assert.Empty(viewModel.Messages);
    }

    [Fact]
    public async Task Reopen_Forbidden_ShowsForbidden()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail(status: SupportRequestStatus.Closed));

        var viewModel = harness.ViewModel;
        harness.Api.Reopen = _ => Task.FromException<AdminSupportRequestDetailResponse>(
            ApiError(HttpStatusCode.Forbidden, "auth.forbidden"));

        await viewModel.ReopenAsync();

        Assert.True(viewModel.ShowForbidden);
        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.IsActing);
        Assert.False(viewModel.IsBusy);
        Assert.Null(viewModel.ActionError);
        Assert.NotNull(harness.Store.Tokens);
    }

    [Fact]
    public async Task Templates_AreTheThreeWebTemplatesInOrder()
    {
        var harness = new Harness();

        await Task.CompletedTask;

        var templates = harness.ViewModel.Templates;

        Assert.Equal(3, templates.Count);
        Assert.Equal("greeting", templates[0].Id);
        Assert.Equal("checking", templates[1].Id);
        Assert.Equal("closing", templates[2].Id);
        Assert.Equal("Приветствие", templates[0].Label);
        Assert.Equal("Проверяю", templates[1].Label);
        Assert.Equal("Закрытие", templates[2].Label);
        Assert.Contains("Здравствуйте!", templates[0].Text, StringComparison.Ordinal);
        Assert.Equal(2000, AdminSupportRequestViewModel.MaxMessageLength);
        Assert.Equal(SupportText.MessageMaxLength, AdminSupportRequestViewModel.MaxMessageLength);
    }

    [Fact]
    public async Task InsertTemplate_AppendsWithNewlineAndTruncates()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail());

        var viewModel = harness.ViewModel;
        var greeting = viewModel.Templates[0];

        viewModel.Draft = "   ";
        viewModel.InsertTemplateCommand.Execute(greeting);
        Assert.Equal(greeting.Text, viewModel.Draft);

        viewModel.Draft = "Черновик";
        viewModel.InsertTemplateCommand.Execute(greeting);
        Assert.Equal(string.Concat("Черновик\n", greeting.Text), viewModel.Draft);

        viewModel.Draft = new string('а', AdminSupportRequestViewModel.MaxMessageLength - 5);
        viewModel.InsertTemplateCommand.Execute(greeting);

        Assert.Equal(AdminSupportRequestViewModel.MaxMessageLength, viewModel.Draft.Length);
        Assert.Equal(
            new string('а', AdminSupportRequestViewModel.MaxMessageLength - 5),
            viewModel.Draft[..(AdminSupportRequestViewModel.MaxMessageLength - 5)]);
        Assert.Equal('\n', viewModel.Draft[AdminSupportRequestViewModel.MaxMessageLength - 5]);
        Assert.Equal(0, harness.Api.SendCalls);
        Assert.Equal(1, harness.Api.GetCalls);
        Assert.True(viewModel.CanSend);
    }

    [Fact]
    public async Task InsertTemplate_NoOpWhenClosedBusyOrNull()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail(status: SupportRequestStatus.Closed));

        var viewModel = harness.ViewModel;
        var greeting = viewModel.Templates[0];

        viewModel.Draft = "Черновик";
        viewModel.InsertTemplateCommand.Execute(greeting);
        Assert.Equal("Черновик", viewModel.Draft);

        harness.Api.GetRequest = _ => Task.FromResult(Detail());
        viewModel.Initialize(RequestId);
        await viewModel.InitializeAsync();

        viewModel.Draft = "Черновик";
        viewModel.InsertTemplateCommand.Execute(null);
        Assert.Equal("Черновик", viewModel.Draft);

        var pending = new TaskCompletionSource<AdminSupportMessageResponse>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Api.Send = (_, _, _) => pending.Task;

        var send = viewModel.SendCommand.ExecuteAsync(null);

        Assert.True(viewModel.IsBusy);
        viewModel.InsertTemplateCommand.Execute(greeting);
        Assert.Equal("Черновик", viewModel.Draft);

        pending.SetException(ApiError(HttpStatusCode.BadRequest, "support.message.empty"));
        await send;
    }

    [Fact]
    public async Task DraftChange_ClearsReplyErrorAndUpdatesCanSend()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail());

        var viewModel = harness.ViewModel;
        viewModel.Draft = "Ответ";

        harness.Api.Send = (_, _, _) => Task.FromException<AdminSupportMessageResponse>(
            ApiError(HttpStatusCode.BadRequest, "support.message.empty"));

        await viewModel.SendCommand.ExecuteAsync(null);

        Assert.True(viewModel.HasReplyError);
        Assert.NotNull(viewModel.ReplyError);

        var changed = new List<string?>();
        viewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        viewModel.Draft = string.Empty;

        Assert.Null(viewModel.ReplyError);
        Assert.False(viewModel.HasReplyError);
        Assert.False(viewModel.CanSend);
        Assert.Contains(nameof(AdminSupportRequestViewModel.Draft), changed);
        Assert.Contains(nameof(AdminSupportRequestViewModel.CanSend), changed);
        Assert.Contains(nameof(AdminSupportRequestViewModel.HasReplyError), changed);

        viewModel.Draft = "  Новый ответ  ";

        Assert.True(viewModel.CanSend);
    }

    [Fact]
    public async Task ToggleCustomerContext_FlipsVisibilityAndStaysCollapsedByDefault()
    {
        var harness = new Harness();

        // До загрузки и после неё контекст свёрнут, подпись кнопки — «Клиент и брони».
        Assert.False(harness.ViewModel.IsCustomerContextVisible);
        Assert.Equal("Клиент и брони", harness.ViewModel.CustomerContextToggleText);

        await harness.InitializeWithDetailAsync(Detail(messages: [Message()]));

        var viewModel = harness.ViewModel;

        Assert.False(viewModel.IsCustomerContextVisible);
        Assert.Equal("Клиент и брони", viewModel.CustomerContextToggleText);

        var toggleTextChanges = 0;
        var changedProperties = new List<string?>();
        viewModel.PropertyChanged += (_, e) =>
        {
            changedProperties.Add(e.PropertyName);

            if (e.PropertyName == nameof(AdminSupportRequestViewModel.CustomerContextToggleText))
            {
                toggleTextChanges++;
            }
        };

        viewModel.ToggleCustomerContextCommand.Execute(null);
        Assert.True(viewModel.IsCustomerContextVisible);
        Assert.Equal("Скрыть клиента и брони", viewModel.CustomerContextToggleText);
        Assert.Equal(1, toggleTextChanges);
        Assert.Contains(
            nameof(AdminSupportRequestViewModel.CustomerContextToggleText),
            changedProperties);

        // Тихое обновление не сворачивает выбор человека и не меняет подпись кнопки.
        harness.Api.GetRequest = _ => Task.FromResult(Detail(messages: [Message()]));
        await viewModel.AutoRefreshAsync();
        Assert.True(viewModel.IsCustomerContextVisible);
        Assert.Equal("Скрыть клиента и брони", viewModel.CustomerContextToggleText);
        Assert.Equal(1, toggleTextChanges);

        viewModel.ToggleCustomerContextCommand.Execute(null);
        Assert.False(viewModel.IsCustomerContextVisible);
        Assert.Equal("Клиент и брони", viewModel.CustomerContextToggleText);
        Assert.Equal(2, toggleTextChanges);
    }

    [Fact]
    public async Task AutoRefresh_SameDetail_DoesNotRaiseCollectionChanges()
    {
        var harness = new Harness();
        var detail = Detail(messages: [Message()], bookings: [Booking()]);

        harness.Api.GetRequest = _ => Task.FromResult(detail);

        await harness.InitializeAsync();

        var viewModel = harness.ViewModel;
        var message = Assert.Single(viewModel.Messages);
        var booking = Assert.Single(viewModel.RecentBookings);
        var messageChanges = 0;
        var bookingChanges = 0;

        viewModel.Messages.CollectionChanged += (_, _) => messageChanges++;
        viewModel.RecentBookings.CollectionChanged += (_, _) => bookingChanges++;

        await viewModel.AutoRefreshAsync();
        await viewModel.InitializeAsync();

        Assert.Equal(0, messageChanges);
        Assert.Equal(0, bookingChanges);
        Assert.Same(message, Assert.Single(viewModel.Messages));
        Assert.Same(booking, Assert.Single(viewModel.RecentBookings));
        Assert.True(viewModel.ShowContent);
        Assert.False(viewModel.ShowLoading);
    }

    [Fact]
    public async Task AutoRefresh_ChangedBooking_RebuildsRecentBookings()
    {
        var harness = new Harness();
        var detail = Detail(bookings: [Booking()]);

        harness.Api.GetRequest = _ => Task.FromResult(detail);

        await harness.InitializeAsync();

        var viewModel = harness.ViewModel;
        var before = Assert.Single(viewModel.RecentBookings);
        var changes = 0;

        viewModel.RecentBookings.CollectionChanged += (_, _) => changes++;

        harness.Api.GetRequest = _ => Task.FromResult(detail with
        {
            RecentBookings = [Booking(status: BookingStatus.Cancelled)],
        });

        await viewModel.AutoRefreshAsync();

        var after = Assert.Single(viewModel.RecentBookings);

        Assert.NotSame(before, after);
        Assert.True(changes > 0);
        Assert.Equal("Отменена", after.StatusText);
        Assert.Equal("12 дек. 12:00", after.TimeText);
        Assert.True(viewModel.HasRecentBookings);
    }

    [Fact]
    public async Task ApplySignedOutState_WhileSending_ClearsBusyAndDropsStaleSuccess()
    {
        var harness = new Harness();

        await harness.InitializeWithDetailAsync(Detail(messages: [Message()]));

        var viewModel = harness.ViewModel;
        var pending = new TaskCompletionSource<AdminSupportMessageResponse>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Api.Send = (_, _, _) => pending.Task;

        viewModel.Draft = "Ответ";
        var send = viewModel.SendCommand.ExecuteAsync(null);

        Assert.True(viewModel.IsBusy);

        viewModel.ApplySignedOutState();

        Assert.True(viewModel.ShowSignInRequired);
        Assert.False(viewModel.ShowContent);
        Assert.False(viewModel.IsSending);
        Assert.False(viewModel.IsActing);
        Assert.False(viewModel.IsBusy);
        Assert.Empty(viewModel.Messages);
        Assert.False(viewModel.HasRecentBookings);
        Assert.True(viewModel.HasNoRecentBookings);
        Assert.Equal(string.Empty, viewModel.Draft);
        Assert.Null(viewModel.Announcement);

        // Запоздавший успех старой отправки не объявляет отправку и не перечитывает карточку.
        pending.SetResult(Message(
            id: OperatorMessageId,
            sender: SupportMessageSender.Operator,
            body: "Ответ",
            author: Author()));

        await send;

        Assert.True(viewModel.ShowSignInRequired);
        Assert.False(viewModel.ShowContent);
        Assert.Null(viewModel.Announcement);
        Assert.Equal(1, harness.Api.GetCalls);
        Assert.False(viewModel.IsSending);
    }

    [Fact]
    public async Task PublicCommandContract_HasTheRequiredTypes()
    {
        var harness = new Harness();
        var viewModel = harness.ViewModel;

        IAsyncRelayCommand send = viewModel.SendCommand;
        IAsyncRelayCommand retry = viewModel.RetryReadCommand;
        IRelayCommand<AdminSupportReplyTemplate> insert = viewModel.InsertTemplateCommand;
        IRelayCommand toggle = viewModel.ToggleCustomerContextCommand;

        Assert.NotNull(send);
        Assert.NotNull(retry);
        Assert.NotNull(insert);
        Assert.NotNull(toggle);

        await Task.CompletedTask;
    }

    /// <summary>
    /// Цикл с мгновенной паузой: секунды расписания в тесте не тратятся.
    /// </summary>
    private static AutoRetryLoop FastRetry() =>
        new(
            static (_, _) => Task.CompletedTask,
            [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)]);

    /// <summary>
    /// Цикл, который висит на первой же паузе до отмены: проверяется остановка до попытки.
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

    private static AdminSupportRequestDetailResponse Detail(
        Guid? id = null,
        SupportRequestStatus status = SupportRequestStatus.AwaitingSupport,
        bool hasUnread = false,
        string fullName = "Ева Клиентова",
        string email = "eva@example.com",
        UserRole role = UserRole.Customer,
        bool isActive = true,
        bool isEmailVerified = true,
        SupportTopic topic = SupportTopic.Payment,
        IReadOnlyList<AdminSupportMessageResponse>? messages = null,
        IReadOnlyList<AdminSupportRecentBookingResponse>? bookings = null,
        DateTimeOffset? createdAt = null) => new(
        id ?? RequestId,
        topic,
        status,
        hasUnread,
        createdAt ?? CreatedAt,
        LastMessageAt,
        status == SupportRequestStatus.Closed ? LastMessageAt : null,
        new AdminSupportCustomerDetailResponse(
            CustomerId,
            email,
            fullName,
            role,
            isActive,
            isEmailVerified,
            CreatedAt),
        bookings ?? [],
        messages ?? []);

    private static AdminSupportMessageResponse Message(
        Guid? id = null,
        SupportMessageSender sender = SupportMessageSender.Customer,
        string body = "Не могу отменить запись",
        AdminSupportMessageAuthorResponse? author = null,
        DateTimeOffset? createdAt = null) => new(
        id ?? MessageId,
        sender,
        body,
        createdAt ?? LastMessageAt,
        author);

    private static AdminSupportMessageAuthorResponse Author(
        string fullName = "Админ Поддержки",
        string email = "admin@example.com") => new(
        AuthorId,
        email,
        fullName,
        UserRole.Admin);

    private static AdminSupportRecentBookingResponse Booking(
        string salonTimeZoneId = "Europe/Moscow",
        BookingStatus status = BookingStatus.Confirmed,
        Guid? id = null) => new(
        id ?? BookingId,
        new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero),
        status,
        "Стрижка",
        "Игорь Мастер",
        "Салон на Тверской",
        salonTimeZoneId);

    private static BarberSearchApiException ApiError(HttpStatusCode statusCode, string errorCode) =>
        new(statusCode, "Request failed.", [errorCode], new Dictionary<string, string[]>());

    /// <summary>
    /// Часы с фиксированным моментом: даты карточки не зависят от времени запуска.
    /// </summary>
    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Moment { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Moment;
    }

    /// <summary>
    /// Собранная карточка: сессия с парой, подменённый клиент обращений и ViewModel.
    /// </summary>
    private sealed class Harness
    {
        public Harness(
            bool withTokens = true,
            AutoRetryLoop? autoRetry = null)
        {
            Store = new FakeTokenStore
            {
                Tokens = withTokens ? new StoredTokens("access-1", "refresh-1") : null,
            };
            Session = new TokenSession(Store);
            Clock = new FixedTimeProvider(Now);

            ViewModel = new AdminSupportRequestViewModel(
                Api,
                Session,
                Clock,
                autoRetry);
        }

        public FakeTokenStore Store { get; }

        public TokenSession Session { get; }

        public FixedTimeProvider Clock { get; }

        public FakeAdminSupportApi Api { get; } = new();

        public AdminSupportRequestViewModel ViewModel { get; }

        public async Task InitializeAsync()
        {
            ViewModel.Initialize(RequestId);

            await ViewModel.InitializeAsync();
        }

        public async Task InitializeWithDetailAsync(AdminSupportRequestDetailResponse detail)
        {
            Api.GetRequest = _ => Task.FromResult(detail);

            await InitializeAsync();
        }
    }

    /// <summary>
    /// Подменённый клиент админской поддержки: запоминает аргументы и отдаёт ответы делегатов.
    /// </summary>
    private sealed class FakeAdminSupportApi : IAdminSupportApi
    {
        public int GetCalls { get; private set; }

        public List<Guid> GetIds { get; } = [];

        public Func<Guid, Task<AdminSupportRequestDetailResponse>> GetRequest { get; set; } =
            _ => Task.FromResult(Detail());

        public int SendCalls { get; private set; }

        public List<SentMessage> Sends { get; } = [];

        public Func<Guid, string, string, Task<AdminSupportMessageResponse>> Send { get; set; } =
            (_, body, _) => Task.FromResult(Message(
                id: OperatorMessageId,
                sender: SupportMessageSender.Operator,
                body: body,
                author: Author()));

        public int MarkReadCalls { get; private set; }

        public List<Guid> MarkReadIds { get; } = [];

        public Func<Guid, Task> MarkRead { get; set; } = _ => Task.CompletedTask;

        public int CloseCalls { get; private set; }

        public List<Guid> ClosedRequestIds { get; } = [];

        public Func<Guid, Task<AdminSupportRequestDetailResponse>> Close { get; set; } =
            _ => Task.FromResult(Detail(status: SupportRequestStatus.Closed));

        public int ReopenCalls { get; private set; }

        public List<Guid> ReopenedRequestIds { get; } = [];

        public Func<Guid, Task<AdminSupportRequestDetailResponse>> Reopen { get; set; } =
            _ => Task.FromResult(Detail());

        public Task<PagedResponse<AdminSupportRequestSummaryResponse>> GetRequestsAsync(
                AdminSupportFilter filter,
                string? cursor,
                int pageSize,
                CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Карточка не читает очередь.");

        public Task<AdminSupportRequestDetailResponse> GetRequestAsync(
            Guid requestId,
            CancellationToken cancellationToken = default)
        {
            GetCalls++;
            GetIds.Add(requestId);

            return GetRequest(requestId);
        }

        public Task<AdminSupportMessageResponse> SendMessageAsync(
            Guid requestId,
            string body,
            string clientMessageId,
            CancellationToken cancellationToken = default)
        {
            SendCalls++;
            Sends.Add(new SentMessage(requestId, body, clientMessageId));

            return Send(requestId, body, clientMessageId);
        }

        public Task MarkReadAsync(Guid requestId, CancellationToken cancellationToken = default)
        {
            MarkReadCalls++;
            MarkReadIds.Add(requestId);

            return MarkRead(requestId);
        }

        public Task<AdminSupportRequestDetailResponse> CloseRequestAsync(
            Guid requestId,
            CancellationToken cancellationToken = default)
        {
            CloseCalls++;
            ClosedRequestIds.Add(requestId);

            return Close(requestId);
        }

        public Task<AdminSupportRequestDetailResponse> ReopenRequestAsync(
            Guid requestId,
            CancellationToken cancellationToken = default)
        {
            ReopenCalls++;
            ReopenedRequestIds.Add(requestId);

            return Reopen(requestId);
        }
    }

    /// <summary>
    /// Запомненная отправка ответа: обращение, текст и ключ идемпотентности.
    /// </summary>
    private sealed record SentMessage(Guid RequestId, string Body, string ClientMessageId);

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
