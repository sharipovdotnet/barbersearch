using System.Collections.ObjectModel;
using BarberSearch.Contracts.Salons.GetSalonBarbers;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Salons;
using BarberSearch.Mobile.Core.Formatting;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels.Barber;

/// <summary>
/// Страница «Мастера салона»: состав салона и открепление.
/// </summary>
/// <remarks>
/// <para>
/// Состав — рабочий список, а не витрина: владелец видит и выключенные профили, и
/// неподтверждённых мастеров, иначе он не понял бы, почему мастер не появляется в поиске.
/// </para>
/// <para>
/// Веб-диалог (<c>SalonBarbersDialog</c>) делится на две половины — состав и поиск
/// кандидатов, — а на телефоне остаётся только первая. Прикрепление мастера делается на
/// вебе: экран телефона читает, кто уже работает в салоне, и убирает лишних. Поиск без
/// поля ввода был бы пустой карточкой, поэтому его здесь нет вовсе; §5 AGENT.md записывает
/// это решение как осознанное расхождение с вебом.
/// </para>
/// <para>
/// Чтение состава повторяется само при транспортных и <c>5xx</c> сбоях: человек может не
/// заметить обрыв, а список без объяснения выглядел бы пустым. Повтор идёт только на
/// видимой странице.
/// </para>
/// <para>
/// После <c>204</c> состав перечитывается: ответ не несёт строк. <c>404</c>/<c>409</c>
/// значат, что список устарел (мастера прикрепили или открепили с другого устройства),
/// поэтому причина показывается, а состав обновляется — мёртвая кнопка не должна
/// предлагать действие, которое снова получит отказ. Успех объявляется через
/// <see cref="Changed"/>.
/// </para>
/// <para>
/// Владельца салона нельзя убрать: <see cref="SalonBarberItem.CanDetach"/> у него
/// <c>false</c>, кнопки нет, и команда до сервера не доходит. Сервер всё равно ответил бы
/// <c>409 salon.barbers.owner</c>, но показывать действие, которое гарантированно
/// отклонится, — хуже, чем не показывать его вовсе.
/// </para>
/// <para>
/// Признак «смотрит владелец» страница не вычисляет: его уже решил раздел
/// (<see cref="BarberSalonItem.CanEdit"/>), и первый открывает состав только у своих
/// салонов. Здесь важен другой владелец — владелец самого салона, и для него хватает
/// <see cref="BarberSalonItem.OwnerUserId"/>.
/// </para>
/// </remarks>
public sealed partial class BarberSalonBarbersViewModel : ObservableObject
{
    private readonly ISalonsApi _api;
    private readonly AutoRetryLoop _barbersAutoRetry;

    private Guid? _ownerUserId;
    private bool _isActive;
    private bool _isActivating;
    private bool _barbersLoaded;
    private CancellationTokenSource? _barbersRequest;
    private ApiFailureKind _barbersFailureKind;

    /// <summary>
    /// Создаёт страницу состава салона.
    /// </summary>
    /// <param name="api">Чтение состава и открепление мастера.</param>
    public BarberSalonBarbersViewModel(ISalonsApi api)
        : this(api, barbersAutoRetry: null)
    {
    }

    /// <summary>
    /// Создаёт страницу с подменяемым циклом повтора — для тестов.
    /// </summary>
    /// <param name="api">Чтение состава и открепление мастера.</param>
    /// <param name="barbersAutoRetry">
    /// Цикл повтора чтения состава; <c>null</c> — собственный цикл.
    /// </param>
    internal BarberSalonBarbersViewModel(
        ISalonsApi api,
        AutoRetryLoop? barbersAutoRetry = null)
    {
        ArgumentNullException.ThrowIfNull(api);

        _api = api;
        _barbersAutoRetry = barbersAutoRetry ?? new AutoRetryLoop();
    }

    /// <summary>
    /// Состав салона изменился: аргумент — текст баннера для страницы.
    /// </summary>
    /// <remarks>
    /// Поднимается только после успешного открепления: «Мастер откреплён.». Ошибка живёт в
    /// <see cref="ActionError"/> и баннер не заменяет.
    /// </remarks>
    public event EventHandler<string>? Changed;

