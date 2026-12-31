using System.Globalization;
using BarberSearch.Contracts.BarberProfiles.CreateBarberProfile;
using BarberSearch.Contracts.BarberProfiles.UpdateBarberProfile;
using BarberSearch.Domain;
using BarberSearch.Domain.BarberProfiles;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.PortfolioPhotos;
using CSharpFunctionalExtensions;
using Shared;
using Xunit;

namespace BarberSearch.Domain.UnitTests;

public class BarberProfileTests
{
    private static BarberProfileCreateRequest CreateData(
        string displayName = "Ivan the Barber",
        int yearsOfExperience = 5,
        Grade grade = Grade.None,
        List<string>? additionalServices = null,
        int bufferMinutes = 0,
        string? telegramUsername = "barber_tg")
        => new(
            displayName,
            yearsOfExperience,
            "Bio",
            [Language.Ru, Language.En],
            ["Cert"],
            ["Achievement"],
            [PaymentMethod.Cash],
            ["Chatty"],
            ["Coffee"],
            "Wait 10 minutes max",
            grade,
            additionalServices,
            bufferMinutes,
            TelegramUsername: telegramUsername);

    private static BarberProfileUpdateRequest UpdateData(
        string displayName = "Ivan the Barber",
        string? bio = "Bio",
        List<string>? additionalServices = null,
        int? bufferMinutes = null)
        => new(
            displayName,
            5,
            bio,
            [Language.Ru],
            ["Cert"],
            ["Achievement"],
            [PaymentMethod.Cash],
            ["Chatty"],
            ["Coffee"],
            "Wait 10 minutes max",
            additionalServices ?? [],
            bufferMinutes);

    /// <summary>
    /// Домен принимает значения явными параметрами (на слой Contracts он не ссылается),
    /// поэтому разбор контракта живёт здесь — одной точкой на весь файл.
    /// </summary>
    private static Result<BarberProfile, Failure> CreateProfile(BarberProfileCreateRequest request)
        => BarberProfile.Create(
            userId: Guid.CreateVersion7(),
            displayName: request.DisplayName,
            yearsOfExperience: request.YearsOfExperience,
            bio: request.Bio,
            languages: request.Languages,
            certificatesAndTraining: request.CertificatesAndTraining,
            achievements: request.Achievements,
            paymentMethods: request.PaymentMethods,
            communicationFormat: request.CommunicationFormat,
            goodies: request.Goodies,
            latePolicy: request.LatePolicy,
            grade: request.Grade,
            additionalServices: request.AdditionalServices,
            bufferMinutes: request.BufferMinutes,
            phoneNumber: request.PhoneNumber,
            telegramUsername: request.TelegramUsername,
            maxUsername: request.MaxUsername);

    private static UnitResult<Failure> UpdateProfile(
        BarberProfile profile,
        BarberProfileUpdateRequest request)
        => profile.UpdateProfile(
            displayName: request.DisplayName,
            yearsOfExperience: request.YearsOfExperience,
            bio: request.Bio,
            languages: request.Languages,
            certificatesAndTraining: request.CertificatesAndTraining,
            achievements: request.Achievements,
            paymentMethods: request.PaymentMethods,
            communicationFormat: request.CommunicationFormat,
            goodies: request.Goodies,
            latePolicy: request.LatePolicy,
            additionalServices: request.AdditionalServices,
            bufferMinutes: request.BufferMinutes,
            phoneNumber: request.PhoneNumber);

    private static BarberProfile CreateProfile()
        => CreateProfile(CreateData()).Value;

    [Fact]
    public void Create_StartsWithoutRating()
    {
        // null = отзывов ещё нет; 0m в этом поле больше не пишется.
        var profile = CreateProfile();

        Assert.Null(profile.Rating);
        Assert.Equal(0, profile.ReviewsCount);
        Assert.True(profile.IsActive);
        Assert.False(profile.IsVerified);
        Assert.Equal(Grade.None, profile.Grade);
    }

    [Fact]
    public void Create_WithoutBuffer_StartsWithZeroBuffer()
    {
        Assert.Equal(0, CreateProfile().BufferMinutes);
    }

    [Fact]
    public void Create_WithWorkPhone_StoresCanonicalValue()
    {
        var profile = CreateProfile(CreateData() with { PhoneNumber = "8 (999) 123-45-67" }).Value;

        Assert.Equal("+79991234567", profile.PhoneNumber?.Value);
    }

    [Fact]
    public void Create_WithoutWorkPhone_LeavesPhoneNullForLegacyProfile()
    {
        var profile = CreateProfile(CreateData()).Value;

        Assert.Null(profile.PhoneNumber);
    }

    [Fact]
    public void Create_WithInvalidWorkPhone_FailsWithPhoneNumberField()
    {
        var result = CreateProfile(CreateData() with { PhoneNumber = "4951234567" });

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("barberProfile.phoneNumber", error.Code);
        Assert.Equal("phoneNumber", error.InvalidField);
    }

    [Fact]
    public void UpdateProfile_WithWorkPhone_ReplacesStoredValue()
    {
        var profile = CreateProfile(CreateData() with { PhoneNumber = "9991234567" }).Value;

        var result = UpdateProfile(
            profile,
            UpdateData() with { PhoneNumber = "8 (999) 765-43-21" });

        Assert.True(result.IsSuccess);
        Assert.Equal("+79997654321", profile.PhoneNumber?.Value);
    }

