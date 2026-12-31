using BarberSearch.Domain.BarberProfiles;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.BarberSalons;
using BarberSearch.Domain.BarberServices;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.HairServices;
using BarberSearch.Domain.Reviews;
using BarberSearch.Domain.Salons;
using BarberSearch.Domain.Specializations;
using BarberSearch.Domain.Users;
using BarberSearch.Infrastructure.Postgresql;
using CSharpFunctionalExtensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shared;
using Xunit;

namespace BarberSearch.IntegrationTests;

/// <summary>
/// Сидирование через реальный <see cref="ApplicationDbContext"/>: доменные фабрики, никаких
/// SQL-вставок «в обход» модели.
/// </summary>
/// <remarks>
/// Рейтинг — исключение: его меняет только публикация отзыва через Application-обработчик,
/// а сценарию поиска нужен управляемый набор значений. Точечный
/// <c>UPDATE barber_profiles SET rating = …</c> допустим и не обходит проверки схемы
/// (rating numeric(3,2), ограничение диапазона остаются в силе).
/// </remarks>
internal sealed class TestData
{
    private readonly TestApp _app;

    public TestData(TestApp app)
    {
        ArgumentNullException.ThrowIfNull(app);

        _app = app;
    }

    /// <summary>
    /// Создаёт пользователя-барбера и его профиль (активный, подтверждённый).
    /// </summary>
    /// <remarks>
    /// <paramref name="languages"/> по умолчанию <c>null</c>: домен подставляет <c>Ru</c>,
    /// а существующие вызовы не меняются. Явный список нужен тестам фильтра по языку.
    /// <paramref name="additionalServices"/> — тот же приём для фильтра по дополнительным услугам.
    /// </remarks>
    public async Task<BarberProfile> CreateBarberProfileAsync(
        string displayName,
        string? email = null,
        List<Language>? languages = null,
        List<string>? additionalServices = null)
    {
        var user = await _app.CreateUserAsync(
            email ?? $"barber-{Guid.NewGuid():N}@barbersearch.test",
            UserRole.Barber);

        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var profile = Require(BarberProfile.Create(
            userId: user.Id,
            displayName: displayName,
            yearsOfExperience: 5,
            bio: null,
            languages: languages,
            certificatesAndTraining: null,
            achievements: null,
            paymentMethods: null,
            communicationFormat: null,
            goodies: null,
            latePolicy: null,
            additionalServices: additionalServices,
            telegramUsername: "barber_" + Guid.NewGuid().ToString("N")[..12]));

        Require(profile.Verify());

        db.BarberProfiles.Add(profile);
        await db.SaveChangesAsync();

        return profile;
    }

    /// <summary>
    /// Создаёт пользователя с ролью <c>Barber</c>, но без профиля барбера — состояние
    /// одобренной заявки до завершения онбординга. Это цель прикрепления по email.
    /// </summary>
    /// <param name="email">Адрес электронной почты пользователя.</param>
    /// <param name="isActive">Оставить ли аккаунт включённым.</param>
    public async Task<User> CreateBarberUserWithoutProfileAsync(
        string email,
        bool isActive = true)
    {
        var user = await _app.CreateUserAsync(email, UserRole.Barber);

        if (isActive)
        {
            return user;
        }

        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var tracked = await db.Users.SingleAsync(candidate => candidate.Id == user.Id);

        Require(tracked.Deactivate());
        await db.SaveChangesAsync();

        return tracked;
    }

