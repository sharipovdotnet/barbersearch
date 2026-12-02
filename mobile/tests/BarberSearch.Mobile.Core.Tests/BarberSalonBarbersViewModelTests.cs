using System.Net;
using BarberSearch.Contracts.Salons.CreateSalon;
using BarberSearch.Contracts.Salons.GetSalonBarbers;
using BarberSearch.Contracts.Salons.UpdateSalonContactInfo;
using BarberSearch.Contracts.Salons.UpdateSalonLocation;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Salons;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки страницы «Мастера салона»: состав и открепление.
/// </summary>
/// <remarks>
/// <para>
/// Циклы повтора приходят готовыми циклами без настоящих пауз, поэтому автоповтор
/// проверяется без ожидания таймеров. Клиент подменён интерфейсом
/// <see cref="ISalonsApi"/>: ни один тест не ходит в сеть.
/// </para>
/// <para>
/// Отдельно проверяются границы, которые видит человек: повторное нажатие не дублирует
/// запрос, владельца салона нельзя открепить, а <c>404</c>/<c>409</c> перечитывают состав.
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

    [Fact]
    public async Task Detach_Success_ReloadsListAndRaisesChanged()
    {
        var harness = new Harness(ownerUserId: BarberCabinetFixtures.CustomerId);
        var detached = false;

        harness.Api.Barbers = (_, _) => Task.FromResult<IReadOnlyList<SalonBarberResponse>>(
            detached
                ? [Barber(userId: BarberCabinetFixtures.CustomerId)]
                : [Barber(userId: BarberCabinetFixtures.CustomerId), Barber(SecondBarberProfileId, SecondUserId, "Иван Петров")]);
        harness.Api.Remove = (_, _, _) =>
        {
            detached = true;

            return Task.CompletedTask;
        };

        var viewModel = harness.ViewModel;

        await viewModel.ActivateAsync();

        string? changed = null;

        viewModel.Changed += (_, text) => changed = text;

        await viewModel.DetachCommand.ExecuteAsync(viewModel.Barbers[1]);

        Assert.Equal("Мастер откреплён.", changed);
        Assert.Equal(2, harness.Api.BarbersSalonIds.Count);
        Assert.Single(viewModel.Barbers);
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
    /// Строка состава для подменённого клиента.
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
    /// Собранная страница: подменённый клиент и цикл повтора.
    /// </summary>
    private sealed class Harness
    {
        /// <summary>
        /// Создаёт страницу, привязанную к салону из «Моих салонов».
        /// </summary>
        /// <param name="barbersRetry">Цикл повтора состава.</param>
        /// <param name="ownerUserId">Владелец салона.</param>
        public Harness(
            AutoRetryLoop? barbersRetry = null,
            Guid? ownerUserId = null)
        {
            ViewModel = new BarberSalonBarbersViewModel(Api, barbersRetry);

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

        public Func<Guid, Guid, CancellationToken, Task> Remove { get; set; } =
            static (_, _, _) => Task.CompletedTask;

        public List<Guid> BarbersSalonIds { get; } = [];

        public List<(Guid SalonId, Guid BarberProfileId)> RemoveRequests { get; } = [];

        public async Task<IReadOnlyList<SalonBarberResponse>> GetBarbersAsync(
            Guid salonId,
            CancellationToken cancellationToken = default)
        {
            BarbersSalonIds.Add(salonId);

            return await Barbers(salonId, cancellationToken);
        }

        public Task<IReadOnlyList<SalonBarberResponse>> SearchBarberCandidatesAsync(
            Guid salonId,
            string? search,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Страница состава не ищет кандидатов.");

        public Task AddBarberAsync(
            Guid salonId,
            Guid barberProfileId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("Страница состава не прикрепляет мастеров.");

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
    }
}
