using BarberSearch.Domain;
using BarberSearch.Domain.BarberProfiles;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.HairServices;
using BarberSearch.Domain.Reviews;
using BarberSearch.Domain.Salons;
using BarberSearch.Domain.Specializations;
using BarberSearch.Domain.Users;
using CSharpFunctionalExtensions;
using Shared;
using Xunit;

namespace BarberSearch.Domain.UnitTests;

/// <summary>
/// Границы длины пользовательских строк: значение ровно по пределу проходит, на символ
/// больше — доменная ошибка валидации с кодом <c>{сущность}.{поле}.tooLong</c>, а не
/// <c>DbUpdateException</c>/500 из-за колонки <c>varchar(n)</c>.
/// </summary>
/// <remarks>
/// Лимиты — каноническая таблица <c>prompts/string-lengths/00-overview.md</c> и константы
/// <see cref="Constants"/>. Хэши, <c>SecurityStamp</c>, тела писем и <c>AuditLog.Payload</c>
/// сюда не входят: это внутренние данные, для них достаточно длины колонки. Телефон и
/// <c>DisplayName</c> проверяют свои объекты-значения, их границы закреплены в
/// <c>PhoneNumberTests</c>/<c>DisplayNameTests</c> и здесь не дублируются.
/// </remarks>
public class StringLengthLimitTests
{
    private static readonly DateTimeOffset Start = new(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);

    // ---- User: FirstName / LastName -------------------------------------------------------

    [Fact]
    public void UserFirstName_AtLimit_Succeeds()
    {
        var name = new string('a', Constants.MAX_USER_FIRST_NAME_LENGTH);

        var result = User.Create("barber@example.com", "hash", name, "Petrov");

        Assert.True(result.IsSuccess);
        Assert.Equal(name, result.Value.FirstName);
    }

    [Fact]
    public void UserFirstName_AboveLimit_Fails()
    {
        var name = new string('a', Constants.MAX_USER_FIRST_NAME_LENGTH + 1);

        var result = User.Create("barber@example.com", "hash", name, "Petrov");

        AssertTooLong(result.Error, "user.firstName.tooLong", "firstName");
    }

    [Fact]
    public void UserLastName_AtLimit_Succeeds()
    {
        var name = new string('a', Constants.MAX_USER_LAST_NAME_LENGTH);

        var result = User.Create("barber@example.com", "hash", "Ivan", name);

        Assert.True(result.IsSuccess);
        Assert.Equal(name, result.Value.LastName);
    }

    [Fact]
    public void UserLastName_AboveLimit_Fails()
    {
        var name = new string('a', Constants.MAX_USER_LAST_NAME_LENGTH + 1);

        var result = User.Create("barber@example.com", "hash", "Ivan", name);

        AssertTooLong(result.Error, "user.lastName.tooLong", "lastName");
    }

    [Fact]
    public void UpdateProfile_FirstNameAboveLimit_Fails()
    {
        var user = CreateUser();

        var result = user.UpdateProfile(
            new string('a', Constants.MAX_USER_FIRST_NAME_LENGTH + 1),
            "Petrov",
            null,
            null);

        AssertTooLong(result.Error, "user.firstName.tooLong", "firstName");
        Assert.Equal("Ivan", user.FirstName);
    }

    [Fact]
    public void UpdateProfile_LastNameAboveLimit_Fails()
    {
        var user = CreateUser();

        var result = user.UpdateProfile(
            "Ivan",
            new string('a', Constants.MAX_USER_LAST_NAME_LENGTH + 1),
            null,
            null);

        AssertTooLong(result.Error, "user.lastName.tooLong", "lastName");
        Assert.Equal("Petrov", user.LastName);
    }

    // ---- Salon: Name / Address / City / PostalCode / Country / TimeZoneId ----------------

    [Fact]
    public void SalonName_AtLimit_Succeeds()
    {
        var name = new string('a', Constants.MAX_SALON_NAME_LENGTH);

        var result = Salon.Create(name, "Tverskaya 1", "Moscow", "RU", "Europe/Moscow", 55, 37);

        Assert.True(result.IsSuccess);
        Assert.Equal(name, result.Value.Name);
    }

    [Fact]
    public void SalonName_AboveLimit_Fails()
    {
        var result = Salon.Create(
            new string('a', Constants.MAX_SALON_NAME_LENGTH + 1),
            "Tverskaya 1",
            "Moscow",
            "RU",
            "Europe/Moscow",
            55,
            37);

        AssertTooLong(result.Error, "salon.name.tooLong", "name");
    }