    /// <summary>
    /// Создаёт барбера, салон и услугу — всё, что нужно для <c>POST api/bookings</c>.
    /// </summary>
    /// <remarks>
    /// <paramref name="durationMinutes"/> задаёт длительность визита и у справочной услуги,
    /// и у пары «барбер — услуга»; <paramref name="bufferMinutes"/> — перерыв между клиентами
    /// профиля. Оба параметра необязательны: существующие вызовы сохраняют прежние 30 минут
    /// и нулевой буфер. <paramref name="phoneNumber"/> — рабочий телефон профиля; <c>null</c>
    /// оставляет профиль без номера, как у legacy-профилей.
    /// </remarks>
    public async Task<SeededBarber> CreateBookableBarberAsync(
        string displayName,
        string city = "Berlin",
        string? email = null,
        int durationMinutes = 30,
        int bufferMinutes = 0,
        string? phoneNumber = null,
        string? telegramUsername = null)
    {
        telegramUsername ??= "barber_" + Guid.NewGuid().ToString("N")[..12];

        var user = await _app.CreateUserAsync(
            email ?? $"barber-{Guid.NewGuid():N}@barbersearch.test",
            UserRole.Barber);

        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var salon = Require(Salon.Create(
            name: $"Salon {displayName}",
            address: "Teststrasse 1",
            city: city,
            country: "Germany",
            timeZoneId: "Europe/Berlin",
            latitude: 52.5200,
            longitude: 13.4050));

        // У услуги обязательна специализация: её категория и есть категория услуги.
        var specialization = Require(Specialization.Create(
            $"Haircut {displayName}",
            ServiceCategory.Haircut));

        var hairService = Require(HairService.Create(
            name: $"Haircut {displayName}",
            specializationId: specialization.Id,
            defaultDurationMinutes: durationMinutes));

        db.Salons.Add(salon);
        db.Specializations.Add(specialization);
        db.HairServices.Add(hairService);
        await db.SaveChangesAsync();

        var profile = Require(BarberProfile.Create(
            userId: user.Id,
            displayName: displayName,
            yearsOfExperience: 5,
            bio: null,
            languages: null,
            certificatesAndTraining: null,
            achievements: null,
            paymentMethods: null,
            communicationFormat: null,
            goodies: null,
            latePolicy: null,
            bufferMinutes: bufferMinutes,
            phoneNumber: phoneNumber,
            telegramUsername: telegramUsername));

        Require(profile.Verify());
        Require(profile.AddSalon(salon.Id, isPrimary: true));
        Require(profile.AddService(hairService.Id, price: 45.00m, durationMinutes: durationMinutes));

        // Круглосуточное расписание — только для тестов: создание брони с 2026-11-28 требует,
        // чтобы день был рабочим, а времена в сценариях приходят из UTC-часов и не должны
        // зависеть от перехода на летнее время. Проверки расписания живут в отдельных тестах
        // (BarberScheduleTests, ScheduleConflictApiTests), где неделя задаётся явно.
        var link = profile.Salons.Single();

        foreach (var day in Enum.GetValues<DayOfWeek>())
        {
            Require(link.AddWorkingSchedule(day, TimeOnly.MinValue, new TimeOnly(23, 59)));
        }

        db.BarberProfiles.Add(profile);
        await db.SaveChangesAsync();

        return new SeededBarber(
            user,
            profile,
            salon,
            hairService,
            profile.Services.Single());
    }

    /// <summary>
    /// Создаёт барбера с двумя салонами: первый — основной. Нужно для проверки
    /// <c>SetPrimarySalon</c> и отложенного exclusion-ограничения (R-06).
    /// </summary>
    public async Task<SeededBarberWithSalons> CreateBarberWithSalonsAsync(
        string displayName,
        string email,
        string city = "Berlin")
    {
        var user = await _app.CreateUserAsync(email, UserRole.Barber);

        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var primary = Require(Salon.Create(
            name: $"{displayName} Primary",
            address: "Teststrasse 1",
            city: city,
            country: "Germany",
            timeZoneId: "Europe/Berlin",
            latitude: 52.5200,
            longitude: 13.4050));

        var secondary = Require(Salon.Create(
            name: $"{displayName} Secondary",
            address: "Teststrasse 2",
            city: city,
            country: "Germany",
            timeZoneId: "Europe/Berlin",
            latitude: 52.5300,
            longitude: 13.4150));

        db.Salons.AddRange(primary, secondary);
        await db.SaveChangesAsync();

        var profile = Require(BarberProfile.Create(
            userId: user.Id,
            displayName: displayName,
            yearsOfExperience: 5,
            bio: null,
            languages: null,
            certificatesAndTraining: null,
            achievements: null,
            paymentMethods: null,
            communicationFormat: null,
            goodies: null,
            latePolicy: null));

        Require(profile.Verify());
        Require(profile.AddSalon(primary.Id, isPrimary: true));
        Require(profile.AddSalon(secondary.Id));

        db.BarberProfiles.Add(profile);
        await db.SaveChangesAsync();

        return new SeededBarberWithSalons(user, profile, primary, secondary);
    }

