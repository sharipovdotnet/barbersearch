using BarberSearch.Contracts.Users.Favorites;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.Salons;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.Offline;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BarberSearch.Mobile.Core.ViewModels;

/// <summary>
/// Строка «Избранного»: имя, грейд, рейтинг, место приёма и состояние профиля.
/// </summary>
/// <remarks>
/// <para>
/// Форматирование повторяет карточку мастера (<see cref="BarberText"/>): грейд, рейтинг и
/// место читаются теми же функциями, поэтому «Старший мастер» и «4,8 · 12 отзывов» совпадают
/// в списке и на карточке. Аватар не показывается — заглушка из инициалов, как в «Профиле»:
/// в списке закладок имя важнее фотографии, а строка остаётся одного размера.
/// </para>
/// <para>
/// <see cref="StatusText"/> говорит, почему карточка может не открыться: выключенный профиль
/// публичная карточка отдаёт <c>404</c>, а неподтверждённый в поиске не показывается. Строка
/// при этом остаётся в избранном — это закладка пользователя, а не витрина.
/// </para>
/// </remarks>
public sealed partial class FavoriteBarberItem : ObservableObject
{
    private readonly IOutbox? _outbox;

    /// <summary>
    /// Создаёт строку из ответа сервера.
    /// </summary>
    /// <param name="favorite">Элемент списка избранного.</param>
    /// <param name="outbox">
    /// Очередь операций для «Повторить»/«Удалить» неуспешного снятия; <c>null</c> — строка
    /// не управляет очередью (прежний путь без outbox).
    /// </param>
    /// <exception cref="ArgumentNullException">Элемент не передан.</exception>
    public FavoriteBarberItem(FavoriteBarberResponse favorite, IOutbox? outbox = null)
    {
        ArgumentNullException.ThrowIfNull(favorite);

        _outbox = outbox;
        BarberProfileId = favorite.BarberProfileId;
        DisplayName = favorite.DisplayName?.Trim() ?? string.Empty;
        GradeText = BarberText.GradeText(favorite.Grade);
        RatingText = favorite.Rating is null
            ? Loc.T("Пока нет отзывов")
            : string.Concat(
                BarberText.Rating(favorite.Rating),
                " · ",
                BarberText.Reviews(favorite.ReviewsCount));
        PlaceText = FormatPlace(favorite.PrimaryPlaceKind, favorite.PrimarySalonName, favorite.City);
        IsVerified = favorite.IsVerified;
        IsActive = favorite.IsActive;
        AddedAt = favorite.AddedAt;
    }

    /// <summary>
    /// Неподтверждённое снятие этой строки; <c>null</c> — показано подтверждённое состояние.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingOperation))]
    [NotifyPropertyChangedFor(nameof(PendingStatusText))]
    [NotifyPropertyChangedFor(nameof(HasPendingFailure))]
    [NotifyPropertyChangedFor(nameof(PendingFailureText))]
    [NotifyPropertyChangedFor(nameof(ShowPendingActions))]
    [NotifyCanExecuteChangedFor(nameof(RetryPendingCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeletePendingCommand))]
    private OutboxOperation? _pendingOperation;

    /// <summary>
    /// Профиль мастера: по нему открывается карточка.
    /// </summary>
    public Guid BarberProfileId { get; }

    /// <summary>
    /// Имя мастера.
    /// </summary>
    public string DisplayName { get; }

    /// <summary>
    /// Инициалы для заглушки аватара.
    /// </summary>
    public string Initials => BarberText.Initials(DisplayName);

    /// <summary>
    /// Грейд по-русски: «Старший мастер», «Без грейда».
    /// </summary>
    public string GradeText { get; }

    /// <summary>
    /// Рейтинг и отзывы одной строкой; без рейтинга — «Пока нет отзывов».
    /// </summary>
    public string RatingText { get; }

    /// <summary>
    /// Место приёма: «Барбершоп «Имя» · Москва · Барбершоп» либо «Салон не указан».
    /// </summary>
    public string PlaceText { get; }