    [Fact]
    public void SalonAddress_AtLimit_Succeeds()
    {
        var address = new string('a', Constants.MAX_SALON_ADDRESS_LENGTH);

        var result = Salon.Create("Barbershop", address, "Moscow", "RU", "Europe/Moscow", 55, 37);

        Assert.True(result.IsSuccess);
        Assert.Equal(address, result.Value.Address);
    }

    [Fact]
    public void SalonAddress_AboveLimit_Fails()
    {
        var result = Salon.Create(
            "Barbershop",
            new string('a', Constants.MAX_SALON_ADDRESS_LENGTH + 1),
            "Moscow",
            "RU",
            "Europe/Moscow",
            55,
            37);

        AssertTooLong(result.Error, "salon.address.tooLong", "address");
    }

    [Fact]
    public void SalonCity_AtLimit_Succeeds()
    {
        var city = new string('a', Constants.MAX_SALON_CITY_LENGTH);

        var result = Salon.Create("Barbershop", "Tverskaya 1", city, "RU", "Europe/Moscow", 55, 37);

        Assert.True(result.IsSuccess);
        Assert.Equal(city, result.Value.City);
    }

    [Fact]
    public void SalonCity_AboveLimit_Fails()
    {
        var result = Salon.Create(
            "Barbershop",
            "Tverskaya 1",
            new string('a', Constants.MAX_SALON_CITY_LENGTH + 1),
            "RU",
            "Europe/Moscow",
            55,
            37);

        AssertTooLong(result.Error, "salon.city.tooLong", "city");
    }

    [Fact]
    public void SalonCountry_AtLimit_Succeeds()
    {
        var country = new string('a', Constants.MAX_SALON_COUNTRY_LENGTH);

        var result = Salon.Create("Barbershop", "Tverskaya 1", "Moscow", country, "Europe/Moscow", 55, 37);

        Assert.True(result.IsSuccess);
        Assert.Equal(country, result.Value.Country);
    }

    [Fact]
    public void SalonCountry_AboveLimit_Fails()
    {
        var result = Salon.Create(
            "Barbershop",
            "Tverskaya 1",
            "Moscow",
            new string('a', Constants.MAX_SALON_COUNTRY_LENGTH + 1),
            "Europe/Moscow",
            55,
            37);

        AssertTooLong(result.Error, "salon.country.tooLong", "country");
    }

    [Fact]
    public void SalonPostalCode_AtLimitAndNull_Succeed()
    {
        var postalCode = new string('1', Constants.MAX_SALON_POSTAL_CODE_LENGTH);

        var withValue = Salon.Create(
            "Barbershop", "Tverskaya 1", "Moscow", "RU", "Europe/Moscow", 55, 37, postalCode);
        var withNull = Salon.Create(
            "Barbershop", "Tverskaya 1", "Moscow", "RU", "Europe/Moscow", 55, 37);

        Assert.True(withValue.IsSuccess);
        Assert.Equal(postalCode, withValue.Value.PostalCode);
        Assert.True(withNull.IsSuccess);
        Assert.Null(withNull.Value.PostalCode);
    }

    [Fact]
    public void SalonPostalCode_AboveLimit_Fails()
    {
        var result = Salon.Create(
            "Barbershop",
            "Tverskaya 1",
            "Moscow",
            "RU",
            "Europe/Moscow",
            55,
            37,
            new string('1', Constants.MAX_SALON_POSTAL_CODE_LENGTH + 1));

        AssertTooLong(result.Error, "salon.postalCode.tooLong", "postalCode");
    }

    [Fact]
    public void SalonTimeZoneId_AboveLimit_Fails()
    {
        var result = Salon.Create(
            "Barbershop",
            "Tverskaya 1",
            "Moscow",
            "RU",
            new string('a', Constants.MAX_TIME_ZONE_ID_LENGTH + 1),
            55,
            37);

        // Ровно предел здесь недостижим: у валидного идентификатора IANA длина заведомо
        // меньше 100, а 100-символьная строка — не часовой пояс. Проверяем отказ и
        // отдельно — что валидный пояс проходит.
        AssertTooLong(result.Error, "salon.timeZoneId.tooLong", "timeZoneId");
    }

    [Fact]
    public void SalonTimeZoneId_ValidId_Succeeds()
    {
        var result = Salon.Create(
            "Barbershop", "Tverskaya 1", "Moscow", "RU", "Europe/Moscow", 55, 37);

        Assert.True(result.IsSuccess);
        Assert.Equal("Europe/Moscow", result.Value.TimeZoneId);
    }