    /// <summary>
    /// Создаёт завершённую бронь и отзыв по ней; <paramref name="published"/> = <c>true</c>
    /// публикует отзыв сразу (для негативного кейса «скрытие без токена не сработало»).
    /// </summary>
    /// <remarks>
    /// Бронь завершена доменными методами, а не SQL: отзыв можно создать только по
    /// состоявшемуся визиту, и тест не должен обходить это правило.
    /// </remarks>
    public async Task<Guid> CreateReviewAsync(
        SeededBarber barber,
        Guid customerId,
        int rating = 5,
        bool published = false)
    {
        ArgumentNullException.ThrowIfNull(barber);

        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var startAt = DateTimeOffset.UtcNow.AddDays(-2);
        var booking = Require(Booking.Create(
            customerId,
            barber.Profile.Id,
            barber.Service.Id,
            barber.Salon.Id,
            startAt,
            startAt.AddMinutes(30),
            45m,
            $"review-seed-{Guid.NewGuid():N}"));

        Require(booking.Confirm());
        Require(booking.Complete());

        var review = Require(Review.Create(booking, customerId, rating, "Seeded review"));

        if (published)
        {
            Require(review.Publish());
        }

        db.Bookings.Add(booking);
        db.Reviews.Add(review);
        await db.SaveChangesAsync();

        return review.Id;
    }

    /// <summary>
    /// Создаёт бронь заданного клиента у заданного барбера на заданное время.
    /// </summary>
    /// <remarks>
    /// Статус проставляется доменными переходами, а не SQL-записью: у брони есть правила
    /// переходов и exclusion-ограничение, которые тест не должен обходить. Заметка барбера
    /// пишется доменным методом <c>AddBarberNote</c>: она тримится и пустая становится
    /// <c>null</c> — так же, как в рабочем сценарии.
    /// </remarks>
    /// <param name="barber">Забронированный барбер: профиль, услуга и салон.</param>
    /// <param name="customerId">Клиент брони.</param>
    /// <param name="startAt">Начало визита в UTC.</param>
    /// <param name="status">Итоговый статус; по умолчанию <see cref="BookingStatus.Pending"/>.</param>
    /// <param name="price">Снимок цены; по умолчанию совпадает с ценой услуги у <paramref name="barber"/>.</param>
    /// <param name="customerNote">Заметка клиента или <c>null</c>.</param>
    /// <param name="barberNote">Заметка барбера или <c>null</c>.</param>
    /// <param name="durationMinutes">Длительность визита в минутах.</param>
    public async Task<SeededBooking> CreateBookingAsync(
        SeededBarber barber,
        Guid customerId,
        DateTimeOffset startAt,
        BookingStatus status = BookingStatus.Pending,
        decimal price = 45m,
        string? customerNote = null,
        string? barberNote = null,
        int durationMinutes = 30)
    {
        ArgumentNullException.ThrowIfNull(barber);

        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var booking = Require(Booking.Create(
            customerId,
            barber.Profile.Id,
            barber.Service.Id,
            barber.Salon.Id,
            startAt,
            startAt.AddMinutes(durationMinutes),
            price,
            $"test-booking-{Guid.NewGuid():N}",
            customerNote));

        switch (status)
        {
            case BookingStatus.Pending:
                break;
            case BookingStatus.Confirmed:
                Require(booking.Confirm());
                break;
            case BookingStatus.Cancelled:
                Require(booking.Cancel());
                break;
            case BookingStatus.Completed:
                Require(booking.Confirm());
                Require(booking.Complete());
                break;
            case BookingStatus.NoShow:
                Require(booking.Confirm());
                Require(booking.MarkNoShow());
                break;
            default:
                throw new ArgumentOutOfRangeException(
                    nameof(status),
                    status,
                    "Unsupported seeded booking status.");
        }

        if (barberNote is not null)
        {
            Require(booking.AddBarberNote(barberNote));
        }

        db.Bookings.Add(booking);
        await db.SaveChangesAsync();

        return new SeededBooking(booking.Id, booking.StartAt, booking.Status);
    }