    /// <summary>
    /// Профиль подтверждён администратором.
    /// </summary>
    public bool IsVerified { get; }

    /// <summary>
    /// Профиль включён.
    /// </summary>
    public bool IsActive { get; }

    /// <summary>
    /// Когда мастера добавили в избранное.
    /// </summary>
    public DateTimeOffset AddedAt { get; }

    /// <summary>
    /// Подпись недоступного профиля: «Не в каталоге», «На проверке» или пусто.
    /// </summary>
    public string StatusText => !IsActive
        ? Loc.T("Не в каталоге")
        : !IsVerified
            ? Loc.T("На проверке")
            : string.Empty;

    /// <summary>
    /// Нужно ли показывать <see cref="StatusText"/>.
    /// </summary>
    public bool HasStatus => StatusText.Length > 0;

    /// <summary>
    /// Показывать пометку неподтверждённого состояния.
    /// </summary>
    public bool HasPendingOperation => PendingOperation is not null;

    /// <summary>
    /// «Ожидает отправки», «Отправляется…» или «Не отправлено».
    /// </summary>
    public string PendingStatusText =>
        PendingOperation is { } operation ? OutboxText.Status(operation.Status) : string.Empty;

    /// <summary>
    /// Сервер окончательно отказал в снятии.
    /// </summary>
    public bool HasPendingFailure =>
        PendingOperation is { Status: OutboxOperationStatus.Failed };

    /// <summary>
    /// Причина отказа для человека; пусто, пока отказ не окончательный.
    /// </summary>
    public string PendingFailureText => PendingOperation is
        { Status: OutboxOperationStatus.Failed } operation
        ? OutboxText.DescribeFailure(operation)
        : string.Empty;

    /// <summary>
    /// Показывать «Повторить» и «Удалить»: только у окончательного отказа.
    /// </summary>
    public bool ShowPendingActions => HasPendingFailure;

    /// <summary>
    /// Просит очередь повторить неуспешное снятие.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRetryPending))]
    private async Task RetryPendingAsync()
    {
        if (_outbox is null || PendingOperation is not { } operation)
        {
            return;
        }

        await _outbox.RetryAsync(operation.Id);
    }

    /// <summary>
    /// Убирает неотправленное снятие: строка остаётся подтверждённым избранным.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanDeletePending))]
    private async Task DeletePendingAsync()
    {
        if (_outbox is null || PendingOperation is not { } operation)
        {
            return;
        }

        await _outbox.DeleteAsync(operation.Id);
    }

    /// <summary>
    /// «Повторить» доступно только у окончательного отказа.
    /// </summary>
    private bool CanRetryPending() => ShowPendingActions;

    /// <summary>
    /// «Удалить» доступно только у окончательного отказа.
    /// </summary>
    private bool CanDeletePending() => ShowPendingActions;

    /// <summary>
    /// Накладывает неподтверждённое снятие на строку.
    /// </summary>
    /// <param name="operation">Операция снятия из очереди.</param>
    internal void ApplyPending(OutboxOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        PendingOperation = operation;
    }

    /// <summary>
    /// Снимает пометку: строка снова показывает подтверждённое сервером состояние.
    /// </summary>
    internal void ClearPending() => PendingOperation = null;

    /// <summary>
    /// Собирает место приёма из проекции избранного.
    /// </summary>
    /// <remarks>
    /// Вид места может отсутствовать, если у мастера нет активного салона: тогда остаются
    /// название и город, а без них — «Салон не указан». Вызывать <see cref="BarberText.Place"/>
    /// с видом по умолчанию нельзя: «Барбершоп» вместо «Выезд» был бы выдумкой.
    /// </remarks>
    private static string FormatPlace(PlaceKind? kind, string? salonName, string? city)
    {
        if (kind is { } placeKind)
        {
            return BarberText.Place(placeKind, salonName, city);
        }

        var place = string.Join(
            " · ",
            new[] { salonName, city }
                .Where(part => !string.IsNullOrWhiteSpace(part))
                .Select(part => part!.Trim()));

        return place.Length == 0 ? Loc.T("Салон не указан") : place;
    }
}
