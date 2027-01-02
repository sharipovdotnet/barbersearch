using System.Net;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.Api.Telegram;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels;

/// <summary>
/// Карточка привязки Telegram-чата: одно состояние и одни команды для клиента и мастера.
/// </summary>
/// <remarks>
/// <para>
/// Общий блок живёт на «Безопасности» клиента и на «Уведомлениях» мастера. Разница кабинетов
/// спрятана за <see cref="ITelegramLinkApi"/>: клиент ходит в
/// <c>api/v1/users/me/telegram</c>, мастер — в уже существующие настройки напоминаний.
/// </para>
/// <para>
/// Состояний у карточки четыре: первая загрузка, ошибка загрузки с «Повторить», «не
/// подключён» с кнопкой «Подключить» и «подключён» с датой и «Отключить». Подключение
/// невозможно, когда бот не настроен на сервере или канал выключен глобально: кнопка тогда
/// неактивна, а строка объясняет причину. После выдачи кода показываются сам код, ссылка на
/// бота, «Открыть Telegram» и «Проверить» (повторное чтение состояния).
/// </para>
/// <para>
/// Код <c>409</c> (<c>alreadyLinked</c> или <c>notConfigured</c>) значит, что состояние на
/// сервере успело измениться: карточка сразу перечитывает его и оставляет сообщение о
/// конфликте. <c>429</c>, <c>401</c> и сеть получают те же человеческие тексты, что и
/// остальные экраны приложения.
/// </para>
/// <para>
/// Открытие ссылки на бота — забота платформенного контрола: Core не знает про
/// <c>Launcher</c>. Сюда же вынесены только данные ссылки.
/// </para>
/// </remarks>
public sealed partial class TelegramLinkViewModel : ObservableObject
{
    private const string AlreadyLinkedCode = "notification.telegram.alreadyLinked";
    private const string NotConfiguredCode = "notification.telegram.notConfigured";

    private static string LoadFailedText => Loc.T("Не удалось загрузить настройки Telegram.");
    private static string LinkFailedText => Loc.T("Не удалось подключить Telegram.");
    private static string UnlinkFailedText => Loc.T("Не удалось отключить Telegram.");
    private static string AlreadyLinkedText => Loc.T("Telegram уже подключён. Обновите состояние.");
    private static string NotConfiguredText => Loc.T("Telegram не настроен на сервере.");

    private readonly ITelegramLinkApi _api;
    private readonly TimeProvider _timeProvider;
    private int _generation;