    /// <summary>
    /// Создаёт гостевую бронь (walk-in) — без аккаунта клиента.
    /// </summary>
    /// <remarks>
    /// Нужна статистике гостевых записей: у такой строки <c>user_id</c> = <c>NULL</c>,
    /// а контакт лежит в самой брони. Статус проставляется теми же доменными переходами,
    /// что и у обычной брони.
    /// </remarks>
    public async Task<SeededBooking> CreateGuestBookingAsync(
        SeededBarber barber,
        DateTimeOffset startAt,
        BookingStatus status = BookingStatus.Pending,
        decimal price = 45m,
        string guestFirstName = "Гость",
        string? guestPhone = "+79990000000",
        int durationMinutes = 30)
    {
        ArgumentNullException.ThrowIfNull(barber);

        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var booking = Require(Booking.Create(
            userId: null,
            barber.Profile.Id,
            barber.Service.Id,
            barber.Salon.Id,
            startAt,
            startAt.AddMinutes(durationMinutes),
            price,
            $"test-guest-booking-{Guid.NewGuid():N}",
            guestFirstName: guestFirstName,
            guestPhone: guestPhone));

        switch (status)
        {
            case BookingStatus.Pending:
                break;
            case BookingStatus.Confirmed:
                Require(booking.Confirm());
                break;
            case BookingStatus.Cancelled:
                Require(booking.Cancel());
                break;
            case BookingStatus.Completed:
                Require(booking.Confirm());
                Require(booking.Complete());
                break;
            case BookingStatus.NoShow:
                Require(booking.Confirm());
                Require(booking.MarkNoShow());
                break;
            default:
                throw new ArgumentOutOfRangeException(
                    nameof(status),
                    status,
                    "Unsupported seeded booking status.");
        }

        db.Bookings.Add(booking);
        await db.SaveChangesAsync();

        return new SeededBooking(booking.Id, booking.StartAt, booking.Status);
    }

