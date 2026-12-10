using BarberSearch.Application.Abstractions;

namespace BarberSearch.Application.Salons.AddSalonBarberByEmail;

/// <summary>
/// Прикрепление барбера к салону владельцем салона по адресу электронной почты.
/// </summary>
/// <remarks>
/// Салон берётся из маршрута, email — из тела; тело не может подменить салон.
/// Пользователь должен существовать, иметь роль <c>Barber</c> и быть активным.
/// Если профиля ещё нет, обработчик создаёт минимальный профиль и прикрепляет его
/// к салону в одной транзакции.
/// </remarks>
/// <param name="SalonId">Салон, к которому прикрепляют барбера.</param>
/// <param name="Email">Адрес электронной почты барбера; пробелы по краям не значимы.</param>
public record AddSalonBarberByEmailCommand(Guid SalonId, string Email) : ICommand;
