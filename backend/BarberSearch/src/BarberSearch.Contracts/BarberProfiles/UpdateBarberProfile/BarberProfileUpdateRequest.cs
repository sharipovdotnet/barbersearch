using BarberSearch.Domain.BarberProfiles.Enums;

namespace BarberSearch.Contracts.BarberProfiles.UpdateBarberProfile;

/// <summary>
/// Данные запроса на обновление профиля барбера.
/// </summary>
/// <remarks>
/// Контракт слоя Application: команда <c>UpdateBarberProfileCommand</c> несёт его целиком,
/// а домен получает значения — <c>BarberProfile.UpdateProfile</c> принимает их явными
/// параметрами, потому что на слой Contracts он не ссылается.
/// Грейда здесь нет: <c>Grade</c> меняется только административным сценарием
/// (<c>BarberProfile.ChangeGrade</c>). <see cref="Bio"/> nullable, чтобы описание можно было очистить.
/// <see cref="AdditionalServices"/> — полная замена списка: пустой список очищает поле.
/// <see cref="BufferMinutes"/> = <c>null</c> означает «не менять»: старый клиент, не приславший
/// поле, не сбрасывает настроенный перерыв между клиентами в ноль.
/// <see cref="PhoneNumber"/> = <c>null</c> означает «не менять»: старый клиент не знает
/// о рабочем телефоне. Пустое значение — ошибка, снять рабочий телефон нельзя.
/// <see cref="TelegramUsername"/> = <c>null</c> означает «не менять»: старый клиент не знает
/// о поле и не должен его очищать. Пустая и пробельная строка явно снимают имя, непустая —
/// нормализуется и заменяет текущее; формат проверяет домен.
/// <see cref="MaxUsername"/> = <c>null</c> означает «не менять»; пустая и пробельная строка
/// явно снимают имя MAX, непустая — нормализуется и заменяет текущее; формат проверяет домен.
/// </remarks>
public record BarberProfileUpdateRequest(
    string DisplayName,
    int YearsOfExperience,
    string? Bio,
    List<Language> Languages,
    List<string> CertificatesAndTraining,
    List<string> Achievements,
    List<PaymentMethod> PaymentMethods,
    List<string> CommunicationFormat,
    List<string> Goodies,
    string LatePolicy,
    List<string> AdditionalServices,
    int? BufferMinutes = null,
    string? PhoneNumber = null,
    string? TelegramUsername = null,
    string? MaxUsername = null);