    /// <summary>
    /// Сдвигает <c>created_at</c> брони: статистика периода считает записи по этой метке,
    /// а домен ставит её системными часами.
    /// </summary>
    /// <remarks>
    /// Точечный <c>UPDATE</c> не обходит проверки схемы: колонка остаётся
    /// <c>timestamp with time zone</c>, ограничения статуса и цены не меняются.
    /// </remarks>
    public async Task SetBookingCreatedAtAsync(
        Guid bookingId,
        DateTimeOffset createdAt)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE bookings
            SET created_at = {createdAt}, updated_at = {createdAt}
            WHERE id = {bookingId}
            """);
    }

    /// <summary>
    /// Сдвигает <c>created_at</c> отзыва для проверки периода качества.
    /// </summary>
    public async Task SetReviewCreatedAtAsync(
        Guid reviewId,
        DateTimeOffset createdAt)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE reviews
            SET created_at = {createdAt}, updated_at = {createdAt}
            WHERE id = {reviewId}
            """);
    }

    /// <summary>
    /// Создаёт отзыв по уже существующей завершённой брони.
    /// </summary>
    /// <remarks>
    /// Отличается от <see cref="CreateReviewAsync"/> тем, что не создаёт свою бронь:
    /// статистике нужен отзыв именно по визиту выбранного периода.
    /// </remarks>
    public async Task<Guid> CreateReviewForBookingAsync(
        Guid bookingId,
        Guid customerId,
        int rating = 5,
        bool published = false)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var booking = await db.Bookings.SingleAsync(
            row => row.Id == bookingId,
            CancellationToken.None);

        var review = Require(Review.Create(booking, customerId, rating, "Seeded review"));

        if (published)
        {
            Require(review.Publish());
        }

        db.Reviews.Add(review);
        await db.SaveChangesAsync();

        return review.Id;
    }

    /// <summary>
    /// Создаёт заблокированного пользователя — цель для <c>POST api/users/{id}/activation</c>.
    /// </summary>
    public async Task<User> CreateBlockedUserAsync(string email)
    {
        var created = await _app.CreateUserAsync(email);

        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        // Загружаем в этом контексте: xmin — shadow-свойство, и у сущности из чужого
        // контекста его значения нет, поэтому UPDATE с optimistic concurrency дал бы 0 строк.
        var user = await db.Users.SingleAsync(candidate => candidate.Id == created.Id);

        Require(user.Deactivate());
        await db.SaveChangesAsync();

        return user;
    }

    /// <summary>
    /// Добавляет барберу активный салон в указанном городе — для фильтра по городу.
    /// </summary>
    public async Task<Salon> AttachSalonAsync(Guid barberProfileId, string city)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var salon = Require(Salon.Create(
            name: $"Salon {Guid.NewGuid():N}",
            address: "Teststrasse 1",
            city: city,
            country: "Germany",
            timeZoneId: "Europe/Berlin",
            latitude: 52.5200,
            longitude: 13.4050));

        var profile = await db.BarberProfiles
            .Include(x => x.Salons)
            .FirstAsync(x => x.Id == barberProfileId);

        db.Salons.Add(salon);
        Require(profile.AddSalon(salon.Id, isPrimary: true));
        await db.SaveChangesAsync();

        return salon;
    }

    /// <summary>
    /// Создаёт строку справочника специализаций; <paramref name="isActive"/> = <c>false</c>
    /// нужен, чтобы проверить «только активные».
    /// </summary>
    /// <param name="name">Название специализации.</param>
    /// <param name="isActive">Видна ли строка в публичном справочнике.</param>
    /// <param name="category">Категория услуг направления.</param>
    public async Task<Specialization> CreateSpecializationAsync(
        string name,
        bool isActive = true,
        ServiceCategory category = ServiceCategory.Haircut)
    {
        var specialization = Require(Specialization.Create(name, category, $"About {name}"));

        if (!isActive)
        {
            Require(specialization.Deactivate());
        }

        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.Specializations.Add(specialization);
        await db.SaveChangesAsync();

        return specialization;
    }

    /// <summary>
    /// Возвращает специализацию заданной категории: создаёт её, если в справочнике такой ещё нет.
    /// </summary>
    /// <remarks>
    /// Нужна хелперам, которые создают услугу без явной специализации: у услуги
    /// обязательна ссылка на специализацию, а категория теперь живёт только там.
    /// </remarks>
    /// <param name="category">Категория услуг направления.</param>
    public async Task<Specialization> EnsureSpecializationAsync(ServiceCategory category)
    {
        var name = $"Категория {category}";

        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var existing = await db.Specializations
            .FirstOrDefaultAsync(specialization => specialization.Name == name);

        if (existing is not null)
        {
            return existing;
        }

        var created = Require(Specialization.Create(
            name,
            category,
            "Служебная специализация категории для тестов."));
        db.Specializations.Add(created);
        await db.SaveChangesAsync();

        return created;
    }

    /// <summary>
    /// Создаёт строку справочника услуг; <paramref name="isActive"/> = <c>false</c> нужен,
    /// чтобы проверить «только активные».
    /// </summary>
    /// <remarks>
    /// Категории у услуги нет: она берётся из специализации. Если
    /// <paramref name="specializationId"/> не задан, создаётся (или берётся) специализация
    /// категории <paramref name="category"/>.
    /// </remarks>
    /// <param name="name">Название услуги.</param>
    /// <param name="category">Категория специализации, если специализация не задана явно.</param>
    /// <param name="defaultDurationMinutes">Длительность по умолчанию, минуты.</param>
    /// <param name="isActive">Включена ли строка в публичный справочник.</param>
    /// <param name="specializationId">Специализация услуги; <c>null</c> — по категории.</param>
    public async Task<HairService> CreateHairServiceAsync(
        string name,
        ServiceCategory category = ServiceCategory.Haircut,
        int defaultDurationMinutes = 30,
        bool isActive = true,
        Guid? specializationId = null)
    {
        var targetSpecializationId = specializationId
            ?? (await EnsureSpecializationAsync(category)).Id;

        var hairService = Require(HairService.Create(
            name,
            targetSpecializationId,
            defaultDurationMinutes,
            $"About {name}"));

        if (!isActive)
        {
            Require(hairService.Deactivate());
        }

        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.HairServices.Add(hairService);
        await db.SaveChangesAsync();

        return hairService;
    }

    /// <summary>
    /// Создаёт строку справочника салонов; <paramref name="isActive"/> = <c>false</c> нужен,
    /// чтобы проверить фильтр статуса админского каталога.
    /// </summary>
    public async Task<Salon> CreateSalonAsync(
        string name,
        string city = "Berlin",
        string address = "Teststrasse 1",
        string country = "Germany",
        string timeZoneId = "Europe/Berlin",
        double latitude = 52.5200,
        double longitude = 13.4050,
        string? postalCode = null,
        string? phoneNumber = null,
        string? websiteUrl = null,
        bool isActive = true)
    {
        var salon = Require(Salon.Create(
            name: name,
            address: address,
            city: city,
            country: country,
            timeZoneId: timeZoneId,
            latitude: latitude,
            longitude: longitude,
            postalCode: postalCode,
            phoneNumber: phoneNumber,
            websiteUrl: websiteUrl));

        if (!isActive)
        {
            Require(salon.Deactivate());
        }

        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.Salons.Add(salon);
        await db.SaveChangesAsync();

        return salon;
    }

    /// <summary>
    /// Привязывает существующий салон к профилю через доменный метод.
    /// </summary>
    public async Task AttachSalonAsync(Guid barberProfileId, Guid salonId)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var profile = await db.BarberProfiles
            .Include(x => x.Salons)
            .FirstAsync(x => x.Id == barberProfileId);

        Require(profile.AddSalon(salonId));
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Переводит профиль в заданное состояние подтверждения и активности доменными методами.
    /// </summary>
    public async Task SetBarberProfileStateAsync(
        Guid barberProfileId,
        bool isVerified,
        bool isActive)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var profile = await db.BarberProfiles.FirstAsync(x => x.Id == barberProfileId);

        Require(isVerified ? profile.Verify() : profile.Unverify());
        Require(isActive ? profile.Activate() : profile.Deactivate());
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Выключает связь «барбер — услуга»: <c>usageCount</c> обязан её не учитывать.
    /// </summary>
    public async Task DeactivateServiceLinkAsync(Guid barberProfileId, Guid hairServiceId)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var profile = await db.BarberProfiles
            .Include(x => x.Services)
            .FirstAsync(x => x.Id == barberProfileId);

        var link = profile.Services.Single(x => x.HairServiceId == hairServiceId);

        Require(link.Deactivate());
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Число связей «барбер — услуга» у строки справочника: после выключения строки они
    /// остаются, и «Выключить» ничего не каскадит.
    /// </summary>
    public async Task<int> CountHairServiceLinksAsync(Guid hairServiceId)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        return await db.BarberServices.CountAsync(link => link.HairServiceId == hairServiceId);
    }

    /// <summary>
    /// Привязывает специализацию к профилю через доменный метод — так же, как это делает
    /// кабинет барбера.
    /// </summary>
    public async Task AddSpecializationAsync(Guid barberProfileId, Guid specializationId)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var profile = await db.BarberProfiles
            .Include(x => x.BarberSpecializations)
            .FirstAsync(x => x.Id == barberProfileId);

        Require(profile.AddSpecialization(specializationId));
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Привязывает услугу справочника к профилю с ценой и длительностью.
    /// </summary>
    public async Task AttachHairServiceAsync(
        Guid barberProfileId,
        Guid hairServiceId,
        decimal price = 40.00m,
        int durationMinutes = 30)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var profile = await db.BarberProfiles
            .Include(x => x.Services)
            .FirstAsync(x => x.Id == barberProfileId);

        Require(profile.AddService(hairServiceId, price, durationMinutes));
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Ставит исключение на дату в указанном салоне профиля: выходной или свои часы.
    /// </summary>
    /// <remarks>
    /// Нужно фильтру доступности: исключение важнее недельного шаблона, и именно его
    /// проверяет поиск по времени. Подтверждённый профиль не меняется — правится только
    /// дочерняя строка расписания.
    /// </remarks>
    /// <param name="barberProfileId">Профиль барбера.</param>
    /// <param name="salonId">Салон, к которому привязан профиль.</param>
    /// <param name="date">Локальная дата исключения.</param>
    /// <param name="isDayOff"><c>true</c> — выходной, иначе свои часы.</param>
    /// <param name="startTime">Начало собственных часов (для выходного не используется).</param>
    /// <param name="endTime">Конец собственных часов (для выходного не используется).</param>
    public async Task SetScheduleExceptionAsync(
        Guid barberProfileId,
        Guid salonId,
        DateOnly date,
        bool isDayOff,
        TimeOnly startTime = default,
        TimeOnly endTime = default)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var profile = await db.BarberProfiles
            .Include(x => x.Salons)
            .ThenInclude(x => x.ScheduleExceptions)
            .FirstAsync(x => x.Id == barberProfileId);

        var link = profile.Salons.Single(x => x.SalonId == salonId);

        Require(link.SetScheduleException(date, isDayOff, startTime, endTime));
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Добавляет отпуск профиля в UTC.
    /// </summary>
    /// <param name="barberProfileId">Профиль барбера.</param>
    /// <param name="startAt">Начало отпуска в UTC.</param>
    /// <param name="endAt">Окончание отпуска в UTC.</param>
    public async Task AddTimeOffAsync(
        Guid barberProfileId,
        DateTimeOffset startAt,
        DateTimeOffset endAt)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var profile = await db.BarberProfiles
            .Include(x => x.TimeOffs)
            .FirstAsync(x => x.Id == barberProfileId);

        Require(profile.AddTimeOff(startAt, endAt));
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Добавляет рабочий день в недельный шаблон указанного салона профиля.
    /// </summary>
    /// <remarks>
    /// Нужен неосновному салону: <see cref="CreateBookableBarberAsync"/> заполняет неделю
    /// только у своего основного, а <see cref="AttachSalonAsync(Guid, Guid)"/> создаёт
    /// связь без расписания.
    /// </remarks>
    /// <param name="barberProfileId">Профиль барбера.</param>
    /// <param name="salonId">Салон, к которому привязан профиль.</param>
    /// <param name="dayOfWeek">День недели.</param>
    /// <param name="startTime">Начало рабочего дня.</param>
    /// <param name="endTime">Конец рабочего дня.</param>
    public async Task AddWorkingScheduleAsync(
        Guid barberProfileId,
        Guid salonId,
        DayOfWeek dayOfWeek,
        TimeOnly startTime,
        TimeOnly endTime)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var profile = await db.BarberProfiles
            .Include(x => x.Salons)
            .ThenInclude(x => x.WorkingSchedules)
            .FirstAsync(x => x.Id == barberProfileId);

        var link = profile.Salons.Single(x => x.SalonId == salonId);

        Require(link.AddWorkingSchedule(dayOfWeek, startTime, endTime));
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Проставляет сохранённый рейтинг и число отзывов — так, как это сделал бы обработчик
    /// публикации отзыва.
    /// </summary>
    public async Task SetRatingAsync(Guid barberProfileId, decimal rating, int reviewsCount = 1)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var updated = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE barber_profiles
            SET rating = {rating}, reviews_count = {reviewsCount}
            WHERE id = {barberProfileId}
            """);

        Assert.Equal(1, updated);
    }

    /// <summary>
    /// Читает связи «барбер — салон» без кэша контекста: используется после HTTP-запроса.
    /// </summary>
    public async Task<IReadOnlyList<BarberSalon>> GetSalonLinksAsync(Guid barberProfileId)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        return await db.BarberSalons
            .AsNoTracking()
            .Where(link => link.BarberProfileId == barberProfileId)
            .OrderBy(link => link.Id)
            .ToListAsync();
    }

    /// <summary>
    /// Вставляет строку журнала аудита напрямую SQL-запросом.
    /// </summary>
    /// <remarks>
    /// Строка аудита — инфраструктурная запись без доменных правил: <c>AuditTrail</c> пишет
    /// только реальные изменения через репозитории, а тесту нужны точные <c>occurred_at</c>,
    /// автор и <c>payload</c>. Вставка идёт через тот же <see cref="ApplicationDbContext"/>
    /// и тот же тип параметров, что и у приложения; <c>jsonb</c> приводится явно.
    /// </remarks>
    /// <param name="occurredAt">Момент фиксации изменения.</param>
    /// <param name="actorUserId">Автор; <c>null</c> — системная запись.</param>
    /// <param name="action">Действие вида <c>{entity}.{created|updated|deleted}</c>.</param>
    /// <param name="entityType">Стабильное имя типа сущности.</param>
    /// <param name="entityId">Идентификатор изменённой сущности.</param>
    /// <param name="payload">JSON с изменениями или значениями.</param>
    /// <returns>Идентификатор вставленной строки.</returns>
    public async Task<Guid> SeedAuditAsync(
        DateTimeOffset occurredAt,
        Guid? actorUserId,
        string action,
        string entityType,
        Guid entityId,
        string payload)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(payload);

        var id = Guid.CreateVersion7();

        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO audit_log (id, occurred_at, actor_user_id, action, entity_type, entity_id, payload)
            VALUES ({id}, {occurredAt}, {actorUserId}, {action}, {entityType}, {entityId}, {payload}::jsonb)
            """);
        Assert.Equal(1, inserted);

        return id;
    }

    /// <summary>
    /// Читает строки журнала аудита напрямую из контекста: тест сравнивает фактическую запись
    /// (<c>action</c>, <c>entity_type</c>, <c>entity_id</c>, автора и <c>payload</c>),
    /// а не только ответ API. Порядок — свежие сверху, как у админской ленты.
    /// </summary>
    public async Task<IReadOnlyList<AuditRowSnapshot>> ReadAuditRowsAsync()
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var rows = await db.AuditLogs
            .AsNoTracking()
            .OrderByDescending(row => row.OccurredAt)
            .ThenByDescending(row => row.Id)
            .ToListAsync();

        return rows
            .Select(row => new AuditRowSnapshot(
                row.Id,
                row.OccurredAt,
                row.ActorUserId,
                row.Action,
                row.EntityType,
                row.EntityId,
                row.Payload))
            .ToList();
    }

    /// <summary>
    /// Число строк журнала аудита; <paramref name="entityType"/> сужает счётчик до одного типа
    /// — так проверяется «создание брони не добавило ни одной строки <c>booking</c>».
    /// </summary>
    /// <param name="entityType">Стабильное имя типа или <c>null</c> — все строки.</param>
    public async Task<int> CountAuditRowsAsync(string? entityType = null)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var query = db.AuditLogs.AsNoTracking();

        if (entityType is not null)
        {
            query = query.Where(row => row.EntityType == entityType);
        }

        return await query.CountAsync();
    }

    private static T Require<T>(Result<T, Failure> result)
    {
        if (result.IsFailure)
        {
            throw new InvalidOperationException(
                $"Seeding failed: {string.Join("; ", result.Error.Errors.Select(error => $"{error.Code}: {error.Message}"))}");
        }

        return result.Value;
    }

    private static void Require(UnitResult<Failure> result)
    {
        if (result.IsFailure)
        {
            throw new InvalidOperationException(
                $"Seeding failed: {string.Join("; ", result.Error.Errors.Select(error => $"{error.Code}: {error.Message}"))}");
        }
    }
}