    /// <summary>
    /// Создаёт карточку привязки.
    /// </summary>
    /// <param name="api">Чтение состояния, выдача кода и отвязка.</param>
    /// <param name="timeProvider">
    /// Часы: по ним решается, показывать ли год в дате привязки. <c>null</c> — системные.
    /// </param>
    public TelegramLinkViewModel(ITelegramLinkApi api, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(api);

        _api = api;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Идёт чтение состояния.
    /// </summary>
    [ObservableProperty]
    private bool _isLoading;

    /// <summary>
    /// Состояние хотя бы раз прочитано успешно.
    /// </summary>
    [ObservableProperty]
    private bool _hasLoaded;

    /// <summary>
    /// Чат привязан.
    /// </summary>
    [ObservableProperty]
    private bool _isLinked;

    /// <summary>
    /// Когда чат привязан; <c>null</c> — не привязан или сервер не сообщил момент.
    /// </summary>
    [ObservableProperty]
    private DateTimeOffset? _linkedAt;

    /// <summary>
    /// Бот Telegram настроен на сервере.
    /// </summary>
    [ObservableProperty]
    private bool _botConfigured;

    /// <summary>
    /// Уведомления в Telegram включены глобально (у мастера — всегда).
    /// </summary>
    [ObservableProperty]
    private bool _notificationsEnabled;

    /// <summary>
    /// Идёт запрос привязки или отвязки: кнопки неактивны.
    /// </summary>
    [ObservableProperty]
    private bool _isBusy;

    /// <summary>
    /// Причина неудачи первого чтения состояния; <c>null</c>, когда читать удалось.
    /// </summary>
    [ObservableProperty]
    private string? _loadError;

    /// <summary>
    /// Причина неудачи действия или тихого обновления; <c>null</c>, когда их нет.
    /// </summary>
    [ObservableProperty]
    private string? _errorMessage;

    /// <summary>
    /// Одноразовый код привязки из последнего ответа <c>POST .../link</c>.
    /// </summary>
    [ObservableProperty]
    private string? _linkCode;

    /// <summary>
    /// Ссылка <c>https://t.me/{бот}?start={код}</c> из последнего ответа.
    /// </summary>
    [ObservableProperty]
    private string? _deepLink;

    /// <summary>
    /// Показывать индикатор первой загрузки.
    /// </summary>
    public bool ShowLoading => !HasLoaded && IsLoading;

    /// <summary>
    /// Показывать ошибку загрузки с кнопкой «Повторить».
    /// </summary>
    public bool ShowLoadError => !HasLoaded && !IsLoading && LoadError is not null;

    /// <summary>
    /// Показывать состояние «подключён».
    /// </summary>
    public bool ShowLinked => HasLoaded && IsLinked;

    /// <summary>
    /// Показывать состояние «не подключён» с рабочей кнопкой.
    /// </summary>
    public bool ShowUnlinked =>
        HasLoaded && !IsLinked && BotConfigured && NotificationsEnabled;

    /// <summary>
    /// Показывать объяснение «бот не настроен»: кнопка подключения неактивна.
    /// </summary>
    public bool ShowBotNotConfigured => HasLoaded && !IsLinked && !BotConfigured;

    /// <summary>
    /// Показывать объяснение «канал временно отключён»: кнопка подключения неактивна.
    /// </summary>
    public bool ShowNotificationsDisabled =>
        HasLoaded && !IsLinked && BotConfigured && !NotificationsEnabled;

    /// <summary>
    /// Показывать кнопку «Подключить» (рабочую или неактивную).
    /// </summary>
    public bool ShowLinkButton => HasLoaded && !IsLinked;

    /// <summary>
    /// Кнопка «Подключить» доступна.
    /// </summary>
    public bool CanLink =>
        ShowLinkButton && BotConfigured && NotificationsEnabled && !IsBusy;

    /// <summary>
    /// Кнопка «Отключить» доступна.
    /// </summary>
    public bool CanUnlink => ShowLinked && !IsBusy;

    /// <summary>
    /// Кнопка «Проверить» доступна.
    /// </summary>
    public bool CanCheck => HasLoaded && !IsBusy;

    /// <summary>
    /// Показывать блок с кодом и ссылкой на бота.
    /// </summary>
    public bool ShowLinkCode => HasLoaded && !IsLinked && !string.IsNullOrEmpty(LinkCode);

    /// <summary>
    /// Строка с кодом привязки: «Код: {код}».
    /// </summary>
    public string? LinkCodeText =>
        string.IsNullOrEmpty(LinkCode) ? null : Loc.T("Код: {0}", LinkCode);

    /// <summary>
    /// Есть ссылка на бота для кнопки «Открыть Telegram».
    /// </summary>
    public bool HasDeepLink => !string.IsNullOrEmpty(DeepLink);

    /// <summary>
    /// Есть сообщение об ошибке действия.
    /// </summary>
    public bool HasErrorMessage => !string.IsNullOrEmpty(ErrorMessage);

    /// <summary>
    /// Показывать дату привязки.
    /// </summary>
    public bool HasLinkedAt => ShowLinked && LinkedAt is not null;

    /// <summary>
    /// Дата привязки в поясе устройства: «сб, 15 ноября в 18:30» или с годом, если он не текущий.
    /// </summary>
    public string? LinkedAtText => LinkedAt is { } at
        ? AccountText.Moment(at, TimeZoneInfo.Local, _timeProvider.GetUtcNow())
        : null;

    /// <summary>
    /// Читает состояние привязки при появлении экрана.
    /// </summary>
    /// <remarks>
    /// Первое чтение показывает индикатор и ошибку с «Повторить»; повторное — тихое: уже
    /// показанное состояние остаётся на месте, а причина сбоя встаёт строкой под ним.
    /// Отмена экрана ошибкой не считается и пробрасывается вызывающему.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        if (IsLoading)
        {
            return;
        }

        var generation = _generation;
        var silent = HasLoaded;

        IsLoading = true;

        if (!silent)
        {
            LoadError = null;
        }

        try
        {
            var state = await _api.GetStateAsync(cancellationToken);

            if (generation != _generation)
            {
                return;
            }

            ApplyState(state);
            LoadError = null;
            ErrorMessage = null;
            HasLoaded = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            if (generation != _generation)
            {
                return;
            }

            var kind = ApiFailureClassifier.Classify(exception, cancellationToken);
            var message = BarberProfileText.ReadError(exception, kind, LoadFailedText);

            if (silent)
            {
                ErrorMessage = message;
            }
            else
            {
                LoadError = message;
            }
        }
        finally
        {
            if (generation == _generation)
            {
                IsLoading = false;
            }
        }
    }