    [Fact]
    public void UpdateProfile_WithoutWorkPhone_KeepsStoredValue()
    {
        var profile = CreateProfile(CreateData() with { PhoneNumber = "9991234567" }).Value;

        var result = UpdateProfile(profile, UpdateData());

        Assert.True(result.IsSuccess);
        Assert.Equal("+79991234567", profile.PhoneNumber?.Value);
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("4951234567")]
    public void UpdateProfile_WithEmptyOrInvalidWorkPhone_FailsWithPhoneNumberField(
        string phoneNumber)
    {
        var profile = CreateProfile(CreateData() with { PhoneNumber = "9991234567" }).Value;

        var result = UpdateProfile(
            profile,
            UpdateData() with { PhoneNumber = phoneNumber });

        Assert.True(result.IsFailure);
        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("barberProfile.phoneNumber", error.Code);
        Assert.Equal("phoneNumber", error.InvalidField);
        Assert.Equal("+79991234567", profile.PhoneNumber?.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(60)]
    public void Create_WithBufferAtBounds_StoresIt(int bufferMinutes)
    {
        var profile = CreateProfile(CreateData(bufferMinutes: bufferMinutes)).Value;

        Assert.Equal(bufferMinutes, profile.BufferMinutes);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(61)]
    public void Create_WithBufferOutOfRange_Fails(int bufferMinutes)
    {
        var result = CreateProfile(CreateData(bufferMinutes: bufferMinutes));

        Assert.True(result.IsFailure);

        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("barberProfile.bufferMinutes.range", error.Code);
        Assert.Equal("bufferMinutes", error.InvalidField);
    }

    [Fact]
    public void UpdateProfile_WithNullBuffer_KeepsPreviousValue()
    {
        var profile = CreateProfile(CreateData(bufferMinutes: 15)).Value;

        var result = UpdateProfile(profile, UpdateData());

        Assert.True(result.IsSuccess);
        Assert.Equal(15, profile.BufferMinutes);
    }

    [Fact]
    public void UpdateProfile_WithBuffer_ChangesIt()
    {
        var profile = CreateProfile(CreateData(bufferMinutes: 15)).Value;

        var result = UpdateProfile(profile, UpdateData(bufferMinutes: 0));

        Assert.True(result.IsSuccess);
        Assert.Equal(0, profile.BufferMinutes);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(61)]
    public void UpdateProfile_WithBufferOutOfRange_FailsAndKeepsValue(int bufferMinutes)
    {
        var profile = CreateProfile(CreateData(bufferMinutes: 15)).Value;

        var result = UpdateProfile(profile, UpdateData(bufferMinutes: bufferMinutes));

        Assert.True(result.IsFailure);
        Assert.Equal("barberProfile.bufferMinutes.range", result.Error.Errors[0].Code);
        Assert.Equal(15, profile.BufferMinutes);
    }

    [Fact]
    public void Create_WithGrade_StoresIt()
    {
        var profile = CreateProfile(CreateData(grade: Grade.SeniorBarber)).Value;

        Assert.Equal(Grade.SeniorBarber, profile.Grade);
    }

    [Fact]
    public void Create_WithUnknownGrade_Fails()
    {
        var result = CreateProfile(CreateData(grade: (Grade)1234));

        Assert.True(result.IsFailure);
        Assert.Equal("barberProfile.grade.unknown", result.Error.Errors[0].Code);
    }

    [Fact]
    public void Create_WithEmptyDisplayName_Fails()
    {
        var result = CreateProfile(CreateData(displayName: "   "));

        Assert.True(result.IsFailure);
        Assert.Equal("barberProfile.displayName", result.Error.Errors[0].Code);
    }

    [Fact]
    public void Create_WithYearsOutOfRange_CollectsErrorsFromEveryField()
    {
        var result = CreateProfile(CreateData(displayName: "", yearsOfExperience: 0));

        Assert.True(result.IsFailure);
        Assert.Equal(2, result.Error.Errors.Count);
    }

    [Fact]
    public void Create_UsesDefaultLanguage_WhenNoneProvided()
    {
        var data = CreateData() with { Languages = null! };

        var profile = CreateProfile(data).Value;

        Assert.Single(profile.Languages);
        Assert.Equal(Language.Ru, profile.Languages.First());
    }

    [Fact]
    public void Create_WithUnknownLanguage_Fails()
    {
        var result = CreateProfile(CreateData() with { Languages = [(Language)999] });

        Assert.True(result.IsFailure);

        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("barberProfile.languages.unknown", error.Code);
        Assert.Equal("languages", error.InvalidField);
        Assert.Contains("999", error.Message);
    }

    [Fact]
    public void Create_WithUnknownPaymentMethod_Fails()
    {
        var result = CreateProfile(CreateData() with { PaymentMethods = [(PaymentMethod)999] });

        Assert.True(result.IsFailure);

        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("barberProfile.paymentMethods.unknown", error.Code);
        Assert.Equal("paymentMethods", error.InvalidField);
        Assert.Contains("999", error.Message);
    }

    [Fact]
    public void Create_WithUnknownLanguageAndBadDisplayName_CollectsBothErrors()
    {
        var data = CreateData(displayName: "") with { Languages = [(Language)999] };

        var result = CreateProfile(data);

        Assert.True(result.IsFailure);
        Assert.Equal(2, result.Error.Errors.Count);
        Assert.Contains(result.Error.Errors, error => error.Code == "barberProfile.displayName");
        Assert.Contains(result.Error.Errors, error => error.Code == "barberProfile.languages.unknown");
    }

    [Fact]
    public void Create_WithValidLanguageAndPaymentMethodCollections_Succeeds()
    {
        var result = CreateProfile(CreateData());

        Assert.True(result.IsSuccess);
        Assert.Equal([Language.Ru, Language.En], result.Value.Languages);
        Assert.Equal([PaymentMethod.Cash], result.Value.PaymentMethods);
    }

    [Fact]
    public void Create_WithEmptyLanguageAndPaymentMethodCollections_Succeeds()
    {
        var data = CreateData() with { Languages = [], PaymentMethods = [] };

        var result = CreateProfile(data);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value.Languages);
        Assert.Empty(result.Value.PaymentMethods);
    }

    [Fact]
    public void UpdateProfile_WithUnknownLanguage_FailsAndLeavesAggregateUnchanged()
    {
        var profile = CreateProfile();

        var result = UpdateProfile(
            profile,
            UpdateData(displayName: "Changed") with { Languages = [(Language)999] });

        Assert.True(result.IsFailure);

        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("barberProfile.languages.unknown", error.Code);
        Assert.Equal("languages", error.InvalidField);
        Assert.Contains("999", error.Message);

        // Неизвестное значение не попадает в агрегат, а провал не меняет остальные поля:
        // валидация стоит до первой мутации.
        Assert.Equal("Ivan the Barber", profile.DisplayName.Value);
        Assert.Equal([Language.Ru, Language.En], profile.Languages);
    }

    [Fact]
    public void UpdateProfile_WithUnknownPaymentMethod_FailsAndLeavesAggregateUnchanged()
    {
        var profile = CreateProfile();

        var result = UpdateProfile(
            profile,
            UpdateData() with { PaymentMethods = [(PaymentMethod)999] });

        Assert.True(result.IsFailure);

        var error = Assert.Single(result.Error.Errors);
        Assert.Equal("barberProfile.paymentMethods.unknown", error.Code);
        Assert.Equal("paymentMethods", error.InvalidField);
        Assert.Contains("999", error.Message);
        Assert.Equal([PaymentMethod.Cash], profile.PaymentMethods);
    }

