using BarberSearch.Mobile.Core.Api.Telegram;

namespace BarberSearch.Mobile.Core.Api.Account;

/// <summary>
/// Привязка Telegram-чата клиента: <c>api/v1/users/me/telegram</c>.
/// </summary>
/// <remarks>
/// <para>
/// Ручка доступна любому аутентифицированному пользователю: клиент, мастер и администратор
/// все могут быть клиентами и получать уведомления о своих записях. Идентификатор
/// пользователя сервер берёт из токена, путь его не содержит.
/// </para>
/// <para>
/// Методы совпадают с общим портом <see cref="ITelegramLinkApi"/>, поэтому экран привязки
/// не отличает клиентский кабинет от мастерского. Мутации идут с Bearer и без
/// <c>X-CSRF-TOKEN</c>: antiforgery-фильтр проверяет только cookie-запросы.
/// </para>
/// </remarks>
public interface IClientTelegramApi : ITelegramLinkApi
{
}
