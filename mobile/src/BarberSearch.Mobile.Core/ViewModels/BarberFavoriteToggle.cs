using System.Net;
using BarberSearch.Contracts.Auth.Me;
using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Account;
using BarberSearch.Mobile.Core.Api.Favorites;
using BarberSearch.Mobile.Core.Auth;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Offline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels;

/// <summary>
/// Переключатель «в избранном» на карточке мастера.
/// </summary>
/// <remarks>
/// <para>
/// Секция, а не второй экран: карточка уже держит профиль и слоты, и переключателю нужны
/// только собственный признак, занятость и причина сбоя. Состояние отражает список
/// <c>GET api/users/me/favorites</c>, а не отдельное чтение признака — списка достаточно,
/// и второго запроса на строку нет.
/// </para>
/// <para>
/// Свой профиль не переключается: сервер ответил бы <c>400 user.addFavorite.self</c>, поэтому
/// признак «это мой профиль» приходит из <c>GET api/auth/me</c> и прячет кнопку — того же
/// ответа хватает для <c>userId</c> в записи. Если <c>/me</c> не прочитался, кнопка скрыта:
/// без идентификатора пользователя запись не собрать.
/// </para>
/// <para>
/// Записи идемпотентны по смыслу: <c>409 duplicate</c> при добавлении значит «уже в избранном»,
/// <c>404 notFound</c> при удалении — «уже убрано». Оба ответа экран считает успехом, поэтому
/// первое нажатие исправляет и состояние, прочитанное с ошибкой. Записи не повторяются
/// автоматически: после сбоя исход неизвестен, и повторное нажатие решает человек.
/// </para>
/// </remarks>
public sealed partial class BarberFavoriteToggle : ObservableObject
{
    /// <summary>
    /// Собственный профиль нельзя добавить в избранное: код ответа <c>400</c>.
    /// </summary>
    private const string AddSelfCode = "user.addFavorite.self";

    private static string UpdateFailedText => Loc.T("Не удалось изменить избранное.");
    private static string SessionExpiredText => Loc.T("Сессия истекла — войдите снова.");

    private readonly IFavoritesApi _favoritesApi;
    private readonly IAccountApi _accountApi;
    private readonly TokenSession _session;
    private readonly IOfflineReader? _offline;

    private Guid _barberProfileId;
    private Guid _userId;
    private DateTimeOffset? _offlineSavedAt;

    /// <summary>
    /// Создаёт переключатель.
    /// </summary>
    /// <param name="favoritesApi">Список и две записи избранного.</param>
    /// <param name="accountApi">Текущий пользователь: <c>userId</c> и свой профиль мастера.</param>
    /// <param name="session">Сессия — источник правды о входе.</param>
    /// <param name="offline">
    /// Локальный кэш чтений; <c>null</c> — прежнее поведение без кэша, все чтения идут в сеть.
    /// Необязательный параметр последний, чтобы существующие вызовы не менялись.
    /// </param>
    /// <exception cref="ArgumentNullException">Зависимость не передана.</exception>
    public BarberFavoriteToggle(
        IFavoritesApi favoritesApi,
        IAccountApi accountApi,
        TokenSession session,
        IOfflineReader? offline = null)
    {
        ArgumentNullException.ThrowIfNull(favoritesApi);
        ArgumentNullException.ThrowIfNull(accountApi);
        ArgumentNullException.ThrowIfNull(session);

        _favoritesApi = favoritesApi;
        _accountApi = accountApi;
        _session = session;
        _offline = offline;
    }

    /// <summary>
    /// Момент сохранения списка избранного, если показанное состояние прочитано из кэша;
    /// <c>null</c>, когда список свежий, не прочитан или кэша нет.
    /// </summary>
    /// <remarks>
    /// Признак «в избранном» — показываемые данные, поэтому сохранённый список обязан включать
    /// пометку карточки. Вспомогательное чтение <c>/me</c> в этот момент не входит: по нему
    /// кнопка только решает, показывать ли себя.
    /// </remarks>
    public DateTimeOffset? OfflineSavedAt => _offlineSavedAt;

    /// <summary>
    /// Происхождение показанного состояния изменилось: карточка пересобирает свою пометку.
    /// </summary>
    public event EventHandler? OfflineStateChanged;

    /// <summary>
    /// Мастер сейчас в избранном.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActionText))]
    [NotifyPropertyChangedFor(nameof(AccessibilityLabel))]
    private bool _isFavorite;

    /// <summary>
    /// Идёт чтение состояния или запись: кнопка не принимает второе нажатие.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    private bool _isBusy;

    /// <summary>
    /// Кнопку можно показать: пользователь вошёл, а профиль — не его собственный.
    /// </summary>
    [ObservableProperty]
    private bool _isAvailable;

    /// <summary>
    /// Сессия действует; скрывает кнопку после <c>401</c>.
    /// </summary>
    [ObservableProperty]
    private bool _isAuthenticated;