    /// <summary>
    /// Прикреплённые к салону мастера в порядке сервера.
    /// </summary>
    public ObservableCollection<SalonBarberItem> Barbers { get; } = [];

    /// <summary>
    /// Идёт первое чтение состава: на экране индикатор.
    /// </summary>
    [ObservableProperty]
    private bool _isFirstLoading;

    /// <summary>
    /// Идёт открепление: повторные нажатия не отправляют запрос.
    /// </summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>
    /// Причина неудачи чтения состава; <c>null</c>, когда читать удалось.
    /// </summary>
    [ObservableProperty]
    private string? _errorMessage;

    /// <summary>
    /// Причина неудачи открепления.
    /// </summary>
    [ObservableProperty]
    private string? _actionError;

    /// <summary>
    /// Идентификатор салона из списка «Мои салоны».
    /// </summary>
    public Guid SalonId { get; private set; }

    /// <summary>
    /// Название салона для заголовка страницы.
    /// </summary>
    public string SalonName { get; private set; } = string.Empty;

    /// <summary>
    /// Есть ошибка чтения состава.
    /// </summary>
    public bool HasError => ErrorMessage is not null;

    /// <summary>
    /// Есть ошибка открепления.
    /// </summary>
    public bool HasActionError => ActionError is not null;

    /// <summary>
    /// Состав прочитан и пуст: страница показывает «В салоне ещё нет мастеров.».
    /// </summary>
    public bool ShowEmpty => _barbersLoaded
        && !IsFirstLoading
        && ErrorMessage is null
        && Barbers.Count == 0;

    /// <summary>
    /// Цикл повтора состава: тестам нужен счётчик попыток и завершение.
    /// </summary>
    internal AutoRetryLoop BarbersAutoRetry => _barbersAutoRetry;

    /// <summary>
    /// Завершается, когда цикл состава останавливается.
    /// </summary>
    internal Task BarbersRetryCompletion => _barbersAutoRetry.Completion;

    /// <summary>
    /// Привязывает страницу к салону из списка «Мои салоны» и сбрасывает состояние.
    /// </summary>
    /// <remarks>
    /// Запоминается и владелец салона: по нему строки помечаются бейджем, а кнопка
    /// открепления у владельца пропадает. Прошлое чтение отменяется — страница могла
    /// открыться для другого салона, и его ответы не должны попасть в новый список.
    /// </remarks>
    /// <param name="salon">Салон, для которого открыт состав.</param>
    public void Initialize(BarberSalonItem salon)
    {
        ArgumentNullException.ThrowIfNull(salon);

        SalonId = salon.SalonId;
        SalonName = salon.Name;
        _ownerUserId = salon.OwnerUserId;

        _isActive = false;
        _isActivating = false;

        _barbersAutoRetry.Stop();
        CancelBarbersRequest();

        Barbers.Clear();

        _barbersLoaded = false;
        _barbersFailureKind = ApiFailureKind.None;

        IsFirstLoading = false;
        IsBusy = false;
        ErrorMessage = null;
        ActionError = null;

        OnPropertyChanged(nameof(SalonId));
        OnPropertyChanged(nameof(SalonName));

        NotifyBarbersState();
    }

    /// <summary>
    /// Сообщает, что страница видна, и читает состав салона.
    /// </summary>
    /// <remarks>
    /// Цикл повтора запускается после чтения — по его виду решает сбой.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task ActivateAsync(CancellationToken cancellationToken = default)
    {
        _isActive = true;

        if (SalonId == Guid.Empty || _isActivating)
        {
            return;
        }

        _isActivating = true;

        try
        {
            await LoadBarbersAsync(silent: _barbersLoaded, cancellationToken);
        }
        finally
        {
            _isActivating = false;
        }

        TryStartBarbersAutoRetry();
    }

    /// <summary>
    /// Сообщает, что страница скрыта: цикл останавливается, запрос отменяется.
    /// </summary>
    /// <remarks>
    /// Показанные строки не сбрасываются: при возврате страница покажет их сразу и
    /// перечитает состав в фоне. Отмена не считается ошибкой — это решение экрана.
    /// </remarks>
    public void Deactivate()
    {
        _isActive = false;

        _barbersAutoRetry.Stop();
        CancelBarbersRequest();

        IsFirstLoading = false;
    }

