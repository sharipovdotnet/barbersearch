using BarberSearch.Contracts.SupportRequests.Admin;
using BarberSearch.Domain.SupportRequests;
using BarberSearch.Domain.Users;
using BarberSearch.Mobile.Core.Api.Admin;
using BarberSearch.Mobile.Core.Localization;
using BarberSearch.Mobile.Core.ViewModels.Admin;

namespace BarberSearch.Mobile.Core.Formatting;

/// <summary>
/// Тексты админской очереди обращений: фильтры, клиент, автор сообщения, контекст клиента
/// и шаблоны ответа.
/// </summary>
/// <remarks>
/// <para>
/// Строки повторяют веб (<c>frontend/src/lib/admin-support.ts</c>,
/// <c>frontend/src/components/admin/support-list.tsx</c>,
/// <c>frontend/src/components/admin/support-detail.tsx</c> и
/// <c>frontend/src/components/admin/support-customer-context.tsx</c>): значения API остаются
/// английскими, русская подпись живёт здесь и переводится через <see cref="Loc.T(string)"/>.
/// </para>
/// <para>
/// У обращения нет салона, поэтому моменты показываются в поясе устройства — это
/// эквивалент браузерного пояса веба. Время брони в контексте клиента показывается в поясе
/// салона (<see cref="AdminSupportBookingItem"/>): так визит видел и сам клиент.
/// </para>
/// </remarks>
public static class AdminSupportText
{
    /// <summary>
    /// Подпись фильтра очереди: «Ждут ответа», «Ждёт клиента», «Закрыто», «Все».
    /// </summary>
    /// <remarks>
    /// Неизвестное значение считается рабочей очередью <see cref="AdminSupportFilter.Awaiting"/>,
    /// как и в HTTP-клиенте, где по умолчанию уходит <c>status=awaiting</c>.
    /// </remarks>
    /// <param name="filter">Фильтр экрана.</param>
    /// <returns>Подпись для переключателя.</returns>
    public static string FilterLabel(AdminSupportFilter filter) => filter switch
    {
        AdminSupportFilter.Waiting => Loc.T("Ждёт клиента"),
        AdminSupportFilter.Closed => Loc.T("Закрыто"),
        AdminSupportFilter.All => Loc.T("Все"),
        _ => Loc.T("Ждут ответа"),
    };

    /// <summary>
    /// Имя клиента для строки и карточки: имя, а если оно пусто — email.
    /// </summary>
    /// <remarks>
    /// Повторяет <c>getAdminSupportCustomerName</c> веба: профиль без имени не должен давать
    /// пустую подпись, а email у аккаунта есть всегда. Пробелы по краям снимаются у обоих
    /// полей, поэтому «   » не считается именем.
    /// </remarks>
    /// <param name="fullName">Полное имя из ответа API; может быть пустым.</param>
    /// <param name="email">Email из ответа API; может быть пустым.</param>
    /// <returns>Имя либо email; пустая строка — только если пусты оба.</returns>
    public static string CustomerName(string? fullName, string? email)
    {
        var name = fullName?.Trim();

        if (!string.IsNullOrEmpty(name))
        {
            return name;
        }

        return email?.Trim() ?? string.Empty;
    }

    /// <summary>
    /// Инициалы клиента для заглушки аватара: «ЕК» или первая буква email.
    /// </summary>
    /// <remarks>
    /// Считаются по тому же имени, что показывает строка, — по <see cref="CustomerName"/>, —
    /// чтобы аватар и подпись не разошлись. Правило букв — <see cref="BarberText.Initials"/>:
    /// пустое имя даёт «?».
    /// </remarks>
    /// <param name="fullName">Полное имя из ответа API; может быть пустым.</param>
    /// <param name="email">Email из ответа API; может быть пустым.</param>
    /// <returns>Одна или две буквы в верхнем регистре либо «?».</returns>
    public static string CustomerInitials(string? fullName, string? email) =>
        BarberText.Initials(CustomerName(fullName, email));

    /// <summary>
    /// Подпись автора последнего сообщения в очереди: «Клиент» или «Оператор».
    /// </summary>
    /// <remarks>
    /// Веб (<c>support-list.tsx</c>) называет автора ролью, а не именем администратора;
    /// неизвестное значение показывается как есть.
    /// </remarks>
    /// <param name="sender">Автор из ответа API.</param>
    /// <returns>Подпись автора.</returns>
    public static string SenderLabel(SupportMessageSender sender) => sender switch
    {
        SupportMessageSender.Customer => Loc.T("Клиент"),
        SupportMessageSender.Operator => Loc.T("Оператор"),
        _ => sender.ToString(),
    };

    /// <summary>
    /// Префикс превью последнего сообщения: «Клиент: » или «Оператор: ».
    /// </summary>
    /// <param name="sender">Автор из ответа API.</param>
    /// <returns>Подпись автора с двоеточием и пробелом.</returns>
    public static string PreviewPrefix(SupportMessageSender sender) =>
        string.Concat(SenderLabel(sender), ": ");

    /// <summary>
    /// Подпись времени строки очереди: сколько ждёт обращения либо когда оно обновлено.
    /// </summary>
    /// <remarks>
    /// Пока последним писал клиент, очередь подписывает строку ожиданием («ждёт 3 дня»): это
    /// и есть время ответа, которого ждут. Остальные статусы показывают дату последнего
    /// сообщения в поясе устройства, как <c>formatShortDateTime</c> веба.
    /// </remarks>
    /// <param name="summary">Строка очереди из ответа API.</param>
    /// <param name="now">Текущий момент — параметром, чтобы тест не ждал часов.</param>
    /// <returns>Подпись времени.</returns>
    public static string TimeLabel(AdminSupportRequestSummaryResponse summary, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(summary);

        return summary.Status == SupportRequestStatus.AwaitingSupport
            ? AdminText.WaitingSince(summary.LastMessageAt, now)
            : SupportText.HistoryUpdated(summary.LastMessageAt, TimeZoneInfo.Local);
    }

