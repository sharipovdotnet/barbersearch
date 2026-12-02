using BarberSearch.Contracts.Salons.GetSalonBarbers;
using BarberSearch.Mobile.Core.Formatting;

namespace BarberSearch.Mobile.Core.ViewModels.Barber;

/// <summary>
/// Строка мастера салона: прикреплённый мастер или кандидат из подсказки поиска.
/// </summary>
/// <remarks>
/// <para>
/// Строка — ответ <c>SalonBarberResponse</c> из чтения состава салона или из поиска
/// кандидатов; обе коллекции страницы собираются ею. Кнопка «Открепить» решается
/// <see cref="CanDetach"/>, а «Добавить» у кандидата — командой страницы: сама строка
/// ничего не знает о том, в какой половине экрана она показана.
/// </para>
/// <para>
/// Владелец салона — это связь <c>Salon.OwnerUserId</c>, а не признак привязки, поэтому
/// строке нужен идентификатор владельца салона: <see cref="IsOwner"/> сравнивает с ним
/// <c>userId</c> из ответа. Бейдж и запрет открепления считаются здесь, а не в XAML:
/// мёртвую кнопку «Открепить» у владельца сервер всё равно отклонит (<c>409
/// salon.barbers.owner</c>), и показывать её — значит обещать действие, которого нет.
/// </para>
/// </remarks>
public sealed class SalonBarberItem
{
    /// <summary>
    /// Создаёт строку состава.
    /// </summary>
    /// <param name="barber">Мастер из ответа «Мастера салона».</param>
    /// <param name="ownerUserId">
    /// Владелец салона; <c>null</c> у места, созданного администратором.
    /// </param>
    public SalonBarberItem(SalonBarberResponse barber, Guid? ownerUserId)
    {
        ArgumentNullException.ThrowIfNull(barber);

        BarberProfileId = barber.BarberProfileId;
        UserId = barber.UserId;
        DisplayName = barber.DisplayName;
        Email = barber.Email;
        IsActive = barber.IsActive;
        IsVerified = barber.IsVerified;
        IsOwner = ownerUserId is { } owner && barber.UserId == owner;
    }

    /// <summary>
    /// Идентификатор профиля мастера: по нему идут прикрепление и открепление.
    /// </summary>
    public Guid BarberProfileId { get; }

    /// <summary>
    /// Идентификатор учётной записи владельца профиля.
    /// </summary>
    public Guid UserId { get; }

    /// <summary>
    /// Отображаемое имя мастера.
    /// </summary>
    public string DisplayName { get; }

    /// <summary>
    /// Адрес электронной почты: по нему владелец салона различает одноимённых мастеров.
    /// </summary>
    public string Email { get; }

    /// <summary>
    /// Профиль участвует в поиске и записи.
    /// </summary>
    public bool IsActive { get; }

    /// <summary>
    /// Профиль подтверждён администратором.
    /// </summary>
    public bool IsVerified { get; }

    /// <summary>
    /// Это владелец салона: его нельзя убрать из состава.
    /// </summary>
    /// <remarks>
    /// Владение — свойство салона, а не привязки: профиль владельца может быть прикреплён к
    /// нескольким салонам, и владельцем он является только в своём.
    /// </remarks>
    public bool IsOwner { get; }

    /// <summary>
    /// Мастера можно открепить: у владельца кнопки нет.
    /// </summary>
    public bool CanDetach => !IsOwner;

    /// <summary>
    /// Подпись «Владелец»; пустая строка у остальных мастеров.
    /// </summary>
    public string OwnerBadgeText => IsOwner ? SalonBarberText.OwnerBadge : string.Empty;

    /// <summary>
    /// Состояние профиля в строке: «Выключен», «Не подтверждён» или пусто.
    /// </summary>
    /// <remarks>
    /// Выключенность важнее неподтверждённости: выключенный профиль не работает вообще, и
    /// вторая подпись рядом с первой только запутала бы. Если профиль активен и подтверждён,
    /// подписи нет — состояние в порядке.
    /// </remarks>
    public string StatusText => !IsActive
        ? SalonBarberText.Disabled
        : !IsVerified
            ? SalonBarberText.NotVerified
            : string.Empty;
}