    [Fact]
    public void UpdateLocation_AboveLimit_Fails()
    {
        var salon = CreateSalon();

        var result = salon.UpdateLocation(
            new string('a', Constants.MAX_SALON_ADDRESS_LENGTH + 1),
            "Moscow",
            "RU",
            "Europe/Moscow",
            55,
            37);

        AssertTooLong(result.Error, "salon.address.tooLong", "address");
        Assert.Equal("Tverskaya 1", salon.Address);
    }

    [Fact]
    public void UpdateLocation_PostalCodeAboveLimit_Fails()
    {
        var salon = CreateSalon();

        var result = salon.UpdateLocation(
            "Tverskaya 1",
            "Moscow",
            "RU",
            "Europe/Moscow",
            55,
            37,
            new string('1', Constants.MAX_SALON_POSTAL_CODE_LENGTH + 1));

        AssertTooLong(result.Error, "salon.postalCode.tooLong", "postalCode");
    }

    // ---- HairService: Name / Description ------------------------------------------------

    [Fact]
    public void HairServiceName_AtLimit_Succeeds()
    {
        var name = new string('a', Constants.MAX_HAIR_SERVICE_NAME_LENGTH);

        var result = HairService.Create(name, Guid.CreateVersion7(), 30);

        Assert.True(result.IsSuccess);
        Assert.Equal(name, result.Value.Name);
    }

    [Fact]
    public void HairServiceName_AboveLimit_Fails()
    {
        var result = HairService.Create(
            new string('a', Constants.MAX_HAIR_SERVICE_NAME_LENGTH + 1),
            Guid.CreateVersion7(),
            30);

        AssertTooLong(result.Error, "hairService.name.tooLong", "name");
    }

    [Fact]
    public void HairServiceDescription_AtLimitAndNull_Succeed()
    {
        var description = new string('a', Constants.MAX_TEXT_LENGTH);

        var withValue = HairService.Create(
            "Haircut", Guid.CreateVersion7(), 30, description);
        var withNull = HairService.Create("Haircut", Guid.CreateVersion7(), 30);

        Assert.True(withValue.IsSuccess);
        Assert.Equal(description, withValue.Value.Description);
        Assert.True(withNull.IsSuccess);
        Assert.Null(withNull.Value.Description);
    }

    [Fact]
    public void HairServiceDescription_AboveLimit_Fails()
    {
        var result = HairService.Create(
            "Haircut",
            Guid.CreateVersion7(),
            30,
            new string('a', Constants.MAX_TEXT_LENGTH + 1));

        AssertTooLong(result.Error, "hairService.description.tooLong", "description");
    }

    [Fact]
    public void HairServiceUpdate_WithTooLongName_KeepsOldValues()
    {
        var service = HairService.Create("Haircut", Guid.CreateVersion7(), 30, "Classic").Value;

        var result = service.Update(
            new string('a', Constants.MAX_HAIR_SERVICE_NAME_LENGTH + 1),
            "Classic",
            30,
            service.SpecializationId);

        AssertTooLong(result.Error, "hairService.name.tooLong", "name");
        Assert.Equal("Haircut", service.Name);
    }

    // ---- Specialization: Name / Description --------------------------------------------

    [Fact]
    public void SpecializationName_AtLimit_Succeeds()
    {
        var name = new string('a', Constants.MAX_SPECIALIZATION_NAME_LENGTH);

        var result = Specialization.Create(name, ServiceCategory.Haircut);

        Assert.True(result.IsSuccess);
        Assert.Equal(name, result.Value.Name);
    }

    [Fact]
    public void SpecializationName_AboveLimit_Fails()
    {
        var result = Specialization.Create(
            new string('a', Constants.MAX_SPECIALIZATION_NAME_LENGTH + 1),
            ServiceCategory.Haircut);

        AssertTooLong(result.Error, "specialization.name.tooLong", "name");
    }

    [Fact]
    public void SpecializationDescription_AtLimitAndNull_Succeed()
    {
        var description = new string('a', Constants.MAX_TEXT_LENGTH);

        var withValue = Specialization.Create("Haircut", ServiceCategory.Haircut, description);
        var withNull = Specialization.Create("Haircut", ServiceCategory.Haircut);

        Assert.True(withValue.IsSuccess);
        Assert.Equal(description, withValue.Value.Description);
        Assert.True(withNull.IsSuccess);
        Assert.Null(withNull.Value.Description);
    }