    [Fact]
    public void UpdateProfile_WithEmptyLanguageAndPaymentMethodCollections_ClearsCollections()
    {
        var profile = CreateProfile();

        var result = UpdateProfile(
            profile,
            UpdateData() with { Languages = [], PaymentMethods = [] });

        Assert.True(result.IsSuccess);
        Assert.Empty(profile.Languages);
        Assert.Empty(profile.PaymentMethods);
    }

    [Fact]
    public void UpdateProfile_ReplacesCollectionsInsteadOfAppending()
    {
        var profile = CreateProfile();

        var first = UpdateProfile(profile, UpdateData());
        var second = UpdateProfile(profile, UpdateData());

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Single(profile.Languages);
        Assert.Single(profile.CertificatesAndTraining);
        Assert.Single(profile.Achievements);
        Assert.Single(profile.PaymentMethods);
        Assert.Single(profile.CommunicationFormat);
        Assert.Single(profile.Goodies);
    }

    [Fact]
    public void Create_NormalizesAdditionalServices()
    {
        var profile = CreateProfile(CreateData(
            additionalServices:
                ["  Бритьё головы ", "", "бритьё головы", "Уход за бородой"])).Value;

        Assert.Equal(
            ["Бритьё головы", "Уход за бородой"],
            profile.AdditionalServices);
    }

    [Fact]
    public void Create_WithoutAdditionalServices_StartsWithEmptyList()
    {
        Assert.Empty(CreateProfile().AdditionalServices);
    }

    [Fact]
    public void UpdateProfile_ReplacesAdditionalServicesInsteadOfAppending()
    {
        var profile = CreateProfile(CreateData(additionalServices: ["Бритьё головы"])).Value;

        var result = UpdateProfile(
            profile,
            UpdateData(additionalServices: ["Камуфляж седины"]));

        Assert.True(result.IsSuccess);
        Assert.Equal(["Камуфляж седины"], profile.AdditionalServices);
    }

    [Fact]
    public void UpdateProfile_WithEmptyAdditionalServices_ClearsTheList()
    {
        var profile = CreateProfile(CreateData(additionalServices: ["Бритьё головы"])).Value;

        var result = UpdateProfile(profile, UpdateData(additionalServices: []));

        Assert.True(result.IsSuccess);
        Assert.Empty(profile.AdditionalServices);
    }

    [Fact]
    public void UpdateProfile_CanClearBio()
    {
        var profile = CreateProfile();

        var result = UpdateProfile(profile, UpdateData(bio: null));

        Assert.True(result.IsSuccess);
        Assert.Null(profile.Bio);
    }

    [Fact]
    public void UpdateProfile_DoesNotChangeGrade()
    {
        var profile = CreateProfile();
        profile.ChangeGrade(Grade.SeniorBarber);

        UpdateProfile(profile, UpdateData());

        Assert.Equal(Grade.SeniorBarber, profile.Grade);
    }

    [Fact]
    public void ChangeGrade_WithKnownValue_Succeeds()
    {
        var profile = CreateProfile();

        var result = profile.ChangeGrade(Grade.ArtDirector);

        Assert.True(result.IsSuccess);
        Assert.Equal(Grade.ArtDirector, profile.Grade);
    }

    [Fact]
    public void ChangeGrade_WithUnknownValue_Fails()
    {
        var profile = CreateProfile();

        var result = profile.ChangeGrade((Grade)1234);

        Assert.True(result.IsFailure);
        Assert.Equal("barberProfile.changeGrade", result.Error.Errors[0].Code);
        Assert.Equal(Grade.None, profile.Grade);
    }

    [Fact]
    public void UpdateRating_WithReviews_StoresRoundedValue()
    {
        var profile = CreateProfile();

        var result = profile.UpdateRating(4.567m, 10);

        Assert.True(result.IsSuccess);
        Assert.Equal(4.57m, profile.Rating);
        Assert.Equal(10, profile.ReviewsCount);
    }

    [Fact]
    public void UpdateRating_WithZeroReviews_ClearsRating()
    {
        var profile = CreateProfile();
        profile.UpdateRating(5m, 3);

        var result = profile.UpdateRating(null, 0);

        Assert.True(result.IsSuccess);
        Assert.Null(profile.Rating);
        Assert.Equal(0, profile.ReviewsCount);
    }

    [Fact]
    public void UpdateRating_WithZeroReviewsAndValue_DropsTheValue()
    {
        var profile = CreateProfile();

        var result = profile.UpdateRating(5m, 0);

        Assert.True(result.IsSuccess);
        Assert.Null(profile.Rating);
    }

    [Fact]
    public void UpdateRating_WithoutRatingButWithReviews_Fails()
    {
        var profile = CreateProfile();

        var result = profile.UpdateRating(null, 5);

        Assert.True(result.IsFailure);
        Assert.Equal("barberProfile.updateRating.rating", result.Error.Errors[0].Code);
    }

    [Fact]
    public void UpdateRating_AboveFive_Fails()
    {
        var profile = CreateProfile();

        var result = profile.UpdateRating(5.01m, 3);

        Assert.True(result.IsFailure);
        Assert.Equal(5m, BarberSearch.Domain.Constants.MAX_RATING);
    }

    [Fact]
    public void UpdateRating_BelowOne_Fails()
    {
        var profile = CreateProfile();

        var result = profile.UpdateRating(0.5m, 3);

        Assert.True(result.IsFailure);
    }

    [Fact]
    public void UpdateRating_WithNegativeReviewsCount_Fails()
    {
        var profile = CreateProfile();

        var result = profile.UpdateRating(4m, -1);

        Assert.True(result.IsFailure);
        Assert.Equal("barberProfile.updateRating.reviewsCount", result.Error.Errors[0].Code);
    }

    [Fact]
    public void Verify_InactiveProfile_Fails()
    {
        var profile = CreateProfile();
        profile.Deactivate();

        var result = profile.Verify();

        Assert.True(result.IsFailure);
        Assert.Equal("barberProfile.verify.inactive", result.Error.Errors[0].Code);
        Assert.False(profile.IsVerified);
    }

    [Fact]
    public void Verify_ActiveProfile_Succeeds()
    {
        var profile = CreateProfile();

        var result = profile.Verify();

        Assert.True(result.IsSuccess);
        Assert.True(profile.IsVerified);
    }