    /// <summary>
    /// Причина последнего сбоя записи; <c>null</c>, когда её нет.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorText;

    /// <summary>
    /// Кнопка не занята — для показа иконки вместо индикатора.
    /// </summary>
    public bool IsNotBusy => !IsBusy;

    /// <summary>
    /// Есть причина сбоя для показа.
    /// </summary>
    public bool HasError => ErrorText is not null;

    /// <summary>
    /// Подпись действия по состоянию: «В избранное» или «В избранном».
    /// </summary>
    public string ActionText => IsFavorite ? Loc.T("В избранном") : Loc.T("В избранное");

    /// <summary>
    /// Подпись для экранного диктора: действие, а не состояние.
    /// </summary>
    public string AccessibilityLabel => IsFavorite
        ? Loc.T("Убрать из избранного")
        : Loc.T("Добавить в избранное");

    /// <summary>
    /// Читает состояние для открытого профиля.
    /// </summary>
    /// <remarks>
    /// Вызывается карточкой после загрузки профиля и после смены входа. Повторный вызов
    /// перезаписывает состояние: карточка так узнаёт, что человек вошёл уже после её открытия.
    /// Ошибки чтения не показываются: состояние избранного — не данные карточки, а без списка
    /// первый тап всё равно исправит признак идемпотентным ответом сервера.
    /// </remarks>
    /// <param name="barberProfileId">Профиль, на карточке которого стоит кнопка.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task InitializeAsync(Guid barberProfileId, CancellationToken cancellationToken = default)
    {
        Reset();

        _barberProfileId = barberProfileId;

        if (barberProfileId == Guid.Empty)
        {
            return;
        }

        await _session.EnsureLoadedAsync(cancellationToken);

        IsAuthenticated = _session.IsAuthenticated;

        if (!IsAuthenticated)
        {
            return;
        }

        IsBusy = true;

        try
        {
            var me = await ReadMeAsync(cancellationToken);

            // Свой профиль — не ошибка и не повод для запроса: сервер запретил бы добавление.
            if (me.BarberProfileId == barberProfileId)
            {
                IsAvailable = false;

                return;
            }

            _userId = me.Id;

            try
            {
                var favorites = await ReadFavoritesAsync(cancellationToken);

                SetOfflineSavedAt(favorites.FromCache ? favorites.SavedAt : null);
                IsFavorite = favorites.Value.Items.Any(item => item.BarberProfileId == barberProfileId);
            }
            catch (Exception exception)
            {
                SetOfflineSavedAt(null);

                // Отмена — тихий выход, остальное оставляет признак «не в избранном»: список
                // не прочитан, но первое нажатие уточнит состояние ответом сервера.
                if (ApiFailureClassifier.Classify(exception, cancellationToken) == ApiFailureKind.None)
                {
                    return;
                }

                if (exception is BarberSearchApiException { StatusCode: HttpStatusCode.Unauthorized })
                {
                    // Токен умер между /me и списком: пара уже стёрта обработчиком, кнопка
                    // прячется вместе с сессией, а не предлагает запись без входа.
                    await EndSessionAsync();

                    return;
                }

                IsFavorite = false;
            }

            IsAvailable = true;
        }
        catch (Exception exception)
        {
            SetOfflineSavedAt(null);

            if (ApiFailureClassifier.Classify(exception, cancellationToken) == ApiFailureKind.None)
            {
                return;
            }

            if (exception is BarberSearchApiException { StatusCode: HttpStatusCode.Unauthorized })
            {
                await EndSessionAsync();

                return;
            }

            // Без идентификатора пользователя запись собрать не из чего: кнопка скрыта.
            IsAvailable = false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Добавляет мастера в избранное или убирает его оттуда.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Повторное нажатие во время запроса игнорируется: <see cref="IsBusy"/> держит его до
    /// ответа, а кнопка показывает индикатор. Признак меняется только после ответа сервера,
    /// поэтому «сердечко» не обещает результат, которого ещё нет.
    /// </para>
    /// <para>
    /// <c>409</c> при добавлении и <c>404</c> при удалении — не ошибки: это ответ «уже так».
    /// Сбой <c>401</c> гасит сессию и прячет кнопку, <c>429</c> и сеть показывают причину
    /// в строке под шапкой.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task ToggleAsync(CancellationToken cancellationToken)
    {
        if (!IsAvailable || IsBusy || _barberProfileId == Guid.Empty || _userId == Guid.Empty)
        {
            return;
        }

        IsBusy = true;
        ErrorText = null;

        var wasFavorite = IsFavorite;

        try
        {
            if (wasFavorite)
            {
                await RemoveAsync(cancellationToken);
            }
            else
            {
                await AddAsync(cancellationToken);
            }

            IsFavorite = !wasFavorite;
        }
        catch (BarberSearchApiException exception)
            when (exception.StatusCode == HttpStatusCode.Unauthorized)
        {
            // Пара мертва: обработчик мог её уже стереть, но повторная очистка безвредна.
            IsFavorite = wasFavorite;
            ErrorText = SessionExpiredText;

            await EndSessionAsync();
        }
        catch (Exception exception)
        {
            var kind = ApiFailureClassifier.Classify(exception, cancellationToken);

            if (kind == ApiFailureKind.None)
            {
                return;
            }

            if (exception is BarberSearchApiException
                {
                    StatusCode: HttpStatusCode.BadRequest,
                } apiException
                && apiException.ErrorCodes.Contains(AddSelfCode, StringComparer.Ordinal))
            {
                // Свой профиль — состояние, а не сбой: кнопка больше не предлагается.
                IsFavorite = wasFavorite;
                IsAvailable = false;

                return;
            }

            IsFavorite = wasFavorite;
            ErrorText = BarberProfileText.ReadError(exception, kind, UpdateFailedText);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// Сбрасывает состояние после завершения сессии.
    /// </summary>
    /// <remarks>
    /// Кнопка скрывается, а не показывает «войдите»: вход в приложении живёт на вкладке
    /// «Профиль», и карточка не место для второй формы. Причина сбоя тоже гаснет — иначе
    /// она пережила бы аккаунт.
    /// </remarks>
    public void ApplySignedOutState()
    {
        _userId = Guid.Empty;

        SetOfflineSavedAt(null);
        IsAuthenticated = false;
        IsFavorite = false;
        IsBusy = false;
        IsAvailable = false;
        ErrorText = null;
    }

    /// <summary>
    /// Возвращает поля в исходное состояние перед новым чтением.
    /// </summary>
    private void Reset()
    {
        _userId = Guid.Empty;

        SetOfflineSavedAt(null);
        IsAuthenticated = false;
        IsFavorite = false;
        IsBusy = false;
        IsAvailable = false;
        ErrorText = null;
    }

    /// <summary>
    /// Запоминает происхождение показанного списка и сообщает карточке о смене пометки.
    /// </summary>
    /// <param name="savedAt">Момент сохранения из кэша либо <c>null</c> для свежего списка.</param>
    private void SetOfflineSavedAt(DateTimeOffset? savedAt)
    {
        if (_offlineSavedAt == savedAt)
        {
            return;
        }

        _offlineSavedAt = savedAt;
        OfflineStateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Читает текущего пользователя через локальный кэш.
    /// </summary>
    /// <remarks>
    /// <c>/me</c> — вспомогательное чтение: по нему кнопка узнаёт <c>userId</c> и свой профиль,
    /// а его сохранённая копия сама по себе пометку о кэше не включает.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Проекция claims текущей сессии.</returns>
    private async Task<MeResponse> ReadMeAsync(CancellationToken cancellationToken)
    {
        if (_offline is null)
        {
            return await _accountApi.GetMeAsync(cancellationToken);
        }

        var result = await _offline.ReadAsync(
            CacheKeys.User(CacheKeys.AuthMe),
            token => _accountApi.GetMeAsync(token),
            CacheDurations.UserData,
            cancellationToken);

        return result.Value;
    }

    /// <summary>
    /// Читает список избранного через локальный кэш.
    /// </summary>
    /// <remarks>
    /// Признак «в избранном» показывается человеку, поэтому сохранённый список возвращается
    /// вместе с моментом сохранения — карточка покажет его в пометке.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    /// <returns>Список избранного и его происхождение.</returns>
    private async Task<OfflineResult<MyFavoritesResponse>> ReadFavoritesAsync(
        CancellationToken cancellationToken)
    {
        if (_offline is null)
        {
            var favorites = await _favoritesApi.GetFavoritesAsync(cancellationToken);

            return new OfflineResult<MyFavoritesResponse>(favorites, false, null);
        }

        return await _offline.ReadAsync(
            CacheKeys.User(CacheKeys.Favorites),
            token => _favoritesApi.GetFavoritesAsync(token),
            CacheDurations.UserData,
            cancellationToken);
    }

    /// <summary>
    /// Добавляет мастера; повторное добавление считается успехом.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task AddAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _favoritesApi.AddFavoriteAsync(_userId, _barberProfileId, cancellationToken);
        }
        catch (BarberSearchApiException exception)
            when (exception.StatusCode == HttpStatusCode.Conflict)
        {
            // user.addFavorite.duplicate: мастер уже в избранном — для экрана это успех.
        }
    }

    /// <summary>
    /// Убирает мастера; отсутствие в избранном считается успехом.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    private async Task RemoveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _favoritesApi.RemoveFavoriteAsync(_userId, _barberProfileId, cancellationToken);
        }
        catch (BarberSearchApiException exception)
            when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            // user.removeFavorite.notFound: мастера уже нет в избранном — тот же результат.
        }
    }

    /// <summary>
    /// Гасит сессию: пара мертва, кнопка прячется.
    /// </summary>
    private async Task EndSessionAsync()
    {
        ApplySignedOutState();

        await _session.ClearAsync(CancellationToken.None);
    }
}