    [Fact]
    public void SpecializationDescription_AboveLimit_Fails()
    {
        var result = Specialization.Create(
            "Haircut",
            ServiceCategory.Haircut,
            new string('a', Constants.MAX_TEXT_LENGTH + 1));

        AssertTooLong(result.Error, "specialization.description.tooLong", "description");
    }

    [Fact]
    public void SpecializationRename_WithTooLongValues_Fails()
    {
        var specialization = Specialization.Create("Haircut", ServiceCategory.Haircut).Value;

        var longName = specialization.Rename(
            new string('a', Constants.MAX_SPECIALIZATION_NAME_LENGTH + 1),
            null);
        var longDescription = specialization.Rename(
            "Haircut",
            new string('a', Constants.MAX_TEXT_LENGTH + 1));

        AssertTooLong(longName.Error, "specialization.name.tooLong", "name");
        AssertTooLong(longDescription.Error, "specialization.description.tooLong", "description");
        Assert.Equal("Haircut", specialization.Name);
    }

    [Fact]
    public void SpecializationRename_AtLimit_Succeeds()
    {
        var specialization = Specialization.Create("Haircut", ServiceCategory.Haircut).Value;
        var description = new string('a', Constants.MAX_TEXT_LENGTH);

        var result = specialization.Rename(
            new string('a', Constants.MAX_SPECIALIZATION_NAME_LENGTH),
            description);

        Assert.True(result.IsSuccess);
        Assert.Equal(description, specialization.Description);
    }

    // ---- Review: Text ------------------------------------------------------------------

    [Fact]
    public void ReviewText_AtLimitAndNull_Succeed()
    {
        var text = new string('a', Constants.MAX_TEXT_LENGTH);

        var withValue = Review.Create(CreateBooking(), Guid.CreateVersion7(), 5, text);
        var withNull = Review.Create(CreateBooking(), Guid.CreateVersion7(), 5, null);

        Assert.True(withValue.IsSuccess);
        Assert.Equal(text, withValue.Value.Text);
        Assert.True(withNull.IsSuccess);
        Assert.Null(withNull.Value.Text);
    }

    [Fact]
    public void ReviewText_AboveLimit_Fails()
    {
        var result = Review.Create(
            CreateBooking(),
            Guid.CreateVersion7(),
            5,
            new string('a', Constants.MAX_TEXT_LENGTH + 1));

        AssertTooLong(result.Error, "review.text.tooLong", "text");
    }

    [Fact]
    public void ReviewUpdate_TextAboveLimit_Fails()
    {
        var review = Review.Create(CreateBooking(), Guid.CreateVersion7(), 5, "Great!").Value;

        var result = review.Update(5, new string('a', Constants.MAX_TEXT_LENGTH + 1));

        AssertTooLong(result.Error, "review.update.text.tooLong", "text");
        Assert.Equal("Great!", review.Text);
    }

    // ---- TimeOff: Reason (через BarberProfile.AddTimeOff) ------------------------------

    [Fact]
    public void TimeOffReason_AtLimitAndNull_Succeed()
    {
        var profile = CreateProfile();
        var reason = new string('a', Constants.MAX_SCHEDULE_REASON_LENGTH);

        var withValue = profile.AddTimeOff(Start, Start.AddDays(1), reason);
        var withNull = profile.AddTimeOff(Start.AddDays(2), Start.AddDays(3));

        Assert.True(withValue.IsSuccess);
        Assert.Equal(reason, profile.TimeOffs.First().Reason);
        Assert.True(withNull.IsSuccess);
        Assert.Null(profile.TimeOffs.Last().Reason);
    }

    [Fact]
    public void TimeOffReason_AboveLimit_Fails()
    {
        var profile = CreateProfile();

        var result = profile.AddTimeOff(
            Start,
            Start.AddDays(1),
            new string('a', Constants.MAX_SCHEDULE_REASON_LENGTH + 1));

        AssertTooLong(result.Error, "barberProfile.addTimeOff.reasonTooLong", "reason");
        Assert.Empty(profile.TimeOffs);
    }

    // ---- Booking: CustomerNote (BarberNote already covered by BookingTests) -------------

    [Fact]
    public void BookingCustomerNote_AtLimitAndNull_Succeed()
    {
        var note = new string('a', Constants.MAX_CUSTOMER_NOTE_LENGTH);

        var withValue = CreateBooking(note);
        var withNull = CreateBooking(null);

        Assert.Equal(note, withValue.CustomerNote);
        Assert.Null(withNull.CustomerNote);
    }

