using System.Net;
using BarberSearch.Contracts.BarberProfiles.BarberSchedule;
using BarberSearch.Contracts.Salons.CreateSalon;
using BarberSearch.Contracts.Salons.GetSalonBarbers;
using BarberSearch.Contracts.Salons.UpdateSalonContactInfo;
using BarberSearch.Contracts.Salons.UpdateSalonLocation;
using BarberSearch.Contracts.Salons.UpdateSalonWorkingHours;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Salons;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки страницы «Мастера салона»: состав, поиск кандидатов с паузой, прикрепление и
/// открепление.
/// </summary>
/// <remarks>
/// <para>
/// Пауза поиска приходит делегатом, циклы повтора — готовыми циклами без настоящих пауз,
/// поэтому debounce и автоповтор проверяются без ожидания таймеров. Клиент подменён
/// интерфейсом <see cref="ISalonsApi"/>: ни один тест не ходит в сеть.
/// </para>
/// <para>
/// Отдельно проверяются границы, которые видит человек: короткая строка не уходит на
/// сервер, повторное нажатие не дублирует запрос, ручной повтор упавшего поиска обходится
/// без расписания автоповтора, владельца салона нельзя открепить, а <c>404</c>/<c>409</c>
/// перечитывают состав.
/// </para>
/// </remarks>
public sealed class BarberSalonBarbersViewModelTests
{
    private static readonly Guid SecondBarberProfileId =
        Guid.Parse("9e100000-0000-4000-8000-0000000000e1");

    private static readonly Guid SecondUserId =
        Guid.Parse("9e100000-0000-4000-8000-0000000000c3");

    [Fact]
    public async Task ActivateAsync_LoadsBarbersInServerOrder()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = new Harness(ownerUserId: BarberCabinetFixtures.CustomerId);

        harness.Api.Barbers = async (_, cancellationToken) =>
        {
            await gate.Task.WaitAsync(cancellationToken);

            return
            [
                Barber(userId: BarberCabinetFixtures.CustomerId),
                Barber(
                    SecondBarberProfileId,
                    SecondUserId,
                    "Иван Петров",
                    isVerified: false),
            ];
        };

        var activation = harness.ViewModel.ActivateAsync();

        Assert.True(harness.ViewModel.IsFirstLoading);

        gate.SetResult();

        await activation;

        var viewModel = harness.ViewModel;

        Assert.False(viewModel.IsFirstLoading);
        Assert.Null(viewModel.ErrorMessage);
        Assert.False(viewModel.HasError);
        Assert.False(viewModel.ShowEmpty);
        Assert.Equal(2, viewModel.Barbers.Count);
        Assert.Equal(
            BarberCabinetFixtures.SalonId,
            Assert.Single(harness.Api.BarbersSalonIds));

        var owner = viewModel.Barbers[0];

        Assert.Equal(BarberCabinetFixtures.BarberProfileId, owner.BarberProfileId);
        Assert.True(owner.IsOwner);
        Assert.False(owner.CanDetach);
        Assert.Equal("Владелец", owner.OwnerBadgeText);
        Assert.Equal(string.Empty, owner.StatusText);

        var second = viewModel.Barbers[1];