    /// <summary>
    /// Подпись автора сообщения в ленте: «Клиент: Ева Клиентова» или «Оператор: Имя».
    /// </summary>
    /// <remarks>
    /// <para>
    /// Повторяет <c>getAdminSupportMessageAuthorName</c> и пузырь <c>MessageBubble</c> веба:
    /// у клиентского сообщения — имя клиента, у операторского — имя администратора, а
    /// удалённый администратор (<c>author == null</c>) остаётся просто «Оператор».
    /// </para>
    /// <para>
    /// Пустое имя администратора заменяется email — так же, как имя клиента в очереди; если
    /// пусты оба, остаётся «Оператор».
    /// </para>
    /// </remarks>
    /// <param name="message">Сообщение из ответа API.</param>
    /// <param name="customerName">Имя клиента из <see cref="CustomerName"/>.</param>
    /// <returns>Подпись автора с ролью.</returns>
    public static string MessageAuthorLabel(
        AdminSupportMessageResponse message,
        string customerName)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (message.Sender == SupportMessageSender.Customer)
        {
            return Loc.T("Клиент: {0}", customerName);
        }

        var authorName = AuthorName(message.Author);

        return authorName.Length == 0
            ? Loc.T("Оператор")
            : Loc.T("Оператор: {0}", authorName);
    }

    /// <summary>
    /// Строка мастера и салона последней брони: «Игорь Мастер · Салон на Тверской».
    /// </summary>
    /// <remarks>
    /// Форма повторяет веб (<c>support-customer-context.tsx</c>). Пропущенное значение
    /// снимается до пустой строки, но разделитель « · » остаётся частью шаблона: строка
    /// фиксированной формы, а не склейка непустых частей.
    /// </remarks>
    /// <param name="barberName">Имя мастера; может быть пустым.</param>
    /// <param name="salonName">Название салона; может быть пустым.</param>
    /// <returns>Строка «мастер · салон».</returns>
    public static string BookingMeta(string? barberName, string? salonName) => Loc.T(
        "{0} · {1}",
        barberName?.Trim() ?? string.Empty,
        salonName?.Trim() ?? string.Empty);

    /// <summary>
    /// Подпись подтверждения email: «Да» или «Нет».
    /// </summary>
    /// <param name="verified">Подтверждён ли email.</param>
    /// <returns>Подпись для карточки клиента.</returns>
    public static string EmailVerifiedText(bool verified) =>
        verified ? Loc.T("Да") : Loc.T("Нет");

    /// <summary>
    /// Подпись доступа к сервису: «Активен» или «Заблокирован».
    /// </summary>
    /// <param name="isActive">Открыт ли доступ.</param>
    /// <returns>Подпись для карточки клиента.</returns>
    public static string AccessText(bool isActive) =>
        isActive ? Loc.T("Активен") : Loc.T("Заблокирован");

    /// <summary>
    /// Подпись роли клиента — та же, что в профиле (<see cref="AccountText.RoleText"/>).
    /// </summary>
    /// <param name="role">Роль из ответа API.</param>
    /// <returns>Подпись роли.</returns>
    public static string RoleText(UserRole role) => AccountText.RoleText(role);

    /// <summary>
    /// Три короткие заготовки ответа оператора в порядке веба.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Тексты — русские ключи, их переводит <see cref="Loc.T(string)"/> в момент вызова: язык
    /// мог смениться, пока экран жив, поэтому список не кэшируется. Нажатие в вебе вставляет
    /// текст в поле и не отправляет сообщение — это поведение экрана, а не шаблона.
    /// </para>
    /// <para>
    /// Порядок — <c>ADMIN_SUPPORT_REPLY_TEMPLATES</c> веба: приветствие, проверка, закрытие.
    /// </para>
    /// </remarks>
    /// <returns>
    /// Три шаблона с идентификаторами <c>greeting</c>, <c>checking</c>, <c>closing</c>.
    /// </returns>
    public static IReadOnlyList<AdminSupportReplyTemplate> ReplyTemplates() =>
    [
        new(
            "greeting",
            Loc.T("Приветствие"),
            Loc.T("Здравствуйте! Уточните, пожалуйста, детали вопроса — проверим и вернёмся с ответом.")),
        new(
            "checking",
            Loc.T("Проверяю"),
            Loc.T("Проверяю информацию по вашему вопросу. Вернусь с ответом в этом чате.")),
        new(
            "closing",
            Loc.T("Закрытие"),
            Loc.T("Вопрос решён. Закрываю обращение — если что-то останется, напишите новое.")),
    ];

    /// <summary>
    /// Имя автора-оператора: полное имя, иначе email, иначе пустая строка.
    /// </summary>
    /// <param name="author">Автор из ответа API; <c>null</c> — аккаунт удалён.</param>
    /// <returns>Подпись без роли.</returns>
    private static string AuthorName(AdminSupportMessageAuthorResponse? author)
    {
        if (author is null)
        {
            return string.Empty;
        }

        var name = author.FullName?.Trim();

        if (!string.IsNullOrEmpty(name))
        {
            return name;
        }

        return author.Email?.Trim() ?? string.Empty;
    }
}