    [Fact]
    public void BookingCustomerNote_AboveLimit_Fails()
    {
        var result = Booking.Create(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Start,
            Start.AddMinutes(45),
            1500m,
            "key-1",
            new string('a', Constants.MAX_CUSTOMER_NOTE_LENGTH + 1));

        AssertTooLong(result.Error, "booking.customerNote.tooLong", "customerNote");
    }

    // ---- BarberProfile: Bio / LatePolicy -----------------------------------------------

    [Fact]
    public void BarberProfileBio_AtLimitAndNull_Succeed()
    {
        var bio = new string('a', Constants.MAX_TEXT_LENGTH);

        var withValue = CreateProfile(bio: bio);
        var withNull = CreateProfile(bio: null);

        Assert.Equal(bio, withValue.Bio);
        Assert.Null(withNull.Bio);
    }

    [Fact]
    public void BarberProfileBio_AboveLimit_Fails()
    {
        var result = CreateProfileResult(
            bio: new string('a', Constants.MAX_TEXT_LENGTH + 1));

        AssertTooLong(result.Error, "barberProfile.bio.tooLong", "bio");
    }

    [Fact]
    public void BarberProfileLatePolicy_AtLimitAndNull_Succeed()
    {
        var latePolicy = new string('a', Constants.MAX_LATE_POLICY_LENGTH);

        var withValue = CreateProfile(latePolicy: latePolicy);
        var withNull = CreateProfile(latePolicy: null);

        Assert.Equal(latePolicy, withValue.LatePolicy);
        Assert.Equal(string.Empty, withNull.LatePolicy);
    }

    [Fact]
    public void BarberProfileLatePolicy_AboveLimit_Fails()
    {
        var result = CreateProfileResult(
            latePolicy: new string('a', Constants.MAX_LATE_POLICY_LENGTH + 1));

        AssertTooLong(result.Error, "barberProfile.latePolicy.tooLong", "latePolicy");
    }

    [Fact]
    public void BarberProfileUpdate_WithTooLongBio_Fails()
    {
        var profile = CreateProfile();

        var result = profile.UpdateProfile(
            displayName: "Ivan the Barber",
            yearsOfExperience: 5,
            bio: new string('a', Constants.MAX_TEXT_LENGTH + 1),
            languages: [Language.Ru],
            certificatesAndTraining: [],
            achievements: [],
            paymentMethods: [PaymentMethod.Cash],
            communicationFormat: [],
            goodies: [],
            latePolicy: "Wait 10 minutes max",
            additionalServices: []);

        AssertTooLong(result.Error, "barberProfile.bio.tooLong", "bio");
        Assert.Equal("Bio", profile.Bio);
    }

    // ---- helpers ------------------------------------------------------------------------

    /// <summary>
    /// Ошибка именно валидации: API-слой уже отображает <see cref="ErrorType.VALIDATION"/>
    /// в <c>400</c> с <c>errorCodes</c>, поэтому такой провал не может стать <c>500</c>.
    /// </summary>
    private static void AssertTooLong(Failure failure, string code, string field)
    {
        var error = Assert.Single(failure.Errors);

        Assert.Equal(code, error.Code);
        Assert.Equal(field, error.InvalidField);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
    }

    private static User CreateUser()
        => User.Create(
            "barber@example.com",
            "hash",
            "Ivan",
            "Petrov",
            telegramUsername: "ivan_barber").Value;

    private static Salon CreateSalon()
        => Salon.Create("Barbershop", "Tverskaya 1", "Moscow", "RU", "Europe/Moscow", 55, 37).Value;

    private static Booking CreateBooking(string? customerNote = null)
        => Booking.Create(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            Start,
            Start.AddMinutes(45),
            1500m,
            "key-1",
            customerNote).Value;

    private static BarberProfile CreateProfile(
        string? bio = "Bio",
        string? latePolicy = "Wait 10 minutes max")
        => CreateProfileResult(bio, latePolicy).Value;

    private static Result<BarberProfile, Failure> CreateProfileResult(
        string? bio = "Bio",
        string? latePolicy = "Wait 10 minutes max")
        => BarberProfile.Create(
            userId: Guid.CreateVersion7(),
            displayName: "Ivan the Barber",
            yearsOfExperience: 5,
            bio: bio,
            languages: [Language.Ru],
            certificatesAndTraining: [],
            achievements: [],
            paymentMethods: [PaymentMethod.Cash],
            communicationFormat: [],
            goodies: [],
            latePolicy: latePolicy,
            telegramUsername: "ivan_barber");
}
