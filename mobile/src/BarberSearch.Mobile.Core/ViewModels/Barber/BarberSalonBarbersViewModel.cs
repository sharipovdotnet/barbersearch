using System.Collections.ObjectModel;
using BarberSearch.Contracts.Salons.GetSalonBarbers;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Salons;
using BarberSearch.Mobile.Core.Formatting;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels.Barber;

/// <summary>
/// Страница телефона «Мастера салона»: поиск и добавление мастеров, состав и открепление.
/// </summary>
/// <remarks>
/// <para>
/// Это не веб-модалка, а отдельная страница телефона, но работа та же, что у диалога
/// <c>SalonBarbersDialog</c> после PR #229: сверху блок «Добавить мастера» — поле поиска и
/// найденные кандидаты с кнопкой «Добавить», — ниже состав салона. Поиск и добавление
/// стоят первыми: при длинном составе их не приходится искать под списком.
/// </para>
/// <para>
/// Состав — рабочий список, а не витрина: владелец видит и выключенные профили, и
/// неподтверждённых мастеров, иначе он не понял бы, почему мастер не появляется в поиске.
/// Строки рассчитаны на палец: под кнопки отведены высокие области нажатия, а повторное
/// нажатие во время записи не отправляет второй запрос — его останавливает
/// <see cref="IsBusy"/>.
/// </para>
/// <para>
/// Поиск идёт с паузой 300 мс и только с трёх символов — те же границы, что у сервера
/// (<c>400</c> на короткую строку). Новый запрос отменяет предыдущий: медленный ответ на
/// «Мос» не должен перетереть быстрый на «Моск». Пустая строка очищает кандидатов и
/// подсказку и ничего не запрашивает.
/// </para>
/// <para>
/// И чтение состава, и поиск повторяются сами при транспортных и <c>5xx</c> сбоях: человек
/// может не заметить обрыв, а список без объяснения выглядел бы пустым. Повтор идёт только
/// на видимой странице и повторяет ровно упавший запрос — правка строки поиска его
/// останавливает, чтобы старые результаты не появились поверх новой строки. Если ждать
/// расписание не хочется, под ошибкой поиска есть «Повторить»: команда
/// <see cref="RetryCandidatesCommand"/> останавливает автоповтор и повторяет тот же запрос
/// сразу.
/// </para>
/// <para>
/// После <c>204</c> состав перечитывается: ответ не несёт строк. <c>404</c>/<c>409</c>
/// значат, что список устарел (мастера прикрепили или открепили с другого устройства),
/// поэтому причина показывается, а состав и подсказка обновляются — мёртвая кнопка не
/// должна предлагать действие, которое снова получит отказ. Успех объявляется через
/// <see cref="Changed"/>: «Мастер добавлен: Имя.» или «Мастер откреплён.». После
/// прикрепления поиск сбрасывается — добавленный мастер не остаётся кандидатом.
/// </para>
/// <para>
/// Добавление по email — второй путь для мастера, которого поиск кандидатов не находит:
/// тот отдаёт только пользователей с готовым профилем, а одобренная заявка без онбординга
/// профиля ещё не имеет. Поле то же самое, что у поиска: когда набранное в нём —
/// полный адрес <c>локальная часть@домен.зона</c>, под кандидатами появляется блок
/// <see cref="CanAddByEmail"/> с кнопкой <see cref="AddByEmailCommand"/>. Отправляется
/// <c>POST …/barbers/by-email</c>; успех идёт той же дорогой, что прикрепление, — сброс
/// поиска, перечитывание состава и объявление «Мастер добавлен по email: {email}.», — а
/// причина отказа разбирается <see cref="SalonBarberText.ActionError"/>. Поиск от этого не
/// меняется: пауза, отмена прошлого запроса и автоповтор остаются прежними.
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
    /// <summary>
    /// Минимум символов поиска кандидатов: короче сервер отвечает <c>400</c>.
    /// </summary>
    public const int MinimumCandidateSearchLength = 3;

    /// <summary>
    /// Максимум символов поиска кандидатов: длиннее сервер отвечает <c>400</c>.
    /// </summary>
    public const int MaximumCandidateSearchLength = 100;

    /// <summary>
    /// Пауза между последним нажатием и запросом кандидатов: как у веба.
    /// </summary>
    public static readonly TimeSpan CandidateSearchDebounce = TimeSpan.FromMilliseconds(300);

    private readonly ISalonsApi _api;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly AutoRetryLoop _barbersAutoRetry;
    private readonly AutoRetryLoop _candidatesAutoRetry;

    private Guid? _ownerUserId;
    private bool _isActive;
    private bool _isActivating;
    private bool _barbersLoaded;
    private bool _candidatesLoaded;
    private CancellationTokenSource? _barbersRequest;
    private CancellationTokenSource? _candidatesRequest;
    private Task _candidatesOperation = Task.CompletedTask;
    private ApiFailureKind _barbersFailureKind;
    private ApiFailureKind _candidatesFailureKind;
    private string? _failedCandidateQuery;

    /// <summary>
    /// Создаёт страницу состава салона.
    /// </summary>
    /// <param name="api">Чтение состава, поиск кандидатов и записи состава.</param>
    public BarberSalonBarbersViewModel(ISalonsApi api)
        : this(api, static (delay, cancellationToken) => Task.Delay(delay, cancellationToken))
    {
    }

    /// <summary>
    /// Создаёт страницу с подменяемой паузой и циклами повтора — для тестов.
    /// </summary>
    /// <param name="api">Чтение состава, поиск кандидатов и записи состава.</param>
    /// <param name="delay">Пауза перед запросом кандидатов.</param>
    /// <param name="barbersAutoRetry">
    /// Цикл повтора чтения состава; <c>null</c> — собственный цикл.
    /// </param>
    /// <param name="candidatesAutoRetry">
    /// Цикл повтора поиска; <c>null</c> — собственный цикл.
    /// </param>
    internal BarberSalonBarbersViewModel(
        ISalonsApi api,
        Func<TimeSpan, CancellationToken, Task> delay,
        AutoRetryLoop? barbersAutoRetry = null,
        AutoRetryLoop? candidatesAutoRetry = null)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(delay);

        _api = api;
        _delay = delay;

        _barbersAutoRetry = barbersAutoRetry ?? new AutoRetryLoop();
        _candidatesAutoRetry = candidatesAutoRetry ?? new AutoRetryLoop();
    }

    /// <summary>
    /// Состав салона изменился: аргумент — текст баннера для страницы.
    /// </summary>
    /// <remarks>
    /// Поднимается только после успешного действия: «Мастер добавлен: Имя.» или
    /// «Мастер откреплён.». Ошибка живёт в <see cref="ActionError"/> и баннер не заменяет.
    /// </remarks>
    public event EventHandler<string>? Changed;

    /// <summary>
    /// Прикреплённые к салону мастера в порядке сервера.
    /// </summary>
    public ObservableCollection<SalonBarberItem> Barbers { get; } = [];

    /// <summary>
    /// Найденные кандидаты: прикреплённых сервер в подсказке не возвращает.
    /// </summary>
    public ObservableCollection<SalonBarberItem> Candidates { get; } = [];

    /// <summary>
    /// Строка поиска кандидатов.
    /// </summary>
    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>
    /// Идёт первое чтение состава: на экране индикатор.
    /// </summary>
    [ObservableProperty]
    private bool _isFirstLoading;

    /// <summary>
    /// Идёт поиск кандидатов, включая паузу перед запросом.
    /// </summary>
    [ObservableProperty]
    private bool _isLoadingCandidates;

    /// <summary>
    /// Идёт прикрепление или открепление: повторные нажатия не отправляют запрос.
    /// </summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>
    /// Идёт добавление по email: у кнопки свой индикатор, а повторное нажатие не отправляет
    /// второй запрос.
    /// </summary>
    [ObservableProperty]
    private bool _isAddingByEmail;

    /// <summary>
    /// Причина неудачи чтения состава; <c>null</c>, когда читать удалось.
    /// </summary>
    [ObservableProperty]
    private string? _errorMessage;

    /// <summary>
    /// Причина неудачи прикрепления или открепления.
    /// </summary>
    [ObservableProperty]
    private string? _actionError;

    /// <summary>
    /// Причина неудачи поиска кандидатов.
    /// </summary>
    /// <remarks>
    /// Свойство сверх контракта спецификации: без него сбой поиска нечем показать —
    /// подсказка умеет говорить только «мало символов» и «ничего не найдено», и отказ
    /// сервера выглядел бы как пустой результат. Живёт отдельно от
    /// <see cref="ErrorMessage"/>, потому что это другое чтение.
    /// </remarks>
    [ObservableProperty]
    private string? _candidatesError;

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
    /// Есть ошибка прикрепления или открепления.
    /// </summary>
    public bool HasActionError => ActionError is not null;

    /// <summary>
    /// Есть ошибка поиска кандидатов.
    /// </summary>
    public bool HasCandidatesError => CandidatesError is not null;

    /// <summary>
    /// Состав прочитан и пуст: страница показывает «В салоне ещё нет мастеров.».
    /// </summary>
    public bool ShowEmpty => _barbersLoaded
        && !IsFirstLoading
        && ErrorMessage is null
        && Barbers.Count == 0;

    /// <summary>
    /// Запрос поиска проходит границы сервера: от трёх до ста символов.
    /// </summary>
    public bool CanSearchCandidates => TrimmedSearch.Length is >= MinimumCandidateSearchLength
        and <= MaximumCandidateSearchLength;

    /// <summary>
    /// В поле набран полный email: под кандидатами показывается блок «Добавить по email».
    /// </summary>
    /// <remarks>
    /// Отдельно от <see cref="CanAddByEmail"/>, чтобы блок не исчезал на время записи:
    /// видимость решает этот признак, а доступность кнопки — <see cref="CanAddByEmail"/>.
    /// </remarks>
    public bool HasEmailToAdd => LooksLikeEmail(TrimmedSearch);

    /// <summary>
    /// Мастера можно добавить по адресу из поля поиска: это полный email и экран не занят.
    /// </summary>
    /// <remarks>
    /// Адрес проверяется до сервера только по форме «локальная часть@домен.зона»: правила
    /// почты сложнее, и окончательное слово за сервером (<c>salon.barbers.email.invalid</c>).
    /// Пока идёт любая запись, повторное нажатие не отправляет второй запрос.
    /// </remarks>
    public bool CanAddByEmail => HasEmailToAdd && !IsBusy && !IsAddingByEmail;

    /// <summary>
    /// Подсказка под полем поиска: пустая строка, «мало символов» или «ничего не найдено».
    /// </summary>
    /// <remarks>
    /// Пустой запрос подсказки не имеет: человек ещё ничего не вводил, и упрекать его не в
    /// чем. «Ничего не найдено. Уточните имя или email.» показывается только после полного
    /// ответа сервера — во время поиска пустой список ещё ничего не значит.
    /// </remarks>
    public string CandidatesHint
    {
        get
        {
            if (string.IsNullOrWhiteSpace(SearchText))
            {
                return string.Empty;
            }

            if (!CanSearchCandidates)
            {
                return SalonBarberText.SearchTooShort;
            }

            return _candidatesLoaded
                && !IsLoadingCandidates
                && CandidatesError is null
                && Candidates.Count == 0
                ? SalonBarberText.NoCandidates
                : string.Empty;
        }
    }

    /// <summary>
    /// В подсказке есть найденные мастера.
    /// </summary>
    public bool HasCandidates => Candidates.Count > 0;

    /// <summary>
    /// Строка поиска без пробелов по краям — по ней считаются границы и строится запрос.
    /// </summary>
    private string TrimmedSearch => SearchText.Trim();

    /// <summary>
    /// Проверяет форму адреса: локальная часть@домен.зона, без пробелов и лишних «@».
    /// </summary>
    /// <remarks>
    /// Это только признак для показа блока, а не валидатор почты: адрес с редкой, но
    /// законной формой сервер всё равно проверит сам, а строка «не похожа на адрес»
    /// дешёвая и не требует сети. Домен обязан содержать точку, а зона — хотя бы два
    /// символа: без этого «имя» и «имя@пример» включали бы блок на обычном поиске.
    /// </remarks>
    /// <param name="value">Строка из поля поиска без пробелов по краям.</param>
    /// <returns><c>true</c>, если строка похожа на полный email.</returns>
    private static bool LooksLikeEmail(string value)
    {
        if (value.Length == 0 || value.Any(char.IsWhiteSpace))
        {
            return false;
        }

        var at = value.IndexOf('@');

        if (at <= 0 || at != value.LastIndexOf('@'))
        {
            return false;
        }

        var local = value[..at];
        var domain = value[(at + 1)..];

        if (local.Length == 0 || domain.Length < 3)
        {
            return false;
        }

        var labels = domain.Split('.');

        return labels.Length >= 2
            && labels.All(static label => label.Length > 0)
            && labels[^1].Length >= 2;
    }

    /// <summary>
    /// Цикл повтора состава: тестам нужен счётчик попыток и завершение.
    /// </summary>
    internal AutoRetryLoop BarbersAutoRetry => _barbersAutoRetry;

    /// <summary>
    /// Цикл повтора поиска: тестам нужен счётчик попыток и завершение.
    /// </summary>
    internal AutoRetryLoop CandidatesAutoRetry => _candidatesAutoRetry;

    /// <summary>
    /// Завершается, когда цикл состава останавливается.
    /// </summary>
    internal Task BarbersRetryCompletion => _barbersAutoRetry.Completion;

    /// <summary>
    /// Завершается, когда цикл поиска останавливается.
    /// </summary>
    internal Task CandidatesRetryCompletion => _candidatesAutoRetry.Completion;

    /// <summary>
    /// Завершение последнего поиска кандидатов — тестам, чтобы не ждать паузу.
    /// </summary>
    internal Task CandidatesOperation => _candidatesOperation;

    /// <summary>
    /// Привязывает страницу к салону из списка «Мои салоны» и сбрасывает состояние.
    /// </summary>
    /// <remarks>
    /// Запоминается и владелец салона: по нему строки помечаются бейджем, а кнопка
    /// открепления у владельца пропадает. Прошлое чтение и поиск отменяются — страница
    /// могла открыться для другого салона, и его ответы не должны попасть в новый список.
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
        _candidatesAutoRetry.Stop();

        CancelBarbersRequest();
        CancelCandidatesRequest();

        Barbers.Clear();
        Candidates.Clear();

        _barbersLoaded = false;
        _candidatesLoaded = false;
        _barbersFailureKind = ApiFailureKind.None;
        _candidatesFailureKind = ApiFailureKind.None;
        _failedCandidateQuery = null;

        IsFirstLoading = false;
        IsLoadingCandidates = false;
        IsBusy = false;
        IsAddingByEmail = false;
        ErrorMessage = null;
        CandidatesError = null;
        ActionError = null;

        // Пустая строка снимает прошлый запрос и подсказку; если поле уже пусто, сеттер не
        // сработает, поэтому состояние пересчитывается явно.
        SearchText = string.Empty;

        OnPropertyChanged(nameof(SalonId));
        OnPropertyChanged(nameof(SalonName));

        NotifyBarbersState();
        NotifyCandidatesState();
    }

    /// <summary>
    /// Сообщает, что страница видна, и читает состав салона.
    /// </summary>
    /// <remarks>
    /// Недоделанный поиск возвращается вместе со страницей: уход в фон отменил паузу, а
    /// строка в поле осталась. Иначе человек увидел бы текст и пустой список без
    /// объяснения. Циклы повтора запускаются после чтения — по их виду решает сбой.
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

            if (CanSearchCandidates
                && !_candidatesLoaded
                && _candidatesRequest is null
                && CandidatesError is null
                && Candidates.Count == 0)
            {
                BeginCandidateSearch(debounce: false);
            }
        }
        finally
        {
            _isActivating = false;
        }

        TryStartBarbersAutoRetry();
        TryStartCandidatesAutoRetry();
    }

    /// <summary>
    /// Сообщает, что страница скрыта: циклы останавливаются, запросы отменяются.
    /// </summary>
    /// <remarks>
    /// Показанные строки не сбрасываются: при возврате страница покажет их сразу и
    /// перечитает состав в фоне. Отмена не считается ошибкой — это решение экрана.
    /// </remarks>
    public void Deactivate()
    {
        _isActive = false;

        _barbersAutoRetry.Stop();
        _candidatesAutoRetry.Stop();

        CancelBarbersRequest();
        CancelCandidatesRequest();

        IsFirstLoading = false;
        IsLoadingCandidates = false;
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
    /// Убирает ошибку прикрепления или открепления.
    /// </summary>
    [RelayCommand]
    private void DismissActionError() => ActionError = null;

    /// <summary>
    /// Прикрепляет найденного мастера к салону.
    /// </summary>
    /// <remarks>
    /// Имя мастера попадает в баннер успеха: после закрытия поиска человек должен видеть,
    /// кого именно добавили, а не обезличенное «мастер прикреплён».
    /// </remarks>
    /// <param name="item">Строка подсказки.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private Task AttachAsync(SalonBarberItem? item, CancellationToken cancellationToken)
    {
        if (item is null || IsBusy || SalonId == Guid.Empty)
        {
            return Task.CompletedTask;
        }

        var barberProfileId = item.BarberProfileId;
        var changedText = SalonBarberText.Added(item.DisplayName);

        return RunActionAsync(
            token => _api.AddBarberAsync(SalonId, barberProfileId, token),
            changedText,
            cancellationToken);
    }

    /// <summary>
    /// Добавляет мастера по email из поля поиска.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Команда берёт строку из поля, а не параметр: блок стоит под тем же полем, и
    /// отдельное поле адреса вводило бы второй источник правды. Перед запросом строка
    /// проверяется <see cref="CanAddByEmail"/> — если это не адрес, сервер не вызывается.
    /// </para>
    /// <para>
    /// Дальше путь общий с прикреплением: успех перечитывает состав, сбрасывает поиск и
    /// объявляет <see cref="Changed"/>, ошибка <c>404</c>/<c>409</c> перечитывает списки.
    /// Отдельный <see cref="IsAddingByEmail"/> нужен индикатору блока, а <see cref="IsBusy"/>
    /// внутри <see cref="RunActionAsync"/> — тому, чтобы прикрепление и открепление не
    /// пошли одновременно с этим запросом.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task AddByEmailAsync(CancellationToken cancellationToken)
    {
        var email = TrimmedSearch;

        if (!CanAddByEmail || SalonId == Guid.Empty)
        {
            return;
        }

        IsAddingByEmail = true;

        try
        {
            await RunActionAsync(
                token => _api.AddBarberByEmailAsync(SalonId, email, token),
                SalonBarberText.AddedByEmail(email),
                cancellationToken);
        }
        finally
        {
            IsAddingByEmail = false;
        }
    }

    /// <summary>
    /// Повторяет упавший поиск кандидатов по кнопке «Повторить» — сразу, без расписания.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Команда повторяет ровно ту строку, которая уже в поле: страница показывает её под
    /// ошибкой поиска, как веб после PR #229. Пустая строка и строка вне границ сервера
    /// ничего не повторяют — там искать нечего, а <c>400</c> только подтвердил бы это.
    /// </para>
    /// <para>
    /// <see cref="IsLoadingCandidates"/> защищает от второго нажатия поверх идущего
    /// запроса, а ошибка поиска — от повтора, когда повторять нечего. Автоповтор
    /// останавливается: ручной запрос заменяет расписание, и два поиска не должны идти
    /// одновременно.
    /// </para>
    /// </remarks>
    [RelayCommand]
    private void RetryCandidates()
    {
        if (IsLoadingCandidates
            || string.IsNullOrWhiteSpace(SearchText)
            || !CanSearchCandidates
            || CandidatesError is null)
        {
            return;
        }

        _candidatesAutoRetry.Stop();

        BeginCandidateSearch(debounce: false);
    }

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

        return RunActionAsync(
            token => _api.RemoveBarberAsync(SalonId, barberProfileId, token),
            SalonBarberText.Detached,
            cancellationToken);
    }

    /// <summary>
    /// Выполняет прикрепление или открепление и обновляет экран по его исходу.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <see cref="IsBusy"/> ставится до первого ожидания, поэтому второе нажатие,
    /// пришедшее из очереди UI, видит занятость и не отправляет второй запрос.
    /// </para>
    /// <para>
    /// Успех перечитывает состав и сбрасывает поиск: <c>204</c> не несёт строк, а
    /// прикреплённый мастер не должен остаться в подсказке. Ошибка <c>404</c>/<c>409</c>
    /// значит гонку с другим устройством — список и подсказка перечитываются, чтобы
    /// следующее нажатие предлагало только существующие действия.
    /// </para>
    /// <para>
    /// Перечитывание не отменяется уходом со страницы: состав уже изменился на сервере, и
    /// скрытый список должен быть готов к возврату. <see cref="Changed"/> поднимается
    /// только при успехе, даже если перечитывание не удалось: действие состоялось.
    /// </para>
    /// </remarks>
    /// <param name="action">Запись состава.</param>
    /// <param name="changedText">Текст баннера после успеха.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task RunActionAsync(
        Func<CancellationToken, Task> action,
        string changedText,
        CancellationToken cancellationToken)
    {
        IsBusy = true;
        ActionError = null;

        try
        {
            await action(cancellationToken);

            _barbersAutoRetry.Stop();

            await LoadBarbersAsync(silent: true, CancellationToken.None);

            ResetSearch();

            Changed?.Invoke(this, changedText);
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
    /// Перечитывает состав и подсказку после устаревшего действия.
    /// </summary>
    /// <returns>Задача обновления.</returns>
    private async Task RefreshAfterStaleActionAsync()
    {
        _barbersAutoRetry.Stop();

        await LoadBarbersAsync(silent: true, CancellationToken.None);

        if (!CanSearchCandidates)
        {
            return;
        }

        _candidatesAutoRetry.Stop();

        // Подсказка могла устареть сильнее списка: уже прикреплённого мастера сервер
        // перестал отдавать, и строка предложила бы действие, которое снова получит 409.
        BeginCandidateSearch(debounce: false);
    }

    /// <summary>
    /// Сбрасывает поиск: пустая строка, пустые кандидаты, пустая подсказка.
    /// </summary>
    private void ResetSearch()
    {
        _candidatesAutoRetry.Stop();

        _candidatesLoaded = false;
        _candidatesFailureKind = ApiFailureKind.None;
        _failedCandidateQuery = null;
        CandidatesError = null;

        CancelCandidatesRequest();
        Candidates.Clear();

        // Пустая строка запускает поиск заново; для пустой строки он сразу выходит и
        // снимает подсказку.
        SearchText = string.Empty;

        NotifyCandidatesState();
    }

    /// <summary>
    /// Начинает поиск кандидатов: отменяет прошлый и запускает новый с паузой или сразу.
    /// </summary>
    /// <param name="debounce">Ждать паузу перед запросом.</param>
    private void BeginCandidateSearch(bool debounce)
    {
        CancelCandidatesRequest();

        Candidates.Clear();
        CandidatesError = null;
        _candidatesFailureKind = ApiFailureKind.None;
        _failedCandidateQuery = null;
        _candidatesLoaded = false;

        if (!CanSearchCandidates)
        {
            NotifyCandidatesState();

            return;
        }

        var query = TrimmedSearch;
        var request = new CancellationTokenSource();

        _candidatesRequest = request;
        IsLoadingCandidates = true;

        NotifyCandidatesState();

        _candidatesOperation = debounce
            ? SearchCandidatesAfterDebounceAsync(query, request)
            : LoadCandidatesAsync(query, silent: false, request);
    }

    /// <summary>
    /// Ждёт паузу и ищет кандидатов; отмена новым запросом — не ошибка.
    /// </summary>
    /// <param name="query">Строка запроса.</param>
    /// <param name="request">Источник отмены этого запроса.</param>
    /// <returns>Задача поиска.</returns>
    private async Task SearchCandidatesAfterDebounceAsync(
        string query,
        CancellationTokenSource request)
    {
        var cancellationToken = request.Token;

        try
        {
            await _delay(CandidateSearchDebounce, cancellationToken).ConfigureAwait(true);

            await LoadCandidatesAsync(query, silent: false, request);
        }
        catch (OperationCanceledException)
        {
            // Новый запрос отменил паузу: ответ устарел, следующий обновит список.
        }
    }

    /// <summary>
    /// Читает подсказку поиска и раскладывает ответ по строкам.
    /// </summary>
    /// <param name="query">Строка запроса.</param>
    /// <param name="silent">Тихая попытка цикла: не показывать индикатор и не стирать причину.</param>
    /// <param name="request">Источник отмены этого запроса.</param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё попытка.</returns>
    private async Task<ApiFailureKind> LoadCandidatesAsync(
        string query,
        bool silent,
        CancellationTokenSource request)
    {
        var cancellationToken = request.Token;
        var kind = ApiFailureKind.None;

        if (!silent)
        {
            IsLoadingCandidates = true;
        }

        try
        {
            var candidates = await _api.SearchBarberCandidatesAsync(
                SalonId,
                query,
                cancellationToken);

            if (!ReferenceEquals(_candidatesRequest, request))
            {
                return ApiFailureKind.None;
            }

            Candidates.Clear();

            foreach (var barber in candidates)
            {
                Candidates.Add(new SalonBarberItem(barber, _ownerUserId));
            }

            _candidatesLoaded = true;
            CandidatesError = null;
            _candidatesFailureKind = ApiFailureKind.None;
            _failedCandidateQuery = null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Отмена новым запросом — это не ошибка поиска.
            return ApiFailureKind.None;
        }
        catch (Exception exception)
        {
            if (!ReferenceEquals(_candidatesRequest, request))
            {
                return ApiFailureKind.None;
            }

            kind = ApiFailureClassifier.Classify(exception, cancellationToken);

            if (kind != ApiFailureKind.None)
            {
                _candidatesFailureKind = kind;
                _failedCandidateQuery = kind.IsRetryable() ? query : null;
                CandidatesError = SalonBarberText.ReadError(
                    exception,
                    kind,
                    SalonBarberText.SearchFailed);
            }
        }
        finally
        {
            if (ReferenceEquals(_candidatesRequest, request))
            {
                _candidatesRequest = null;
                IsLoadingCandidates = false;
                request.Dispose();
            }

            NotifyCandidatesState();
        }

        if (kind.IsRetryable())
        {
            TryStartCandidatesAutoRetry();
        }

        return kind;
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
    /// Запускает цикл повтора поиска, если повторяется ровно тот же запрос.
    /// </summary>
    private void TryStartCandidatesAutoRetry()
    {
        if (!_isActive
            || IsLoadingCandidates
            || _failedCandidateQuery is null
            || !_candidatesFailureKind.IsRetryable()
            || !string.Equals(TrimmedSearch, _failedCandidateQuery, StringComparison.Ordinal))
        {
            return;
        }

        _candidatesAutoRetry.Start(RetryCandidatesAsync);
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
    /// Одна попытка цикла: повторяет ровно тот поиск, который упал.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены цикла.</param>
    /// <returns>Вид сбоя: по нему цикл решает, нужна ли ещё попытка.</returns>
    private Task<ApiFailureKind> RetryCandidatesAsync(CancellationToken cancellationToken)
    {
        if (!_isActive
            || _failedCandidateQuery is not { } query
            || !string.Equals(TrimmedSearch, query, StringComparison.Ordinal))
        {
            return Task.FromResult(ApiFailureKind.None);
        }

        var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var previous = _candidatesRequest;

        _candidatesRequest = request;

        previous?.Cancel();
        previous?.Dispose();

        return LoadCandidatesAsync(query, silent: true, request);
    }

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
    /// Отменяет незавершённый поиск: паузу или запрос.
    /// </summary>
    private void CancelCandidatesRequest()
    {
        var previous = _candidatesRequest;

        _candidatesRequest = null;

        previous?.Cancel();
        previous?.Dispose();

        IsLoadingCandidates = false;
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
    /// Поднимает уведомления обо всём, что зависит от поиска и подсказки.
    /// </summary>
    private void NotifyCandidatesState()
    {
        OnPropertyChanged(nameof(CanSearchCandidates));
        OnPropertyChanged(nameof(CandidatesHint));
        OnPropertyChanged(nameof(HasCandidates));
        OnPropertyChanged(nameof(HasCandidatesError));
        OnPropertyChanged(nameof(HasEmailToAdd));
        OnPropertyChanged(nameof(CanAddByEmail));
    }

    /// <summary>
    /// Строка поиска изменилась: кандидаты ищутся заново с паузой.
    /// </summary>
    /// <param name="value">Новая строка.</param>
    partial void OnSearchTextChanged(string value) => BeginCandidateSearch(debounce: true);

    /// <summary>
    /// Первое чтение началось или закончилось: переключаются «пусто» и индикатор.
    /// </summary>
    /// <param name="value">Идёт первое чтение.</param>
    partial void OnIsFirstLoadingChanged(bool value) => NotifyBarbersState();

    /// <summary>
    /// Поиск начался или закончился: переключаются индикатор и подсказка.
    /// </summary>
    /// <param name="value">Идёт поиск.</param>
    partial void OnIsLoadingCandidatesChanged(bool value) => NotifyCandidatesState();

    /// <summary>
    /// Ошибка чтения появилась или исчезла.
    /// </summary>
    /// <param name="value">Причина неудачи.</param>
    partial void OnErrorMessageChanged(string? value) => NotifyBarbersState();

    /// <summary>
    /// Ошибка поиска появилась или исчезла.
    /// </summary>
    /// <param name="value">Причина неудачи.</param>
    partial void OnCandidatesErrorChanged(string? value) => NotifyCandidatesState();

    /// <summary>
    /// Занятость действия изменилась: кнопка добавления по email гаснет на время записи.
    /// </summary>
    /// <param name="value">Идёт прикрепление или открепление.</param>
    partial void OnIsBusyChanged(bool value) => OnPropertyChanged(nameof(CanAddByEmail));

    /// <summary>
    /// Добавление по email началось или закончилось: кнопка и индикатор блока.
    /// </summary>
    /// <param name="value">Идёт добавление по email.</param>
    partial void OnIsAddingByEmailChanged(bool value) =>
        OnPropertyChanged(nameof(CanAddByEmail));

    /// <summary>
    /// Ошибка действия появилась или исчезла.
    /// </summary>
    /// <param name="value">Причина неудачи.</param>
    partial void OnActionErrorChanged(string? value) =>
        OnPropertyChanged(nameof(HasActionError));
}
