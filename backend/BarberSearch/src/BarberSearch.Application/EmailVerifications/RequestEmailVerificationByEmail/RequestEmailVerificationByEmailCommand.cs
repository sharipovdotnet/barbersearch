using BarberSearch.Application.Abstractions;

namespace BarberSearch.Application.EmailVerifications.RequestEmailVerificationByEmail;

/// <summary>
/// Анонимный запрос письма со ссылкой подтверждения email по адресу.
/// </summary>
/// <remarks>
/// В отличие от
/// <see cref="BarberSearch.Application.EmailVerifications.RequestEmailVerification.RequestEmailVerificationCommand"/>,
/// пользователь берётся из тела запроса, а не из claims: команда нужна именно заблокированному
/// аккаунту, у которого уже нет действующей сессии. Обработчик отвечает успехом на
/// несуществующий, неактивный, подтверждённый и пустой адрес, чтобы не быть оракулом
/// существования аккаунта.
/// </remarks>
/// <param name="Email">Адрес аккаунта, на который нужно переотправить ссылку.</param>
public sealed record RequestEmailVerificationByEmailCommand(string Email) : ICommand;