    /// <summary>
    /// Сбрасывает карточку при завершении сессии.
    /// </summary>
    /// <remarks>
    /// Ответ, пришедший после сброса, отбрасывается: чужое состояние не должно вернуться на
    /// экран следующего пользователя.
    /// </remarks>
    public void Reset()
    {
        _generation++;

        IsLoading = false;
        HasLoaded = false;
        IsLinked = false;
        LinkedAt = null;
        BotConfigured = false;
        NotificationsEnabled = false;
        IsBusy = false;
        LoadError = null;
        ErrorMessage = null;
        LinkCode = null;
        DeepLink = null;
    }

    /// <summary>
    /// Повторяет чтение состояния по кнопке «Повторить».
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task RetryAsync(CancellationToken cancellationToken)
    {
        LoadError = null;
        ErrorMessage = null;

        await LoadAsync(cancellationToken);
    }

    /// <summary>
    /// Выдаёт одноразовый код и ссылку на бота.
    /// </summary>
    /// <remarks>
    /// Конфликт состояния (<c>alreadyLinked</c>/<c>notConfigured</c>) перечитывает состояние:
    /// кнопка должна перестать предлагать подключение, которое уже невозможно/не нужно.
    /// </remarks>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task LinkAsync(CancellationToken cancellationToken)
    {
        if (!CanLink)
        {
            return;
        }

        var generation = _generation;

        ErrorMessage = null;
        IsBusy = true;

        try
        {
            var link = await _api.CreateLinkAsync(cancellationToken);

            if (generation != _generation)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(link.Code) || string.IsNullOrWhiteSpace(link.DeepLink))
            {
                ErrorMessage = LinkFailedText;

                return;
            }

            LinkCode = link.Code;
            DeepLink = link.DeepLink;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            if (generation != _generation)
            {
                return;
            }

            var message = DescribeLinkFailure(exception);

            if (IsConflict(exception))
            {
                // Сначала подтягиваем актуальное состояние, затем оставляем объяснение:
                // тихое чтение не должно затереть причину конфликта.
                await LoadAsync(cancellationToken);

                if (generation != _generation)
                {
                    return;
                }
            }

            ErrorMessage = message;
        }
        finally
        {
            if (generation == _generation)
            {
                IsBusy = false;
            }
        }
    }

    /// <summary>
    /// Отвязывает чат Telegram.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task UnlinkAsync(CancellationToken cancellationToken)
    {
        if (!CanUnlink)
        {
            return;
        }

        var generation = _generation;

        ErrorMessage = null;
        IsBusy = true;

        try
        {
            await _api.UnlinkAsync(cancellationToken);

            if (generation != _generation)
            {
                return;
            }

            IsLinked = false;
            LinkedAt = null;
            LinkCode = null;
            DeepLink = null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            if (generation != _generation)
            {
                return;
            }

            ErrorMessage = DescribeUnlinkFailure(exception);
        }
        finally
        {
            if (generation == _generation)
            {
                IsBusy = false;
            }
        }
    }

    /// <summary>
    /// Перечитывает состояние по кнопке «Проверить»: бот мог уже привязать чат.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены.</param>
    [RelayCommand]
    private async Task CheckAsync(CancellationToken cancellationToken)
    {
        if (!CanCheck)
        {
            return;
        }

        ErrorMessage = null;

        await LoadAsync(cancellationToken);
    }

    /// <summary>
    /// Раскладывает состояние ответа по свойствам карточки.
    /// </summary>
    /// <param name="state">Состояние из API.</param>
    private void ApplyState(TelegramLinkState state)
    {
        BotConfigured = state.BotConfigured;
        NotificationsEnabled = state.NotificationsEnabled;
        IsLinked = state.TelegramLinked;
        LinkedAt = state.TelegramLinked ? state.TelegramLinkedAt : null;

        if (state.TelegramLinked)
        {
            // Привязка состоялась — код и ссылка больше не нужны и не должны выглядеть
            // действующими.
            LinkCode = null;
            DeepLink = null;
        }
    }

    /// <summary>
    /// Текст ошибки выдачи кода.
    /// </summary>
    /// <param name="exception">Исключение запроса.</param>
    /// <returns>Текст для человека.</returns>
    private static string DescribeLinkFailure(Exception exception)
    {
        if (exception is BarberSearchApiException apiException)
        {
            if (HasCode(apiException, AlreadyLinkedCode))
            {
                return AlreadyLinkedText;
            }

            if (HasCode(apiException, NotConfiguredCode))
            {
                return NotConfiguredText;
            }

            return BarberProfileText.WriteError(apiException, LinkFailedText);
        }

        return exception is HttpRequestException or OperationCanceledException
            ? BarberProfileText.Network
            : LinkFailedText;
    }

    /// <summary>
    /// Текст ошибки отвязки.
    /// </summary>
    /// <param name="exception">Исключение запроса.</param>
    /// <returns>Текст для человека.</returns>
    private static string DescribeUnlinkFailure(Exception exception) =>
        exception is BarberSearchApiException apiException
            ? BarberProfileText.WriteError(apiException, UnlinkFailedText)
            : exception is HttpRequestException or OperationCanceledException
                ? BarberProfileText.Network
                : UnlinkFailedText;

    /// <summary>
    /// Конфликт состояния: чат уже привязан или бот не настроен.
    /// </summary>
    /// <param name="exception">Исключение запроса.</param>
    /// <returns><c>true</c>, если состояние нужно перечитать.</returns>
    private static bool IsConflict(Exception exception) =>
        exception is BarberSearchApiException apiException
        && (HasCode(apiException, AlreadyLinkedCode) || HasCode(apiException, NotConfiguredCode));

    /// <summary>
    /// Проверяет публичный код ошибки.
    /// </summary>
    private static bool HasCode(BarberSearchApiException exception, string code) =>
        exception.ErrorCodes.Contains(code, StringComparer.Ordinal);

    /// <summary>
    /// Пересчитывает свойства, зависящие от состояния.
    /// </summary>
    private void NotifyState()
    {
        OnPropertyChanged(nameof(ShowLoading));
        OnPropertyChanged(nameof(ShowLoadError));
        OnPropertyChanged(nameof(ShowLinked));
        OnPropertyChanged(nameof(ShowUnlinked));
        OnPropertyChanged(nameof(ShowBotNotConfigured));
        OnPropertyChanged(nameof(ShowNotificationsDisabled));
        OnPropertyChanged(nameof(ShowLinkButton));
        OnPropertyChanged(nameof(CanLink));
        OnPropertyChanged(nameof(CanUnlink));
        OnPropertyChanged(nameof(CanCheck));
        OnPropertyChanged(nameof(ShowLinkCode));
        OnPropertyChanged(nameof(LinkCodeText));
        OnPropertyChanged(nameof(HasDeepLink));
        OnPropertyChanged(nameof(HasErrorMessage));
        OnPropertyChanged(nameof(HasLinkedAt));
        OnPropertyChanged(nameof(LinkedAtText));
    }

    partial void OnIsLoadingChanged(bool value) => NotifyState();

    partial void OnHasLoadedChanged(bool value) => NotifyState();

    partial void OnIsLinkedChanged(bool value) => NotifyState();

    partial void OnLinkedAtChanged(DateTimeOffset? value) => NotifyState();

    partial void OnBotConfiguredChanged(bool value) => NotifyState();

    partial void OnNotificationsEnabledChanged(bool value) => NotifyState();

    partial void OnIsBusyChanged(bool value) => NotifyState();

    partial void OnLoadErrorChanged(string? value) => NotifyState();

    partial void OnErrorMessageChanged(string? value) => NotifyState();

    partial void OnLinkCodeChanged(string? value) => NotifyState();

    partial void OnDeepLinkChanged(string? value) => NotifyState();
}