        Assert.Equal(SecondBarberProfileId, second.BarberProfileId);
        Assert.False(second.IsOwner);
        Assert.True(second.CanDetach);
        Assert.Equal(string.Empty, second.OwnerBadgeText);
        Assert.Equal("Не подтверждён", second.StatusText);
    }

    [Fact]
    public async Task ActivateAsync_EmptyList_ShowsEmptyState()
    {
        var harness = new Harness();

        await harness.ViewModel.ActivateAsync();

        Assert.True(harness.ViewModel.ShowEmpty);
        Assert.Empty(harness.ViewModel.Barbers);
        Assert.Null(harness.ViewModel.ErrorMessage);
        Assert.Null(harness.ViewModel.ActionError);
    }

    [Fact]
    public async Task ActivateAsync_TransportFailure_ShowsNetworkErrorAndRetries()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = new Harness(barbersRetry: BarberCabinetRetry.Gated(gate.Task));
        var calls = 0;

        harness.Api.Barbers = (_, _) =>
        {
            calls++;

            return calls == 1
                ? Task.FromException<IReadOnlyList<SalonBarberResponse>>(
                    new HttpRequestException("offline"))
                : Task.FromResult<IReadOnlyList<SalonBarberResponse>>([Barber()]);
        };

        await harness.ViewModel.ActivateAsync();

        Assert.Equal(
            "Нет связи с сервером. Проверьте подключение и повторите попытку.",
            harness.ViewModel.ErrorMessage);
        Assert.True(harness.ViewModel.HasError);

        gate.SetResult();

        await harness.ViewModel.BarbersRetryCompletion;

        Assert.Equal(2, calls);
        Assert.Null(harness.ViewModel.ErrorMessage);
        Assert.Single(harness.ViewModel.Barbers);
        Assert.False(harness.ViewModel.ShowEmpty);
        Assert.False(harness.ViewModel.BarbersAutoRetry.IsRunning);
    }

    [Fact]
    public async Task ActivateAsync_Forbidden_ShowsAccessErrorAndDoesNotRetry()
    {
        var harness = new Harness(barbersRetry: BarberCabinetRetry.Fast());
        var calls = 0;

        harness.Api.Barbers = (_, _) =>
        {
            calls++;

            return Task.FromException<IReadOnlyList<SalonBarberResponse>>(
                BarberCabinetApiError.Create(HttpStatusCode.Forbidden, "auth.forbidden"));
        };

        await harness.ViewModel.ActivateAsync();

        Assert.Equal("Нет доступа к салону.", harness.ViewModel.ErrorMessage);
        Assert.True(harness.ViewModel.HasError);
        Assert.False(harness.ViewModel.ShowEmpty);
        Assert.Equal(1, calls);
        Assert.Equal(0, harness.ViewModel.BarbersAutoRetry.Attempts);
        Assert.False(harness.ViewModel.BarbersAutoRetry.IsRunning);
    }

    [Fact]
    public async Task Deactivate_CancelsInFlightLoadWithoutError()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = new Harness();

        harness.Api.Barbers = async (_, cancellationToken) =>
        {
            await gate.Task.WaitAsync(cancellationToken);

            return [Barber()];
        };

        var activation = harness.ViewModel.ActivateAsync();

        Assert.True(harness.ViewModel.IsFirstLoading);

        harness.ViewModel.Deactivate();

        await activation;

        Assert.False(harness.ViewModel.IsFirstLoading);
        Assert.Empty(harness.ViewModel.Barbers);
        Assert.Null(harness.ViewModel.ErrorMessage);
        Assert.Equal(0, harness.ViewModel.BarbersAutoRetry.Attempts);
    }

    [Theory]
    [InlineData(true, true, "")]
    [InlineData(true, false, "Не подтверждён")]
    [InlineData(false, true, "Выключен")]
    [InlineData(false, false, "Выключен")]
    public void SalonBarberItem_StatusText_ReflectsProfileState(
        bool isActive,
        bool isVerified,
        string expected)
    {
        var item = new SalonBarberItem(
            Barber(isActive: isActive, isVerified: isVerified),
            BarberCabinetFixtures.CustomerId);

        Assert.Equal(expected, item.StatusText);
    }

    [Fact]
    public void SalonBarberItem_OwnerOfSalon_CannotBeDetached()
    {
        var item = new SalonBarberItem(
            Barber(userId: BarberCabinetFixtures.CustomerId),
            BarberCabinetFixtures.CustomerId);

        Assert.True(item.IsOwner);
        Assert.False(item.CanDetach);
        Assert.Equal("Владелец", item.OwnerBadgeText);
    }

    [Fact]
    public void SalonBarberItem_OtherBarber_CanBeDetached()
    {
        var item = new SalonBarberItem(
            Barber(),
            BarberCabinetFixtures.SecondCustomerId);

        Assert.False(item.IsOwner);
        Assert.True(item.CanDetach);
        Assert.Equal(string.Empty, item.OwnerBadgeText);
    }

    [Fact]
    public void SalonBarberItem_SalonWithoutOwner_HasNoOwner()
    {
        var item = new SalonBarberItem(Barber(), null);

        Assert.False(item.IsOwner);
        Assert.True(item.CanDetach);
        Assert.Equal(string.Empty, item.OwnerBadgeText);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("ab")]
    [InlineData("  ab  ")]
    public void Search_BelowMinimum_ShowsHintWithoutRequest(string search)
    {
        var harness = new Harness();

        harness.ViewModel.SearchText = search;

        Assert.False(harness.ViewModel.CanSearchCandidates);
        Assert.Equal(
            "Введите хотя бы 3 символа.",
            harness.ViewModel.CandidatesHint);
        Assert.Empty(harness.Api.CandidateQueries);
        Assert.False(harness.ViewModel.IsLoadingCandidates);
        Assert.False(harness.ViewModel.HasCandidates);
    }

    [Fact]
    public async Task Search_WhitespaceOnly_ClearsHint()
    {
        var harness = new Harness();

        harness.ViewModel.SearchText = "   ";

        await harness.ViewModel.CandidatesOperation;

        Assert.Equal(string.Empty, harness.ViewModel.CandidatesHint);
        Assert.Empty(harness.Api.CandidateQueries);
    }

    [Fact]
    public async Task Search_ExactlyThreeCharacters_LoadsCandidates()
    {
        var harness = new Harness();

        harness.Api.Candidates = (_, _, _) =>
            Task.FromResult<IReadOnlyList<SalonBarberResponse>>([Barber(isVerified: false)]);

        harness.ViewModel.SearchText = "abc";

        await harness.ViewModel.CandidatesOperation;

        var call = Assert.Single(harness.Api.CandidateQueries);

        Assert.Equal(BarberCabinetFixtures.SalonId, call.SalonId);
        Assert.Equal("abc", call.Search);
        Assert.False(harness.ViewModel.IsLoadingCandidates);
        Assert.True(harness.ViewModel.HasCandidates);
        Assert.Equal("Не подтверждён", harness.ViewModel.Candidates[0].StatusText);
        Assert.Equal(string.Empty, harness.ViewModel.CandidatesHint);
    }

    [Fact]
    public async Task Search_NoMatches_ShowsNoCandidatesHint()
    {
        var harness = new Harness();

        harness.ViewModel.SearchText = "zzz";

        await harness.ViewModel.CandidatesOperation;

        Assert.Equal(
            "Ничего не найдено. Уточните имя или email.",
            harness.ViewModel.CandidatesHint);
        Assert.False(harness.ViewModel.HasCandidates);
        Assert.Single(harness.Api.CandidateQueries);
    }

    [Fact]
    public async Task Search_EmptyText_ClearsCandidatesAndHint()
    {
        var harness = new Harness();

        harness.Api.Candidates = (_, _, _) =>
            Task.FromResult<IReadOnlyList<SalonBarberResponse>>([Barber()]);

        harness.ViewModel.SearchText = "abc";

        await harness.ViewModel.CandidatesOperation;

        Assert.True(harness.ViewModel.HasCandidates);

        harness.ViewModel.SearchText = string.Empty;

        Assert.Empty(harness.ViewModel.Candidates);
        Assert.False(harness.ViewModel.HasCandidates);
        Assert.Equal(string.Empty, harness.ViewModel.CandidatesHint);
        Assert.Single(harness.Api.CandidateQueries);
    }

    [Fact]
    public async Task Search_NewQuery_CancelsPreviousRequest()
    {
        var harness = new Harness();

        harness.Api.Candidates = (_, query, cancellationToken) => query == "abc"
            ? WaitForCancellationAsync(cancellationToken)
            : Task.FromResult<IReadOnlyList<SalonBarberResponse>>(
                [Barber(displayName: "Иван Петров")]);

        harness.ViewModel.SearchText = "abc";

        Assert.Single(harness.Api.CandidateQueries);

        harness.ViewModel.SearchText = "abcd";

        await harness.ViewModel.CandidatesOperation;

        Assert.Equal(2, harness.Api.CandidateQueries.Count);
        Assert.Equal("abc", harness.Api.CandidateQueries[0].Search);
        Assert.Equal("abcd", harness.Api.CandidateQueries[1].Search);
        Assert.Single(harness.ViewModel.Candidates);
        Assert.Equal("Иван Петров", harness.ViewModel.Candidates[0].DisplayName);
    }

    [Fact]
    public async Task Search_TransportFailure_RetriesSameQuery()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = new Harness(candidatesRetry: BarberCabinetRetry.Gated(gate.Task));
        var calls = 0;

        harness.Api.Candidates = (_, _, _) =>
        {
            calls++;

            return calls == 1
                ? Task.FromException<IReadOnlyList<SalonBarberResponse>>(
                    new HttpRequestException("offline"))
                : Task.FromResult<IReadOnlyList<SalonBarberResponse>>([Barber()]);
        };

        await harness.ViewModel.ActivateAsync();

        harness.ViewModel.SearchText = "abc";

        await harness.ViewModel.CandidatesOperation;

        Assert.Equal(
            "Нет связи с сервером. Проверьте подключение и повторите попытку.",
            harness.ViewModel.CandidatesError);

        gate.SetResult();

        await harness.ViewModel.CandidatesRetryCompletion;

        Assert.Equal(2, calls);
        Assert.All(
            harness.Api.CandidateQueries,
            call => Assert.Equal("abc", call.Search));
        Assert.Null(harness.ViewModel.CandidatesError);
        Assert.Single(harness.ViewModel.Candidates);
        Assert.False(harness.ViewModel.CandidatesAutoRetry.IsRunning);
    }

    [Fact]
    public async Task RetryCandidates_FailedSearch_StopsAutoRetryAndSearchesAgain()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = new Harness(candidatesRetry: BarberCabinetRetry.Gated(gate.Task));
        var calls = 0;

        harness.Api.Candidates = (_, _, _) =>
        {
            calls++;

            return calls == 1
                ? Task.FromException<IReadOnlyList<SalonBarberResponse>>(
                    BarberCabinetApiError.Create(HttpStatusCode.InternalServerError))
                : Task.FromResult<IReadOnlyList<SalonBarberResponse>>([Barber()]);
        };

        await harness.ViewModel.ActivateAsync();

        harness.ViewModel.SearchText = "abc";

        await harness.ViewModel.CandidatesOperation;

        Assert.Equal("Не удалось найти мастеров.", harness.ViewModel.CandidatesError);
        Assert.True(harness.ViewModel.CandidatesAutoRetry.IsRunning);

        harness.ViewModel.RetryCandidatesCommand.Execute(null);

        await harness.ViewModel.CandidatesOperation;

        Assert.Equal(2, calls);
        Assert.Null(harness.ViewModel.CandidatesError);
        Assert.False(harness.ViewModel.HasCandidatesError);
        Assert.Single(harness.ViewModel.Candidates);
        Assert.False(harness.ViewModel.CandidatesAutoRetry.IsRunning);
        Assert.All(
            harness.Api.CandidateQueries,
            call => Assert.Equal("abc", call.Search));

        gate.SetResult();
    }

    [Fact]
    public async Task Attach_Success_ReloadsListClearsSearchAndRaisesChanged()
    {
        var harness = new Harness(ownerUserId: BarberCabinetFixtures.CustomerId);
        var attached = false;

        harness.Api.Barbers = (_, _) => Task.FromResult<IReadOnlyList<SalonBarberResponse>>(
            attached
                ? [Barber(userId: BarberCabinetFixtures.CustomerId), Barber(SecondBarberProfileId, SecondUserId, "Иван Петров")]
                : [Barber(userId: BarberCabinetFixtures.CustomerId)]);
        harness.Api.Candidates = (_, _, _) => Task.FromResult<IReadOnlyList<SalonBarberResponse>>(
            [Barber(SecondBarberProfileId, SecondUserId, "Иван Петров")]);
        harness.Api.Add = (_, _, _) =>
        {
            attached = true;

            return Task.CompletedTask;
        };

        var viewModel = harness.ViewModel;

        await viewModel.ActivateAsync();

        viewModel.SearchText = "abc";

        await viewModel.CandidatesOperation;

        var item = Assert.Single(viewModel.Candidates);
        string? changed = null;

        viewModel.Changed += (_, text) => changed = text;

        await viewModel.AttachCommand.ExecuteAsync(item);

        Assert.Equal("Мастер добавлен: Иван Петров.", changed);
        Assert.Equal(2, harness.Api.BarbersSalonIds.Count);
        Assert.Equal(2, viewModel.Barbers.Count);
        Assert.Empty(viewModel.Candidates);
        Assert.Equal(string.Empty, viewModel.SearchText);
        Assert.Equal(string.Empty, viewModel.CandidatesHint);
        Assert.False(viewModel.IsBusy);
        Assert.Null(viewModel.ActionError);
        Assert.False(viewModel.HasActionError);

        var request = Assert.Single(harness.Api.AddRequests);

        Assert.Equal(BarberCabinetFixtures.SalonId, request.SalonId);
        Assert.Equal(SecondBarberProfileId, request.BarberProfileId);
    }

    [Fact]
    public async Task Attach_Duplicate409_ShowsReasonAndReloads()
    {
        var harness = new Harness();
        var searches = 0;

        harness.Api.Candidates = (_, _, _) =>
        {
            searches++;

            return Task.FromResult<IReadOnlyList<SalonBarberResponse>>(
                [Barber(SecondBarberProfileId, SecondUserId)]);
        };
        harness.Api.Add = (_, _, _) => Task.FromException(
            BarberCabinetApiError.Create(
                HttpStatusCode.Conflict,
                SalonBarberText.DuplicateCode));

        var viewModel = harness.ViewModel;

        await viewModel.ActivateAsync();

        viewModel.SearchText = "abc";

        await viewModel.CandidatesOperation;

        var changed = 0;

        viewModel.Changed += (_, _) => changed++;

        await viewModel.AttachCommand.ExecuteAsync(viewModel.Candidates[0]);

        Assert.Equal("Этот мастер уже работает в салоне.", viewModel.ActionError);
        Assert.True(viewModel.HasActionError);
        Assert.Equal(0, changed);
        Assert.Equal(2, harness.Api.BarbersSalonIds.Count);
        Assert.Equal(2, searches);
        Assert.False(viewModel.IsBusy);

        viewModel.DismissActionErrorCommand.Execute(null);

        Assert.Null(viewModel.ActionError);
        Assert.False(viewModel.HasActionError);
    }

    [Fact]
    public async Task Attach_Inactive409_ExplainsDisabledProfile()
    {
        var harness = new Harness();

        harness.Api.Candidates = (_, _, _) =>
            Task.FromResult<IReadOnlyList<SalonBarberResponse>>([Barber()]);
        harness.Api.Add = (_, _, _) => Task.FromException(
            BarberCabinetApiError.Create(HttpStatusCode.Conflict, SalonBarberText.InactiveCode));

        var viewModel = harness.ViewModel;

        await viewModel.ActivateAsync();

        viewModel.SearchText = "abc";

        await viewModel.CandidatesOperation;

        await viewModel.AttachCommand.ExecuteAsync(viewModel.Candidates[0]);

        Assert.Equal(
            "Профиль мастера выключен: его нельзя прикрепить к салону.",
            viewModel.ActionError);
    }

    [Fact]
    public async Task Attach_NotFound_ExplainsMissingSalonAndReloads()
    {
        var harness = new Harness();

        harness.Api.Candidates = (_, _, _) =>
            Task.FromResult<IReadOnlyList<SalonBarberResponse>>([Barber()]);
        harness.Api.Add = (_, _, _) => Task.FromException(
            BarberCabinetApiError.Create(HttpStatusCode.NotFound));

        var viewModel = harness.ViewModel;

        await viewModel.ActivateAsync();

        viewModel.SearchText = "abc";

        await viewModel.CandidatesOperation;

        await viewModel.AttachCommand.ExecuteAsync(viewModel.Candidates[0]);

        Assert.Equal("Салон больше не доступен.", viewModel.ActionError);
        Assert.Equal(2, harness.Api.BarbersSalonIds.Count);
    }

    [Fact]
    public async Task Attach_Forbidden_ExplainsAccessAndDoesNotReload()
    {
        var harness = new Harness();

        harness.Api.Candidates = (_, _, _) =>
            Task.FromResult<IReadOnlyList<SalonBarberResponse>>([Barber()]);
        harness.Api.Add = (_, _, _) => Task.FromException(
            BarberCabinetApiError.Create(HttpStatusCode.Forbidden, SalonBarberText.ForbiddenCode));

        var viewModel = harness.ViewModel;

        await viewModel.ActivateAsync();

        viewModel.SearchText = "abc";

        await viewModel.CandidatesOperation;

        await viewModel.AttachCommand.ExecuteAsync(viewModel.Candidates[0]);

        Assert.Equal("Нет доступа к салону.", viewModel.ActionError);
        Assert.Single(harness.Api.BarbersSalonIds);
    }

    [Fact]
    public async Task Attach_TransportFailure_ShowsNetworkError()
    {
        var harness = new Harness();

        harness.Api.Candidates = (_, _, _) =>
            Task.FromResult<IReadOnlyList<SalonBarberResponse>>([Barber()]);
        harness.Api.Add = (_, _, _) =>
            Task.FromException(new HttpRequestException("offline"));

        var viewModel = harness.ViewModel;

        await viewModel.ActivateAsync();

        viewModel.SearchText = "abc";

        await viewModel.CandidatesOperation;

        await viewModel.AttachCommand.ExecuteAsync(viewModel.Candidates[0]);

        Assert.Equal(
            "Нет связи с сервером. Проверьте подключение и повторите попытку.",
            viewModel.ActionError);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task Attach_DoubleTap_SendsSingleRequest()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = new Harness();

        harness.Api.Candidates = (_, _, _) =>
            Task.FromResult<IReadOnlyList<SalonBarberResponse>>([Barber()]);
        harness.Api.Add = (_, _, _) => gate.Task;

        var viewModel = harness.ViewModel;

        await viewModel.ActivateAsync();

        viewModel.SearchText = "abc";

        await viewModel.CandidatesOperation;

        var item = viewModel.Candidates[0];
        var first = viewModel.AttachCommand.ExecuteAsync(item);

        Assert.True(viewModel.IsBusy);

        await viewModel.AttachCommand.ExecuteAsync(item);

        Assert.Single(harness.Api.AddRequests);

        gate.SetResult();

        await first;

        Assert.Single(harness.Api.AddRequests);
    }

    [Fact]
    public async Task Attach_Cancelled_DoesNotShowActionError()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var harness = new Harness();

        harness.Api.Candidates = (_, _, _) =>
            Task.FromResult<IReadOnlyList<SalonBarberResponse>>([Barber()]);
        harness.Api.Add = async (_, _, cancellationToken) =>
        {
            await gate.Task.WaitAsync(cancellationToken);
        };

        var viewModel = harness.ViewModel;

        await viewModel.ActivateAsync();

        viewModel.SearchText = "abc";

        await viewModel.CandidatesOperation;

        var attaching = viewModel.AttachCommand.ExecuteAsync(viewModel.Candidates[0]);

        Assert.True(viewModel.AttachCommand.CanBeCanceled);

        viewModel.AttachCommand.Cancel();

        await attaching;

        Assert.Null(viewModel.ActionError);
        Assert.False(viewModel.HasActionError);
        Assert.False(viewModel.IsBusy);
        Assert.Single(harness.Api.BarbersSalonIds);
    }

    [Theory]
    [InlineData("master@example.com", true)]
    [InlineData("  master@example.com  ", true)]
    [InlineData("a.b+tag@sub.example.co", true)]
    [InlineData("master@example", false)]
    [InlineData("master@example.c", false)]
    [InlineData("master@.com", false)]
    [InlineData("master@example..com", false)]
    [InlineData("master@@example.com", false)]
    [InlineData("master example@example.com", false)]
    [InlineData("Иван Петров", false)]
    public void Search_EmailShape_ControlsAddByEmail(string search, bool expected)
    {
        var harness = new Harness();

        harness.ViewModel.SearchText = search;

        Assert.Equal(expected, harness.ViewModel.HasEmailToAdd);
        Assert.Equal(expected, harness.ViewModel.CanAddByEmail);
    }

    [Fact]
    public async Task AddByEmail_Success_CallsApiClearsSearchReloadsAndRaisesChanged()
    {
        var harness = new Harness(ownerUserId: BarberCabinetFixtures.CustomerId);
        var attached = false;

        harness.Api.Barbers = (_, _) => Task.FromResult<IReadOnlyList<SalonBarberResponse>>(
            attached
                ? [Barber(userId: BarberCabinetFixtures.CustomerId), Barber(SecondBarberProfileId, SecondUserId, "Иван Петров")]
                : [Barber(userId: BarberCabinetFixtures.CustomerId)]);
        harness.Api.AddByEmail = (_, _, _) =>
        {
            attached = true;

            return Task.CompletedTask;
        };

        var viewModel = harness.ViewModel;

        await viewModel.ActivateAsync();

        viewModel.SearchText = "master@example.com";

        await viewModel.CandidatesOperation;

        Assert.True(viewModel.CanAddByEmail);

        string? changed = null;

        viewModel.Changed += (_, text) => changed = text;

        await viewModel.AddByEmailCommand.ExecuteAsync(null);

        Assert.Equal("Мастер добавлен по email: master@example.com.", changed);
        Assert.Equal(2, harness.Api.BarbersSalonIds.Count);
        Assert.Equal(2, viewModel.Barbers.Count);
        Assert.Empty(viewModel.Candidates);
        Assert.Equal(string.Empty, viewModel.SearchText);
        Assert.False(viewModel.HasEmailToAdd);
        Assert.False(viewModel.CanAddByEmail);
        Assert.False(viewModel.IsBusy);
        Assert.False(viewModel.IsAddingByEmail);
        Assert.Null(viewModel.ActionError);

        var request = Assert.Single(harness.Api.AddByEmailRequests);

        Assert.Equal(BarberCabinetFixtures.SalonId, request.SalonId);
        Assert.Equal("master@example.com", request.Email);
    }

    [Fact]
    public async Task AddByEmail_EmailNotFound404_ExplainsAndReloads()
    {
        var harness = new Harness();

        harness.Api.AddByEmail = (_, _, _) => Task.FromException(
            BarberCabinetApiError.Create(
                HttpStatusCode.NotFound,
                SalonBarberText.EmailNotFoundCode));

        var viewModel = harness.ViewModel;

        await viewModel.ActivateAsync();

        viewModel.SearchText = "unknown@example.com";

        await viewModel.CandidatesOperation;

        await viewModel.AddByEmailCommand.ExecuteAsync(null);

        Assert.Equal(
            "Пользователь с таким email не найден. Проверьте адрес.",
            viewModel.ActionError);
        Assert.True(viewModel.HasActionError);
        Assert.Equal(2, harness.Api.BarbersSalonIds.Count);
        Assert.Equal("unknown@example.com", viewModel.SearchText);
        Assert.False(viewModel.IsBusy);
        Assert.False(viewModel.IsAddingByEmail);
    }

    [Fact]
    public async Task AddByEmail_NotBarber409_ExplainsRoleAndReloads()
    {
        var harness = new Harness();

        harness.Api.AddByEmail = (_, _, _) => Task.FromException(
            BarberCabinetApiError.Create(
                HttpStatusCode.Conflict,
                SalonBarberText.NotBarberCode));

        var viewModel = harness.ViewModel;

        await viewModel.ActivateAsync();

        viewModel.SearchText = "customer@example.com";

        await viewModel.CandidatesOperation;

        await viewModel.AddByEmailCommand.ExecuteAsync(null);

        Assert.Equal(
            "Этот пользователь не мастер — добавить его в салон нельзя.",
            viewModel.ActionError);
        Assert.Equal(2, harness.Api.BarbersSalonIds.Count);
        Assert.False(viewModel.IsAddingByEmail);
    }

    [Fact]
    public async Task AddByEmail_NotAnEmail_DoesNotReachServer()
    {
        var harness = new Harness();

        var viewModel = harness.ViewModel;

        await viewModel.ActivateAsync();

        viewModel.SearchText = "Иван Петров";

        await viewModel.CandidatesOperation;

        Assert.False(viewModel.CanAddByEmail);

        await viewModel.AddByEmailCommand.ExecuteAsync(null);

        Assert.Empty(harness.Api.AddByEmailRequests);
        Assert.Null(viewModel.ActionError);
    }

    [Theory]
    [InlineData(SalonBarberText.EmailInvalidCode, HttpStatusCode.BadRequest, "Проверьте email: адрес введён неверно.")]
    [InlineData(SalonBarberText.EmailNotFoundCode, HttpStatusCode.NotFound, "Пользователь с таким email не найден. Проверьте адрес.")]
    [InlineData(SalonBarberText.NotBarberCode, HttpStatusCode.Conflict, "Этот пользователь не мастер — добавить его в салон нельзя.")]
    [InlineData(SalonBarberText.AccountInactiveCode, HttpStatusCode.Conflict, "Учётная запись с таким email деактивирована.")]
    public void ActionError_EmailCodes_HaveOwnReason(
        string code,
        HttpStatusCode statusCode,
        string expected)
    {
        var exception = BarberCabinetApiError.Create(statusCode, code);

        Assert.Equal(expected, SalonBarberText.ActionError(exception, SalonBarberText.ActionFailed));
    }

    [Fact]
    public async Task Detach_Success_ReloadsListClearsSearchAndRaisesChanged()
    {
        var harness = new Harness(ownerUserId: BarberCabinetFixtures.CustomerId);
        var detached = false;

        harness.Api.Barbers = (_, _) => Task.FromResult<IReadOnlyList<SalonBarberResponse>>(
            detached
                ? [Barber(userId: BarberCabinetFixtures.CustomerId)]
                : [Barber(userId: BarberCabinetFixtures.CustomerId), Barber(SecondBarberProfileId, SecondUserId, "Иван Петров")]);
        harness.Api.Candidates = (_, _, _) =>
            Task.FromResult<IReadOnlyList<SalonBarberResponse>>([Barber()]);
        harness.Api.Remove = (_, _, _) =>
        {
            detached = true;

            return Task.CompletedTask;
        };

        var viewModel = harness.ViewModel;

        await viewModel.ActivateAsync();

        viewModel.SearchText = "abc";

        await viewModel.CandidatesOperation;

        string? changed = null;

        viewModel.Changed += (_, text) => changed = text;

        await viewModel.DetachCommand.ExecuteAsync(viewModel.Barbers[1]);

        Assert.Equal("Мастер откреплён.", changed);
        Assert.Equal(2, harness.Api.BarbersSalonIds.Count);
        Assert.Single(viewModel.Barbers);
        Assert.Empty(viewModel.Candidates);
        Assert.Equal(string.Empty, viewModel.SearchText);
        Assert.False(viewModel.IsBusy);

        var request = Assert.Single(harness.Api.RemoveRequests);

        Assert.Equal(SecondBarberProfileId, request.BarberProfileId);
    }

    [Fact]
    public async Task Detach_OwnerCode409_ExplainsOwnerAndReloads()
    {
        var harness = new Harness();

        harness.Api.Barbers = (_, _) => Task.FromResult<IReadOnlyList<SalonBarberResponse>>(
            [Barber(SecondBarberProfileId, SecondUserId)]);
        harness.Api.Remove = (_, _, _) => Task.FromException(
            BarberCabinetApiError.Create(HttpStatusCode.Conflict, SalonBarberText.OwnerCode));

        var viewModel = harness.ViewModel;

        await viewModel.ActivateAsync();

        await viewModel.DetachCommand.ExecuteAsync(viewModel.Barbers[0]);

        Assert.Equal(
            "Владельца салона нельзя убрать из его салона.",
            viewModel.ActionError);
        Assert.Equal(2, harness.Api.BarbersSalonIds.Count);
        Assert.False(viewModel.IsBusy);
    }

    [Fact]
    public async Task Detach_RemovedNotFound_ExplainsGoneAndReloads()
    {
        var harness = new Harness();

        harness.Api.Barbers = (_, _) => Task.FromResult<IReadOnlyList<SalonBarberResponse>>(
            [Barber(SecondBarberProfileId, SecondUserId)]);
        harness.Api.Remove = (_, _, _) => Task.FromException(
            BarberCabinetApiError.Create(
                HttpStatusCode.NotFound,
                SalonBarberText.RemovedCode));

        var viewModel = harness.ViewModel;

        await viewModel.ActivateAsync();

        await viewModel.DetachCommand.ExecuteAsync(viewModel.Barbers[0]);

        Assert.Equal("Этот мастер уже не работает в салоне.", viewModel.ActionError);
        Assert.Equal(2, harness.Api.BarbersSalonIds.Count);
    }

    [Fact]
    public async Task Detach_OwnerOfSalon_DoesNotReachServer()
    {
        var harness = new Harness(ownerUserId: BarberCabinetFixtures.CustomerId);

        harness.Api.Barbers = (_, _) => Task.FromResult<IReadOnlyList<SalonBarberResponse>>(
            [Barber(userId: BarberCabinetFixtures.CustomerId)]);

        var viewModel = harness.ViewModel;

        await viewModel.ActivateAsync();

        var owner = Assert.Single(viewModel.Barbers);

        Assert.False(owner.CanDetach);

        await viewModel.DetachCommand.ExecuteAsync(owner);

        Assert.Empty(harness.Api.RemoveRequests);
        Assert.Null(viewModel.ActionError);
        Assert.False(viewModel.IsBusy);
    }

    /// <summary>
    /// Строка состава или кандидата для подменённого клиента.
    /// </summary>
    /// <param name="profileId">Профиль мастера.</param>
    /// <param name="userId">Учётная запись владельца профиля.</param>
    /// <param name="displayName">Имя.</param>
    /// <param name="email">Почта.</param>
    /// <param name="isActive">Профиль активен.</param>
    /// <param name="isVerified">Профиль подтверждён.</param>
    /// <returns>Ответ API.</returns>
    private static SalonBarberResponse Barber(
        Guid? profileId = null,
        Guid? userId = null,
        string displayName = "Тимур Мастеров",
        string email = "master@example.com",
        bool isActive = true,
        bool isVerified = true) =>
        new(
            profileId ?? BarberCabinetFixtures.BarberProfileId,
            userId ?? BarberCabinetFixtures.CustomerId,
            displayName,
            email,
            isActive,
            isVerified);

    /// <summary>
    /// Салон из списка «Мои салоны» с заданным владельцем.
    /// </summary>
    /// <param name="ownerUserId">Владелец салона; <c>null</c> — салон создан администратором.</param>
    /// <param name="name">Название.</param>
    /// <returns>Строка раздела.</returns>
    private static BarberSalonItem CreateSalon(
        Guid? ownerUserId = null,
        string name = "Hairo") =>
        new(BarberCabinetData.SalonSummary(name: name) with { OwnerUserId = ownerUserId });

    /// <summary>
    /// Задача, которая завершается только отменой: проверяется отмена прошлого поиска.
    /// </summary>
    /// <param name="cancellationToken">Токен запроса.</param>
    /// <returns>Задача до отмены.</returns>
    private static Task<IReadOnlyList<SalonBarberResponse>> WaitForCancellationAsync(
        CancellationToken cancellationToken)
    {
        var pending = new TaskCompletionSource<IReadOnlyList<SalonBarberResponse>>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        cancellationToken.Register(() => pending.TrySetCanceled(cancellationToken));

        return pending.Task;
    }

    /// <summary>
    /// Собранная страница: подменённый клиент, пауза поиска и циклы повтора.
    /// </summary>
    private sealed class Harness
    {
        /// <summary>
        /// Создаёт страницу, привязанную к салону из «Моих салонов».
        /// </summary>
        /// <param name="delay">Пауза поиска; по умолчанию проходит сразу.</param>
        /// <param name="barbersRetry">Цикл повтора состава.</param>
        /// <param name="candidatesRetry">Цикл повтора поиска.</param>
        /// <param name="ownerUserId">Владелец салона.</param>
        public Harness(
            Func<TimeSpan, CancellationToken, Task>? delay = null,
            AutoRetryLoop? barbersRetry = null,
            AutoRetryLoop? candidatesRetry = null,
            Guid? ownerUserId = null)
        {
            ViewModel = new BarberSalonBarbersViewModel(
                Api,
                delay ?? (static (_, _) => Task.CompletedTask),
                barbersRetry,
                candidatesRetry);

            ViewModel.Initialize(CreateSalon(ownerUserId));
        }

        /// <summary>
        /// Подменённый клиент салонов.
        /// </summary>
        public FakeSalonsApi Api { get; } = new();

        /// <summary>
        /// Проверяемая страница.
        /// </summary>
        public BarberSalonBarbersViewModel ViewModel { get; }
    }

    /// <summary>
    /// Подменённый клиент салонов: запоминает запросы и отдаёт заданные ответы.
    /// </summary>
    private sealed class FakeSalonsApi : ISalonsApi
    {
        public Func<Guid, CancellationToken, Task<IReadOnlyList<SalonBarberResponse>>> Barbers { get; set; } =
            static (_, _) => Task.FromResult<IReadOnlyList<SalonBarberResponse>>([]);

        public Func<Guid, string?, CancellationToken, Task<IReadOnlyList<SalonBarberResponse>>> Candidates { get; set; } =
            static (_, _, _) => Task.FromResult<IReadOnlyList<SalonBarberResponse>>([]);

        public Func<Guid, Guid, CancellationToken, Task> Add { get; set; } =
            static (_, _, _) => Task.CompletedTask;

        public Func<Guid, string, CancellationToken, Task> AddByEmail { get; set; } =
            static (_, _, _) => Task.CompletedTask;

        public Func<Guid, Guid, CancellationToken, Task> Remove { get; set; } =
            static (_, _, _) => Task.CompletedTask;

        public List<Guid> BarbersSalonIds { get; } = [];

        public List<(Guid SalonId, string? Search)> CandidateQueries { get; } = [];

        public List<(Guid SalonId, Guid BarberProfileId)> AddRequests { get; } = [];

        public List<(Guid SalonId, string Email)> AddByEmailRequests { get; } = [];

        public List<(Guid SalonId, Guid BarberProfileId)> RemoveRequests { get; } = [];

        public async Task<IReadOnlyList<SalonBarberResponse>> GetBarbersAsync(
            Guid salonId,
            CancellationToken cancellationToken = default)
        {
            BarbersSalonIds.Add(salonId);

            return await Barbers(salonId, cancellationToken);
        }

        public async Task<IReadOnlyList<SalonBarberResponse>> SearchBarberCandidatesAsync(
            Guid salonId,
            string? search,
            CancellationToken cancellationToken = default)
        {
            CandidateQueries.Add((salonId, search));

            return await Candidates(salonId, search, cancellationToken);
        }

        public async Task AddBarberAsync(
            Guid salonId,
            Guid barberProfileId,
            CancellationToken cancellationToken = default)
        {
            AddRequests.Add((salonId, barberProfileId));

            await Add(salonId, barberProfileId, cancellationToken);
        }

        public async Task AddBarberByEmailAsync(
            Guid salonId,
            string email,
            CancellationToken cancellationToken = default)
        {
            AddByEmailRequests.Add((salonId, email));

            await AddByEmail(salonId, email, cancellationToken);
        }

        public async Task RemoveBarberAsync(
            Guid salonId,
            Guid barberProfileId,
            CancellationToken cancellationToken = default)
        {
            RemoveRequests.Add((salonId, barberProfileId));

            await Remove(salonId, barberProfileId, cancellationToken);
        }

        public Task<Guid> CreateOwnAsync(
            CreateSalonRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Страница состава не создаёт салоны.");

        public Task UpdateLocationAsync(
            Guid salonId,
            UpdateSalonLocationRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Страница состава не правит адрес салона.");

        public Task UpdateContactInfoAsync(
            Guid salonId,
            UpdateSalonContactInfoRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Страница состава не правит контакты салона.");

        public Task<IReadOnlyList<BarberScheduleDayResponse>> GetWorkingHoursAsync(
            Guid salonId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Страница состава не читает часы салона.");

        public Task<IReadOnlyList<SalonHoursViolationResponse>> UpdateWorkingHoursAsync(
            Guid salonId,
            UpdateSalonWorkingHoursRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Страница состава не задаёт часы салона.");

        public Task ClearWorkingHoursAsync(
            Guid salonId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Страница состава не снимает часы салона.");
    }
}
