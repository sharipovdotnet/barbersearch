namespace BarberSearch.Contracts.Salons.AddSalonBarber;

/// <summary>
/// Запрос на прикрепление барбера к салону по адресу электронной почты.
/// </summary>
/// <remarks>
/// Салон берётся из маршрута, поэтому подменить его телом нельзя. В отличие от
/// <see cref="AddSalonBarberRequest"/> профиль барбера может ещё не существовать:
/// обработчик создаёт минимальный профиль, если барбер не завершил онбординг.
/// Пустой или синтаксически неверный адрес — <c>400 salon.barbers.email.invalid</c>.
/// </remarks>
/// <param name="Email">Адрес электронной почты барбера.</param>
public record AddSalonBarberByEmailRequest(string Email);