    /// <summary>
    /// Перечитывает состав по кнопке «Повторить» — сразу, без паузы цикла.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task RetryAsync(CancellationToken cancellationToken)
    {
        if (SalonId == Guid.Empty || IsFirstLoading)
        {
            return;
        }

        _barbersAutoRetry.Stop();

        await LoadBarbersAsync(silent: Barbers.Count > 0, cancellationToken);

        TryStartBarbersAutoRetry();
    }

    /// <summary>
    /// Убирает ошибку открепления.
    /// </summary>
    [RelayCommand]
    private void DismissActionError() => ActionError = null;

    /// <summary>
    /// Открепляет мастера от салона.
    /// </summary>
    /// <remarks>
    /// Владелец салона не открепляется: команда проверяет
    /// <see cref="SalonBarberItem.CanDetach"/> до запроса, поэтому попытка не доходит до
    /// сервера. Кнопки у владельца в разметке тоже нет — проверка здесь страхует второй
    /// вход в команду, а не заменяет её.
    /// </remarks>
    /// <param name="item">Строка состава.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private Task DetachAsync(SalonBarberItem? item, CancellationToken cancellationToken)
    {
        if (item is null || IsBusy || SalonId == Guid.Empty || !item.CanDetach)
        {
            return Task.CompletedTask;
        }

        var barberProfileId = item.BarberProfileId;

        return RunDetachAsync(barberProfileId, cancellationToken);
    }

