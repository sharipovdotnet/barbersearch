using CSharpFunctionalExtensions;
using Shared;

// Псевдоним, а не using на пространство имён: это пространство само называется
// BarberRequest, и без псевдонима имя типа разрешалось бы в него, а не в доменную заявку.
using BarberRequestEntity = BarberSearch.Domain.BarberRequests.BarberRequest;

namespace BarberSearch.Application.Push.BarberRequest;

/// <summary>
/// Ставит в очередь push-уведомление заявителю о решении администратора по заявке на мастера.
/// </summary>
/// <remarks>
/// <para>
/// Вызывается обработчиками <c>ApproveBarberRequestHandler</c> и
/// <c>RejectBarberRequestHandler</c> внутри транзакции <c>IUnitOfWork</c>, сразу после
/// успешного сохранения заявки. Поэтому строка push и само решение коммитятся вместе:
/// если транзакция откатилась, уведомления о несохранённом решении не будет.
/// </para>
/// <para>
/// Вид выбирается по статусу уже решённой заявки: <c>Approved</c> —
/// <c>BarberRequestApproved</c>, <c>Rejected</c> — <c>BarberRequestRejected</c>. Выключенный
/// канал (<c>Push:Enabled=false</c>) — успешный no-op: включение push — решение эксплуатации
/// (AGENT.md §20.5). Других чтений уведомитель не делает: получатель и предмет уже есть
/// в самой заявке, снимок каталога не нужен.
/// </para>
/// <para>
/// Ошибка постановки в очередь не должна откатывать уже сохранённое решение: вызывающий
/// обязан проглотить <see cref="Failure"/> и только записать предупреждение с идентификатором
/// заявки и кодами ошибок. Никаких персональных данных, причины отказа и текста сообщения
/// в журнал не попадает (152-ФЗ).
/// </para>
/// </remarks>
public interface IBarberRequestPushNotifier
{
    /// <summary>
    /// Создаёт строку push-очереди о решении по заявке, если канал включён.
    /// </summary>
    /// <param name="request">Заявка после сохранения решения.</param>
    /// <param name="cancellationToken">Токен отмены.</param>
    Task<UnitResult<Failure>> NotifyDecisionAsync(
        BarberRequestEntity request,
        CancellationToken cancellationToken = default);
}