    [Fact]
    public void AddPhoto_AssignsOwnProfileId()
    {
        var profile = CreateProfile();

        var result = profile.AddPhoto("https://cdn/1.jpg", "https://cdn/1-thumb.jpg", "Fade");

        Assert.True(result.IsSuccess);
        Assert.Single(profile.PortfolioPhotos);

        var photo = profile.PortfolioPhotos.First();

        Assert.Equal(profile.Id, photo.BarberProfileId);
        Assert.True(photo.IsPublished);
    }

    [Fact]
    public void AddPhoto_WithEmptyUrl_Fails()
    {
        var profile = CreateProfile();

        var result = profile.AddPhoto("  ");

        Assert.True(result.IsFailure);
        Assert.Equal("barberProfile.addPhoto.url", result.Error.Errors[0].Code);
    }

    [Fact]
    public void AddPhoto_AcceptsHttpAndHttpsUrls()
    {
        var profile = CreateProfile();

        var https = profile.AddPhoto("https://cdn.example.com/1.jpg");
        var http = profile.AddPhoto("http://cdn.example.com/2.jpg");
        var uppercaseScheme = profile.AddPhoto("HTTPS://cdn.example.com/3.jpg");

        Assert.True(https.IsSuccess);
        Assert.True(http.IsSuccess);
        Assert.True(uppercaseScheme.IsSuccess);
        Assert.Equal(3, profile.PortfolioPhotos.Count);
    }

    [Fact]
    public void AddPhoto_RejectsNonHttpSchemes()
    {
        var profile = CreateProfile();

        foreach (var url in new[]
                 {
                     "javascript:alert(1)",
                     "data:text/html,<script>alert(1)</script>",
                     "ftp://cdn.example.com/1.jpg"
                 })
        {
            var result = profile.AddPhoto(url);

            Assert.True(result.IsFailure);

            var error = Assert.Single(result.Error.Errors);

            Assert.Equal("barberProfile.addPhoto.url", error.Code);
            Assert.Equal("url", error.InvalidField);
        }

        Assert.Empty(profile.PortfolioPhotos);
    }

    [Fact]
    public void AddPhoto_RejectsRelativeUrl()
    {
        var profile = CreateProfile();

        var result = profile.AddPhoto("/photos/1.jpg");

        Assert.True(result.IsFailure);
        Assert.Equal("barberProfile.addPhoto.url", result.Error.Errors[0].Code);
        Assert.Empty(profile.PortfolioPhotos);
    }

    [Fact]
    public void AddPhoto_RejectsUserInfoInUrl()
    {
        var profile = CreateProfile();

        var result = profile.AddPhoto("https://user:pass@cdn.example.com/1.jpg");

        Assert.True(result.IsFailure);
        Assert.Equal("barberProfile.addPhoto.url", result.Error.Errors[0].Code);
        Assert.Empty(profile.PortfolioPhotos);
    }

    [Fact]
    public void AddPhoto_AcceptsUrlAtLimitAndRejectsLongerOne()
    {
        var profile = CreateProfile();
        const int prefixLength = 24; // "https://cdn.example.com/"
        var atLimit = "https://cdn.example.com/" +
                      new string('a', Constants.MAX_URL_LENGTH - prefixLength);

        var accepted = profile.AddPhoto(atLimit);
        var rejected = profile.AddPhoto(atLimit + "a");

        Assert.True(accepted.IsSuccess);
        Assert.True(rejected.IsFailure);

        var error = Assert.Single(rejected.Error.Errors);

        Assert.Equal("barberProfile.addPhoto.url", error.Code);
        Assert.Contains(
            Constants.MAX_URL_LENGTH.ToString(CultureInfo.InvariantCulture),
            error.Message);
    }

    [Fact]
    public void AddPhoto_TrimsUrlAndThumbnailAndNormalizesBlankOptionalValues()
    {
        var profile = CreateProfile();

        var result = profile.AddPhoto(
            "  https://cdn.example.com/1.jpg  ",
            "   ",
            "Fade");

        Assert.True(result.IsSuccess);

        var photo = profile.PortfolioPhotos.Single();

        Assert.Equal("https://cdn.example.com/1.jpg", photo.Url);
        Assert.Null(photo.ThumbnailUrl);
    }

    [Fact]
    public void AddPhoto_CollectsUrlThumbnailAndDescriptionErrors()
    {
        var profile = CreateProfile();

        var result = profile.AddPhoto(
            " ",
            "javascript:alert(1)",
            new string('x', Constants.MAX_TEXT_LENGTH + 1));

        Assert.True(result.IsFailure);
        Assert.Equal(3, result.Error.Errors.Count);
        Assert.Contains(result.Error.Errors, error => error.Code == "barberProfile.addPhoto.url");
        Assert.Contains(
            result.Error.Errors,
            error => error.Code == "barberProfile.addPhoto.thumbnailUrl");
        Assert.Contains(
            result.Error.Errors,
            error => error.Code == "barberProfile.addPhoto.description");
        Assert.Empty(profile.PortfolioPhotos);
    }

    [Fact]
    public void AddPhoto_AcceptsDescriptionAtLimitAndRejectsLongerOne()
    {
        var profile = CreateProfile();

        var accepted = profile.AddPhoto(
            "https://cdn.example.com/1.jpg",
            null,
            new string('x', Constants.MAX_TEXT_LENGTH));
        var rejected = profile.AddPhoto(
            "https://cdn.example.com/2.jpg",
            null,
            new string('x', Constants.MAX_TEXT_LENGTH + 1));

        Assert.True(accepted.IsSuccess);
        Assert.True(rejected.IsFailure);

        var error = Assert.Single(rejected.Error.Errors);

        Assert.Equal("barberProfile.addPhoto.description", error.Code);
        Assert.Equal("description", error.InvalidField);
        Assert.Single(profile.PortfolioPhotos);
    }

    [Fact]
    public void UpdateDescription_AtLimitSucceedsAndLongerOneKeepsOldValue()
    {
        var profile = CreateProfile();
        profile.AddPhoto("https://cdn.example.com/1.jpg", null, "Vintage fade");
        var photo = profile.PortfolioPhotos.Single();

        var rejected = photo.UpdateDescription(
            new string('x', Constants.MAX_TEXT_LENGTH + 1));

        Assert.True(rejected.IsFailure);

        var error = Assert.Single(rejected.Error.Errors);

        Assert.Equal("portfolioPhoto.updateDescription.description", error.Code);
        Assert.Equal("description", error.InvalidField);
        Assert.Equal("Vintage fade", photo.Description);

        var accepted = photo.UpdateDescription(new string('x', Constants.MAX_TEXT_LENGTH));

        Assert.True(accepted.IsSuccess);
        Assert.Equal(Constants.MAX_TEXT_LENGTH, photo.Description!.Length);
    }