    /// <summary>
    /// Выполняет открепление и обновляет экран по его исходу.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="IsBusy"/> ставится до первого ожидания, поэтому второе нажатие,
    /// пришедшее из очереди UI, видит занятость и не отправляет второй запрос.
    /// </para>
    /// <para>
    /// Успех перечитывает состав: <c>204</c> не несёт строк. Ошибка <c>404</c>/<c>409</c>
    /// значит гонку с другим устройством — список перечитывается, чтобы следующее нажатие
    /// предлагало только существующие действия.
    /// </para>
    /// <para>
    /// Перечитывание не отменяется уходом со страницы: состав уже изменился на сервере, и
    /// скрытый список должен быть готов к возврату. <see cref="Changed"/> поднимается
    /// только при успехе, даже если перечитывание не удалось: действие состоялось.
    /// </para>
    /// </remarks>
    /// <param name="barberProfileId">Профиль мастера, которого убирают.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task RunDetachAsync(
        Guid barberProfileId,
        CancellationToken cancellationToken)
    {
        IsBusy = true;
        ActionError = null;

        try
        {
            await _api.RemoveBarberAsync(SalonId, barberProfileId, cancellationToken);

            _barbersAutoRetry.Stop();

            await LoadBarbersAsync(silent: true, CancellationToken.None);

            Changed?.Invoke(this, SalonBarberText.Detached);
        }
        catch (BarberSearchApiException exception) when (SalonBarberText.IsStale(exception))
        {
            ActionError = SalonBarberText.ActionError(exception, SalonBarberText.ActionFailed);

            await RefreshAfterStaleActionAsync();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Экран ушёл или человек отменил: ошибку показывать некому.
        }
        catch (Exception exception)
        {
            ActionError = SalonBarberText.ActionError(exception, SalonBarberText.ActionFailed);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Перечитывает состав после устаревшего действия.
    /// </summary>
    /// <returns>Задача обновления.</returns>
    private async Task RefreshAfterStaleActionAsync()
    {
        _barbersAutoRetry.Stop();

        await LoadBarbersAsync(silent: true, CancellationToken.None);
    }

    /// <summary>
    /// Читает состав салона и раскладывает ответ по строкам.
    /// </summary>
    /// <param name="silent">Обновление уже показанного состава.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё попытка.</returns>
    private async Task<ApiFailureKind> LoadBarbersAsync(
        bool silent,
        CancellationToken cancellationToken)
    {
        var request = StartBarbersRequest(cancellationToken);
        var token = request.Token;
        var kind = ApiFailureKind.None;

        // Тихая попытка могла отменить не закончившееся первое чтение: индикатор первого
        // чтения принадлежит отменённому запросу, и оставить его включённым значит
        // навсегда показать пустой экран со спиннером.
        if (silent)
        {
            IsFirstLoading = false;
        }
        else
        {
            IsFirstLoading = true;
            ErrorMessage = null;
        }

        try
        {
            var barbers = await _api.GetBarbersAsync(SalonId, token);

            if (!ReferenceEquals(_barbersRequest, request))
            {
                return ApiFailureKind.None;
            }

            Barbers.Clear();

            foreach (var barber in barbers)
            {
                Barbers.Add(new SalonBarberItem(barber, _ownerUserId));
            }

            _barbersLoaded = true;
            ErrorMessage = null;
            _barbersFailureKind = ApiFailureKind.None;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return ApiFailureKind.None;
        }
        catch (Exception exception)
        {
            if (!ReferenceEquals(_barbersRequest, request))
            {
                return ApiFailureKind.None;
            }

            kind = ApiFailureClassifier.Classify(exception, token);

            if (kind != ApiFailureKind.None)
            {
                _barbersFailureKind = kind;

                // Тихий повтор не стирает уже показанный состав: причина нужна только
                // пустому списку, где она объясняет отсутствие данных.
                if (Barbers.Count == 0)
                {
                    ErrorMessage = SalonBarberText.ReadError(
                        exception,
                        kind,
                        SalonBarberText.LoadFailed);
                }
            }
        }
        finally
        {
            if (ReferenceEquals(_barbersRequest, request))
            {
                _barbersRequest = null;
                IsFirstLoading = false;
            }

            NotifyBarbersState();

            request.Dispose();
        }

        if (kind.IsRetryable())
        {
            TryStartBarbersAutoRetry();
        }

        return kind;
    }

    /// <summary>
    /// Запускает цикл повтора состава, если страница видна и сбой повторяемый.
    /// </summary>
    private void TryStartBarbersAutoRetry()
    {
        if (!_isActive || !_barbersFailureKind.IsRetryable())
        {
            return;
        }

        _barbersAutoRetry.Start(RetryBarbersAsync);
    }

    /// <summary>
    /// Одна попытка цикла: перечитывает состав, не стирая показанное.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены цикла.</param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё попытка.</returns>
    private Task<ApiFailureKind> RetryBarbersAsync(CancellationToken cancellationToken) =>
        _isActive
            ? LoadBarbersAsync(silent: true, cancellationToken)
            : Task.FromResult(ApiFailureKind.None);

    /// <summary>
    /// Начинает новое чтение состава, отменяя предыдущее.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены страницы.</param>
    /// <returns>Источник с связанным токеном.</returns>
    private CancellationTokenSource StartBarbersRequest(CancellationToken cancellationToken)
    {
        _barbersRequest?.Cancel();

        var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        _barbersRequest = request;

        return request;
    }

    /// <summary>
    /// Отменяет незавершённое чтение состава.
    /// </summary>
    private void CancelBarbersRequest()
    {
        var previous = _barbersRequest;

        _barbersRequest = null;

        previous?.Cancel();
        previous?.Dispose();

        IsFirstLoading = false;
    }

    /// <summary>
    /// Поднимает уведомления обо всём, что зависит от состава.
    /// </summary>
    private void NotifyBarbersState()
    {
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(ShowEmpty));
    }

    /// <summary>
    /// Первое чтение началось или закончилось: переключаются «пусто» и индикатор.
    /// </summary>
    /// <param name="value">Идёт первое чтение.</param>
    partial void OnIsFirstLoadingChanged(bool value) => NotifyBarbersState();

    /// <summary>
    /// Ошибка чтения появилась или исчезла.
    /// </summary>
    /// <param name="value">Причина неудачи.</param>
    partial void OnErrorMessageChanged(string? value) => NotifyBarbersState();

    /// <summary>
    /// Ошибка действия появилась или исчезла.
    /// </summary>
    /// <param name="value">Причина неудачи.</param>
    partial void OnActionErrorChanged(string? value) =>
        OnPropertyChanged(nameof(HasActionError));
}
