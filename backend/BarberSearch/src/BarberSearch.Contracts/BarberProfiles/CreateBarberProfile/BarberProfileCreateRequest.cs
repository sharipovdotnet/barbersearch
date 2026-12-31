using BarberSearch.Domain.BarberProfiles.Enums;

namespace BarberSearch.Contracts.BarberProfiles.CreateBarberProfile;

/// <summary>
/// Данные запроса на создание профиля барбера.
/// </summary>
/// <remarks>
/// Контракт слоя Application: команда <c>CreateBarberProfileCommand</c> несёт его целиком,
/// а домен получает значения — <c>BarberProfile.Create</c> принимает их явными параметрами,
/// потому что на слой Contracts он не ссылается. Владелец профиля в запросе не передаётся:
/// это текущий пользователь из токена, поэтому завести профиль на чужой идентификатор нельзя.
/// Enum'ы (<see cref="Language"/>, <see cref="PaymentMethod"/>, <see cref="Grade"/>) приходят из
/// домена: это словарь предметной области, а не деталь транспорта. Грейд необязателен: старый
/// клиент, не приславший его, получает <see cref="Grade.None"/>, как и раньше.
/// <see cref="AdditionalServices"/> тоже необязателен: старый клиент не знает о новом поле,
/// а пустой список и отсутствие поля означают одно и то же — «дополнительных услуг нет».
/// <see cref="BufferMinutes"/> необязателен и по умолчанию равен нулю: перерыв между клиентами
/// сдвигает следующий доступный старт, но не входит в длительность визита и в конец брони.
/// <see cref="PhoneNumber"/> необязателен на уровне контракта ради старых клиентов, но
/// обработчик создания требует его: новый профиль без рабочего телефона не создаётся.
/// <see cref="TelegramUsername"/> необязателен: <c>null</c> — имя Telegram не задано,
/// непустая строка нормализуется и проверяется доменом. Имя не подтверждено, пока владелец
/// не докажет его отдельным шагом через бота.
/// <see cref="MaxUsername"/> необязателен: <c>null</c> — имя MAX не задано, непустая строка
/// нормализуется (без ведущего <c>@</c>, в нижнем регистре) и проверяется доменом.
/// </remarks>
public record BarberProfileCreateRequest(
    string DisplayName,
    int YearsOfExperience,
    string? Bio,
    List<Language> Languages,
    List<string>? CertificatesAndTraining,
    List<string>? Achievements,
    List<PaymentMethod> PaymentMethods,
    List<string>? CommunicationFormat,
    List<string>? Goodies,
    string? LatePolicy,
    Grade Grade = Grade.None,
    List<string>? AdditionalServices = null,
    int BufferMinutes = 0,
    string? PhoneNumber = null,
    string? TelegramUsername = null,
    string? MaxUsername = null);