    [Fact]
    public void AddPhoto_AboveLimit_Fails()
    {
        var profile = CreateProfile();

        for (var i = 0; i < Constants.MAX_PHOTOS_COUNT; i++)
        {
            Assert.True(profile.AddPhoto($"https://cdn/{i}.jpg").IsSuccess);
        }

        var result = profile.AddPhoto("https://cdn/extra.jpg");

        Assert.True(result.IsFailure);
        Assert.Equal("barberProfile.addPhoto.limit", result.Error.Errors[0].Code);
    }

    [Fact]
    public void RemovePhoto_WhenPresent_Succeeds()
    {
        var profile = CreateProfile();
        profile.AddPhoto("https://cdn/1.jpg");
        var photoId = profile.PortfolioPhotos.First().Id;

        var result = profile.RemovePhoto(photoId);

        Assert.True(result.IsSuccess);
        Assert.Empty(profile.PortfolioPhotos);
    }

    [Fact]
    public void RemovePhoto_WhenMissing_ReturnsNotFound()
    {
        var profile = CreateProfile();

        var result = profile.RemovePhoto(Guid.CreateVersion7());

        Assert.True(result.IsFailure);
        Assert.Equal("barberProfile.removePhoto.notFound", result.Error.Errors[0].Code);
    }

    [Fact]
    public void ReorderPhoto_ChangesSortOrder()
    {
        var profile = CreateProfile();
        profile.AddPhoto("https://cdn/1.jpg");
        var photoId = profile.PortfolioPhotos.First().Id;

        var result = profile.ReorderPhoto(photoId, 7);

        Assert.True(result.IsSuccess);
        Assert.Equal(7, profile.PortfolioPhotos.First().SortOrder);
    }

    [Fact]
    public void ReorderPhoto_WhenMissing_ReturnsNotFound()
    {
        var profile = CreateProfile();

        var result = profile.ReorderPhoto(Guid.CreateVersion7(), 1);

        Assert.True(result.IsFailure);
        Assert.Equal("barberProfile.reorderPhoto.notFound", result.Error.Errors[0].Code);
    }

    [Fact]
    public void AddSalon_DeduplicatesBySalonId()
    {
        var profile = CreateProfile();
        var salonId = Guid.CreateVersion7();

        var first = profile.AddSalon(salonId);
        var second = profile.AddSalon(salonId);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsFailure);
        Assert.Equal("barberProfile.addSalon.duplicate", second.Error.Errors[0].Code);
        Assert.Single(profile.Salons);
    }

    [Fact]
    public void AddSalon_WithDifferentRecordIdsButSameSalon_IsStillDuplicate()
    {
        // Два Guid-идентификатора записи, но один и тот же салон.
        var profile = CreateProfile();
        var salonId = Guid.CreateVersion7();

        profile.AddSalon(salonId);
        var second = profile.AddSalon(salonId);

        Assert.True(second.IsFailure);
        Assert.Single(profile.Salons);
    }

    [Fact]
    public void AddSalon_AssignsOwnProfileId()
    {
        var profile = CreateProfile();

        profile.AddSalon(Guid.CreateVersion7());

        Assert.Equal(profile.Id, profile.Salons.First().BarberProfileId);
    }

    [Fact]
    public void AddSalon_AsPrimary_ClearsPrimaryFromOthers()
    {
        var profile = CreateProfile();
        var firstSalon = Guid.CreateVersion7();
        var secondSalon = Guid.CreateVersion7();

        profile.AddSalon(firstSalon, isPrimary: true);
        profile.AddSalon(secondSalon, isPrimary: true);

        Assert.Single(profile.Salons, s => s.IsPrimary);
        Assert.Equal(secondSalon, profile.Salons.Single(s => s.IsPrimary).SalonId);
    }

    [Fact]
    public void SetPrimarySalon_KeepsExactlyOnePrimary()
    {
        var profile = CreateProfile();
        var firstSalon = Guid.CreateVersion7();
        profile.AddSalon(firstSalon);
        profile.AddSalon(Guid.CreateVersion7());

        var result = profile.SetPrimarySalon(firstSalon);

        Assert.True(result.IsSuccess);
        Assert.Single(profile.Salons, s => s.IsPrimary);
        Assert.Equal(firstSalon, profile.Salons.Single(s => s.IsPrimary).SalonId);
    }

    [Fact]
    public void SetPrimarySalon_WhenMissing_ReturnsNotFound()
    {
        var profile = CreateProfile();

        var result = profile.SetPrimarySalon(Guid.CreateVersion7());

        Assert.True(result.IsFailure);
        Assert.Equal("barberProfile.setPrimarySalon.notFound", result.Error.Errors[0].Code);
    }

    [Fact]
    public void RemoveSalon_DeduplicatesBySalonId()
    {
        var profile = CreateProfile();
        var salonId = Guid.CreateVersion7();
        profile.AddSalon(salonId);

        var result = profile.RemoveSalon(salonId);

        Assert.True(result.IsSuccess);
        Assert.Empty(profile.Salons);
    }

    [Fact]
    public void FindSalon_ReturnsSalonForScheduleWork()
    {
        var profile = CreateProfile();
        var salonId = Guid.CreateVersion7();
        profile.AddSalon(salonId);

        var found = profile.FindSalon(salonId);

        Assert.True(found.IsSuccess);
        Assert.Equal(profile.Id, found.Value.BarberProfileId);
    }

    [Fact]
    public void FindSalon_WhenMissing_ReturnsNotFound()
    {
        var profile = CreateProfile();

        var found = profile.FindSalon(Guid.CreateVersion7());

        Assert.True(found.IsFailure);
        Assert.Equal("barberProfile.findSalon.notFound", found.Error.Errors[0].Code);
    }

    [Fact]
    public void AddService_DeduplicatesByHairServiceId()
    {
        var profile = CreateProfile();
        var hairServiceId = Guid.CreateVersion7();

        var first = profile.AddService(hairServiceId, 1500m, 45);
        var second = profile.AddService(hairServiceId, 2000m, 60);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsFailure);
        Assert.Equal("barberProfile.addService.duplicate", second.Error.Errors[0].Code);
        Assert.Single(profile.Services);
        Assert.Equal(profile.Id, profile.Services.First().BarberProfileId);
    }

    [Fact]
    public void AddService_WithInvalidPriceAndDuration_CollectsErrors()
    {
        var profile = CreateProfile();

        var result = profile.AddService(Guid.CreateVersion7(), -1m, 0);

        Assert.True(result.IsFailure);
        Assert.Equal(2, result.Error.Errors.Count);
        Assert.Empty(profile.Services);
    }

    [Fact]
    public void AddService_WithValidData_Succeeds()
    {
        var profile = CreateProfile();

        var result = profile.AddService(Guid.CreateVersion7(), 1500m, 45);

        Assert.True(result.IsSuccess);
        Assert.Equal(1500m, profile.Services.First().Price);
        Assert.True(profile.Services.First().IsActive);
    }

    [Fact]
    public void AddService_WhenInactiveRowExists_ReactivatesItAndOverwritesPriceAndDuration()
    {
        // §3.5: повторное добавление той же услуги — это возврат в прайс, а не новая строка:
        // unique-индекс (barber_profile_id, hair_service_id) вторую строку не пустит.
        var profile = CreateProfile();
        var hairServiceId = Guid.CreateVersion7();
        profile.AddService(hairServiceId, 1500m, 45);
        profile.DeactivateService(hairServiceId);

        var result = profile.AddService(hairServiceId, 2000m, 60);

        Assert.True(result.IsSuccess);
        var service = Assert.Single(profile.Services);
        Assert.Equal(hairServiceId, service.HairServiceId);
        Assert.True(service.IsActive);
        Assert.Equal(2000m, service.Price);
        Assert.Equal(60, service.DurationMinutes);
    }

    [Fact]
    public void AddService_WhenInactiveRowExistsAndPriceIsNegative_KeepsRowInactive()
    {
        var profile = CreateProfile();
        var hairServiceId = Guid.CreateVersion7();
        profile.AddService(hairServiceId, 1500m, 45);
        profile.DeactivateService(hairServiceId);

        var result = profile.AddService(hairServiceId, -1m, 60);

        Assert.True(result.IsFailure);
        Assert.Equal("barberService.updatePrice", result.Error.Errors[0].Code);

        // Флаг не тронут: валидация идёт до Activate(), агрегат не противоречит ответу.
        var service = Assert.Single(profile.Services);
        Assert.False(service.IsActive);
        Assert.Equal(1500m, service.Price);
        Assert.Equal(45, service.DurationMinutes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1441)]
    public void AddService_WhenInactiveRowExistsAndDurationIsInvalid_KeepsRowInactive(
        int durationMinutes)
    {
        var profile = CreateProfile();
        var hairServiceId = Guid.CreateVersion7();
        profile.AddService(hairServiceId, 1500m, 45);
        profile.DeactivateService(hairServiceId);

        var result = profile.AddService(hairServiceId, 2000m, durationMinutes);

        Assert.True(result.IsFailure);
        Assert.Equal("barberService.updateDuration", result.Error.Errors[0].Code);
        Assert.False(Assert.Single(profile.Services).IsActive);
    }

    [Fact]
    public void UpdateService_ChangesPriceAndDurationOfActiveRow()
    {
        var profile = CreateProfile();
        var hairServiceId = Guid.CreateVersion7();
        profile.AddService(hairServiceId, 1500m, 45);

        var result = profile.UpdateService(hairServiceId, 2000m, 60);

        Assert.True(result.IsSuccess);
        var service = Assert.Single(profile.Services);
        Assert.True(service.IsActive);
        Assert.Equal(2000m, service.Price);
        Assert.Equal(60, service.DurationMinutes);
    }

    [Fact]
    public void UpdateService_ChangesPriceAndDurationOfInactiveRow()
    {
        var profile = CreateProfile();
        var hairServiceId = Guid.CreateVersion7();
        profile.AddService(hairServiceId, 1500m, 45);
        profile.DeactivateService(hairServiceId);

        var result = profile.UpdateService(hairServiceId, 2000m, 60);

        Assert.True(result.IsSuccess);
        var service = Assert.Single(profile.Services);
        Assert.False(service.IsActive);
        Assert.Equal(2000m, service.Price);
        Assert.Equal(60, service.DurationMinutes);
    }

    [Fact]
    public void UpdateService_WhenMissing_ReturnsNotFound()
    {
        var profile = CreateProfile();

        var result = profile.UpdateService(Guid.CreateVersion7(), 2000m, 60);

        Assert.True(result.IsFailure);
        Assert.Equal("barberProfile.updateService.notFound", result.Error.Errors[0].Code);
        Assert.Empty(profile.Services);
    }

    [Fact]
    public void UpdateService_WithInvalidPrice_KeepsPreviousValues()
    {
        var profile = CreateProfile();
        var hairServiceId = Guid.CreateVersion7();
        profile.AddService(hairServiceId, 1500m, 45);

        var result = profile.UpdateService(hairServiceId, -1m, 60);

        Assert.True(result.IsFailure);
        Assert.Equal("barberService.updatePrice", result.Error.Errors[0].Code);

        var service = Assert.Single(profile.Services);
        Assert.Equal(1500m, service.Price);
        Assert.Equal(45, service.DurationMinutes);
    }

    [Fact]
    public void DeactivateService_ClearsFlagAndKeepsTheRow()
    {
        // §8: строка остаётся в агрегате (и в БД) — иначе брони, сделанные на неё,
        // исчезнут из списков клиента, барбера и админки.
        var profile = CreateProfile();
        var hairServiceId = Guid.CreateVersion7();
        profile.AddService(hairServiceId, 1500m, 45);

        var result = profile.DeactivateService(hairServiceId);

        Assert.True(result.IsSuccess);
        var service = Assert.Single(profile.Services);
        Assert.Equal(hairServiceId, service.HairServiceId);
        Assert.False(service.IsActive);
    }

    [Fact]
    public void DeactivateService_IsIdempotent()
    {
        var profile = CreateProfile();
        var hairServiceId = Guid.CreateVersion7();
        profile.AddService(hairServiceId, 1500m, 45);

        var first = profile.DeactivateService(hairServiceId);
        var second = profile.DeactivateService(hairServiceId);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.False(Assert.Single(profile.Services).IsActive);
    }

    [Fact]
    public void DeactivateService_WhenMissing_ReturnsNotFound()
    {
        var profile = CreateProfile();

        var result = profile.DeactivateService(Guid.CreateVersion7());

        Assert.True(result.IsFailure);
        Assert.Equal("barberProfile.removeService.notFound", result.Error.Errors[0].Code);
    }

    [Fact]
    public void AddSpecialization_DeduplicatesBySpecializationId()
    {
        var profile = CreateProfile();
        var specializationId = Guid.CreateVersion7();

        var first = profile.AddSpecialization(specializationId);
        var second = profile.AddSpecialization(specializationId);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsFailure);
        Assert.Equal("barberProfile.addSpecialization.duplicate", second.Error.Errors[0].Code);
        Assert.Single(profile.BarberSpecializations);
        Assert.Equal(profile.Id, profile.BarberSpecializations.First().BarberProfileId);
    }

    [Fact]
    public void RemoveSpecialization_WhenMissing_ReturnsNotFound()
    {
        var profile = CreateProfile();

        var result = profile.RemoveSpecialization(Guid.CreateVersion7());

        Assert.True(result.IsFailure);
        Assert.Equal("barberProfile.removeSpecialization.notFound", result.Error.Errors[0].Code);
    }

    [Fact]
    public void AddTimeOff_RejectsOverlappingPeriods()
    {
        var profile = CreateProfile();
        var start = new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero);

        var first = profile.AddTimeOff(start, start.AddDays(3));
        var second = profile.AddTimeOff(start.AddDays(1), start.AddDays(5));

        Assert.True(first.IsSuccess);
        Assert.True(second.IsFailure);
        Assert.Equal("barberProfile.addTimeOff.overlap", second.Error.Errors[0].Code);
        Assert.Single(profile.TimeOffs);
    }

    [Fact]
    public void AddTimeOff_AllowsTouchingPeriods()
    {
        var profile = CreateProfile();
        var start = new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero);

        profile.AddTimeOff(start, start.AddDays(3));

        var second = profile.AddTimeOff(start.AddDays(3), start.AddDays(5));

        Assert.True(second.IsSuccess);
        Assert.Equal(2, profile.TimeOffs.Count);
    }

    [Fact]
    public void AddTimeOff_WithEndBeforeStart_Fails()
    {
        var profile = CreateProfile();
        var start = new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero);

        var result = profile.AddTimeOff(start, start.AddDays(-1));

        Assert.True(result.IsFailure);
        Assert.Equal("barberProfile.addTimeOff.period", result.Error.Errors[0].Code);
    }

    [Fact]
    public void AddTimeOff_AssignsOwnProfileId()
    {
        var profile = CreateProfile();
        var start = new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero);

        profile.AddTimeOff(start, start.AddDays(3), "Vacation");

        var timeOff = profile.TimeOffs.First();

        Assert.Equal(profile.Id, timeOff.BarberProfileId);
        Assert.Equal("Vacation", timeOff.Reason);
    }

    [Fact]
    public void RemoveTimeOff_WhenMissing_ReturnsNotFound()
    {
        var profile = CreateProfile();

        var result = profile.RemoveTimeOff(Guid.CreateVersion7());

        Assert.True(result.IsFailure);
        Assert.Equal("barberProfile.removeTimeOff.notFound", result.Error.Errors[0].Code);
    }

    [Fact]
    public void AddPhoto_AssignsSequentialSortOrder()
    {
        var profile = CreateProfile();

        profile.AddPhoto("https://cdn/1.jpg");
        profile.AddPhoto("https://cdn/2.jpg");
        profile.AddPhoto("https://cdn/3.jpg");

        Assert.Equal(
            [0, 1, 2],
            profile.PortfolioPhotos.Select(photo => photo.SortOrder));
    }

    [Fact]
    public void AddPhoto_UsesMaximumSortOrderInsteadOfCount()
    {
        // Новая фотография обязана встать после максимума даже если старые строки
        // переупорядочены вручную: счётчик количества дал бы дубль порядка.
        var profile = CreateProfile();
        profile.AddPhoto("https://cdn/1.jpg");
        profile.AddPhoto("https://cdn/2.jpg");
        var first = profile.PortfolioPhotos.First();

        profile.ReorderPhoto(first.Id, 5);

        var result = profile.AddPhoto("https://cdn/3.jpg");

        Assert.True(result.IsSuccess);
        var added = profile.PortfolioPhotos.Last();
        Assert.Equal(6, added.SortOrder);
    }

    [Fact]
    public void AddUploadedPhoto_AcceptsOwnMediaUrl()
    {
        var profile = CreateProfile();
        var mediaId = Guid.CreateVersion7();
        var url = PortfolioMediaUrl.Build(profile.Id, mediaId, "jpg");

        var result = profile.AddUploadedPhoto(url, "  Fade  ");

        Assert.True(result.IsSuccess);

        var photo = Assert.Single(profile.PortfolioPhotos);

        Assert.Equal(profile.Id, photo.BarberProfileId);
        Assert.Equal(url, photo.Url);
        Assert.Null(photo.ThumbnailUrl);
        Assert.Equal("Fade", photo.Description);
        Assert.Equal(0, photo.SortOrder);
        Assert.True(photo.IsPublished);
        Assert.False(photo.IsBlocked);
    }

    [Fact]
    public void AddUploadedPhoto_NormalizesBlankDescriptionToNull()
    {
        var profile = CreateProfile();

        var result = profile.AddUploadedPhoto(
            PortfolioMediaUrl.Build(profile.Id, Guid.CreateVersion7(), "png"),
            "   ");

        Assert.True(result.IsSuccess);
        Assert.Null(Assert.Single(profile.PortfolioPhotos).Description);
    }

    [Fact]
    public void AddUploadedPhoto_RejectsUrlThatIsNotOwnMediaUrl()
    {
        var profile = CreateProfile();
        var media = Guid.CreateVersion7().ToString("N");
        var otherProfileId = Guid.CreateVersion7();
        var prefix = Constants.PORTFOLIO_MEDIA_PATH_PREFIX;

        var rejected = new[]
        {
            PortfolioMediaUrl.Build(otherProfileId, Guid.CreateVersion7(), "jpg"),
            $"{prefix}/../{media}.jpg",
            $"{prefix}/{profile.Id:D}/%2e{media}.jpg",
            $"{prefix}/{profile.Id:D}/{media}.jpg?size=large",
            $"{prefix}/{profile.Id:D}/{media}.JPG",
            $"{prefix}/{profile.Id:D}/{media}.gif",
            "javascript:alert(1)",
            $"https://example.com{PortfolioMediaUrl.Build(profile.Id, Guid.CreateVersion7(), "jpg")}",
            $"{prefix}/{profile.Id:D}/{media}"
        };

        foreach (var url in rejected)
        {
            var result = profile.AddUploadedPhoto(url, null);

            Assert.True(result.IsFailure);

            var error = Assert.Single(result.Error.Errors);

            Assert.Equal("barberProfile.uploadPhoto.url", error.Code);
            Assert.Equal("url", error.InvalidField);
        }

        Assert.Empty(profile.PortfolioPhotos);
    }

    [Fact]
    public void AddUploadedPhoto_WithDescriptionAtLimitSucceedsAndLongerOneFails()
    {
        var profile = CreateProfile();

        var accepted = profile.AddUploadedPhoto(
            PortfolioMediaUrl.Build(profile.Id, Guid.CreateVersion7(), "webp"),
            new string('x', Constants.MAX_TEXT_LENGTH));
        var rejected = profile.AddUploadedPhoto(
            PortfolioMediaUrl.Build(profile.Id, Guid.CreateVersion7(), "webp"),
            new string('x', Constants.MAX_TEXT_LENGTH + 1));

        Assert.True(accepted.IsSuccess);
        Assert.True(rejected.IsFailure);

        var error = Assert.Single(rejected.Error.Errors);

        Assert.Equal("barberProfile.addPhoto.description", error.Code);
        Assert.Equal("description", error.InvalidField);
        Assert.Single(profile.PortfolioPhotos);
    }

    [Fact]
    public void AddUploadedPhoto_AboveLimit_Fails()
    {
        var profile = CreateProfile();

        for (var index = 0; index < Constants.MAX_PHOTOS_COUNT; index++)
        {
            var added = profile.AddUploadedPhoto(
                PortfolioMediaUrl.Build(profile.Id, Guid.CreateVersion7(), "jpg"),
                null);

            Assert.True(added.IsSuccess);
        }

        var result = profile.AddUploadedPhoto(
            PortfolioMediaUrl.Build(profile.Id, Guid.CreateVersion7(), "jpg"),
            null);

        Assert.True(result.IsFailure);

        var error = Assert.Single(result.Error.Errors);

        Assert.Equal("barberProfile.addPhoto.limit", error.Code);
        Assert.Equal(ErrorType.CONFLICT, error.Type);
    }

    [Fact]
    public void ReorderPhotos_AssignsIndexesInGivenOrder()
    {
        var profile = CreateProfile();
        profile.AddPhoto("https://cdn/1.jpg");
        profile.AddPhoto("https://cdn/2.jpg");
        profile.AddPhoto("https://cdn/3.jpg");

        var photos = profile.PortfolioPhotos.ToList();
        var reversed = photos.Select(photo => photo.Id).Reverse().ToArray();

        var result = profile.ReorderPhotos(reversed);

        Assert.True(result.IsSuccess);
        Assert.Equal(0, photos.Single(photo => photo.Id == reversed[0]).SortOrder);
        Assert.Equal(1, photos.Single(photo => photo.Id == reversed[1]).SortOrder);
        Assert.Equal(2, photos.Single(photo => photo.Id == reversed[2]).SortOrder);
    }

    [Fact]
    public void ReorderPhotos_WithDuplicates_Fails()
    {
        var profile = CreateProfile();
        profile.AddPhoto("https://cdn/1.jpg");
        profile.AddPhoto("https://cdn/2.jpg");

        var photos = profile.PortfolioPhotos.ToList();

        var result = profile.ReorderPhotos([photos[0].Id, photos[0].Id]);

        Assert.True(result.IsFailure);

        var error = Assert.Single(result.Error.Errors);

        Assert.Equal("barberProfile.reorderPhotos.invalid", error.Code);
        Assert.Equal(ErrorType.VALIDATION, error.Type);
    }

    [Fact]
    public void ReorderPhotos_WithIncompleteOrUnknownList_Fails()
    {
        var profile = CreateProfile();
        profile.AddPhoto("https://cdn/1.jpg");
        profile.AddPhoto("https://cdn/2.jpg");

        var photos = profile.PortfolioPhotos.ToList();

        var incomplete = profile.ReorderPhotos([photos[0].Id]);
        var unknown = profile.ReorderPhotos([photos[0].Id, Guid.CreateVersion7()]);
        var withForeignExtra = profile.ReorderPhotos(
            [photos[0].Id, photos[1].Id, Guid.CreateVersion7()]);
        var nullList = profile.ReorderPhotos(null!);

        Assert.True(incomplete.IsFailure);
        Assert.Equal(
            "barberProfile.reorderPhotos.invalid",
            incomplete.Error.Errors[0].Code);
        Assert.True(unknown.IsFailure);
        Assert.Equal("barberProfile.reorderPhotos.invalid", unknown.Error.Errors[0].Code);
        Assert.True(withForeignExtra.IsFailure);
        Assert.Equal(
            "barberProfile.reorderPhotos.invalid",
            withForeignExtra.Error.Errors[0].Code);
        Assert.True(nullList.IsFailure);
        Assert.Equal("barberProfile.reorderPhotos.invalid", nullList.Error.Errors[0].Code);

        // Порядок не тронут: неудачный вызов ничего не присваивает.
        Assert.Equal([0, 1], photos.Select(photo => photo.SortOrder).Order());
    }

    [Fact]
    public void BlockAndUnblock_AreIdempotentAndUpdateTimestamp()
    {
        var profile = CreateProfile();
        profile.AddPhoto("https://cdn/1.jpg");
        var photo = profile.PortfolioPhotos.Single();
        var before = photo.UpdatedAt;

        var firstBlock = photo.Block();
        var secondBlock = photo.Block();

        Assert.True(firstBlock.IsSuccess);
        Assert.True(secondBlock.IsSuccess);
        Assert.True(photo.IsBlocked);
        Assert.True(photo.UpdatedAt >= before);

        var firstUnblock = photo.Unblock();
        var secondUnblock = photo.Unblock();

        Assert.True(firstUnblock.IsSuccess);
        Assert.True(secondUnblock.IsSuccess);
        Assert.False(photo.IsBlocked);
    }

    [Fact]
    public void NewPhoto_IsNotBlocked()
    {
        var profile = CreateProfile();
        profile.AddPhoto("https://cdn/1.jpg");

        Assert.False(Assert.Single(profile.PortfolioPhotos).IsBlocked);
    }
}
