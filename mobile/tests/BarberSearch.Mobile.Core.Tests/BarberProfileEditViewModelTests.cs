using System.Net;
using BarberSearch.Contracts.BarberProfiles.GetBarberProfile;
using BarberSearch.Contracts.BarberProfiles.UpdateBarberProfile;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Mobile.Core.Api;
using BarberSearch.Mobile.Core.ViewModels.Barber;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Проверки правки карточки мастера: клиентские границы полей, раскладка серверных кодов
/// по полям, полное тело замены и отсутствие повтора записи.
/// </summary>
/// <remarks>
/// Грейд в форме только читается: его меняет администратор, и в теле запроса его нет.
/// Отмену правки делает страница — у формы нет команды «отменить», поэтому здесь она
/// не проверяется.
/// </remarks>
public sealed class BarberProfileEditViewModelTests
{
    private const string SaveFailedText = "Не удалось сохранить профиль. Попробуйте ещё раз.";

    private const string ValidPhone = "+79991234567";

    private const string PhoneInvalidText =
        "Телефон — российский мобильный в формате +7 999 123-45-67.";

    private const string UsernamesRequiredText =
        "Укажите ровно одно из полей: Telegram или Max.";

    [Fact]
    public void Initialize_FillsFormFromProfile()
    {
        var harness = new Harness();
        var profile = BarberCabinetData.Profile(
            certificates: ["Сертификат", "Курс"],
            achievements: ["Победа"],
            additionalServices: ["Отец и сын"]) with { PhoneNumber = ValidPhone };

        harness.ViewModel.Initialize(profile);

        var viewModel = harness.ViewModel;

        Assert.Equal("Тимур Мастеров", viewModel.DisplayName);
        Assert.Equal(ValidPhone, viewModel.PhoneNumber);
        Assert.Equal("8", viewModel.ExperienceYears);
        Assert.Equal("Стригу с 2014 года.", viewModel.Bio);
        Assert.Equal("Опаздывающих жду 10 минут.", viewModel.LatePolicy);
        Assert.Equal("Старший мастер", viewModel.GradeText);
        Assert.Equal(string.Concat("Сертификат", Environment.NewLine, "Курс"), viewModel.Certificates);
        Assert.Equal("Победа", viewModel.Achievements);
        Assert.Equal("Отец и сын", viewModel.AdditionalServices);

        Assert.Equal(6, viewModel.Languages.Count);
        Assert.Equal(
            new[] { Language.Ru, Language.En },
            viewModel.Languages.Where(option => option.IsSelected).Select(option => option.Language));
        Assert.Equal(
            new[] { PaymentMethod.Cash, PaymentMethod.Sbp },
            viewModel.PaymentMethods
                .Where(option => option.IsSelected)
                .Select(option => option.Method));

        Assert.Null(viewModel.DisplayNameError);
        Assert.Null(viewModel.ExperienceError);
        Assert.Null(viewModel.FormError);
        Assert.True(viewModel.CanSave);
    }

    [Fact]
    public void Initialize_ProfileWithTelegramUsername_FillsField()
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(
            Profile() with { TelegramUsername = "ivan_barber" });

        Assert.Equal("ivan_barber", harness.ViewModel.TelegramUsername);
        Assert.Null(harness.ViewModel.TelegramUsernameError);
        Assert.False(harness.ViewModel.HasTelegramUsernameError);
    }

    [Fact]
    public async Task SaveAsync_TelegramUsernameChanged_SendsCanonicalValue()
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(
            Profile() with { TelegramUsername = "old_name" });
        harness.ViewModel.TelegramUsername = "  @New_Name  ";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Profile.UpdateRequests).Request;

        Assert.Equal("new_name", request.TelegramUsername);
    }

    [Fact]
    public async Task SaveAsync_TelegramUsernameCleared_SendsEmptyString()
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(
            Profile() with { TelegramUsername = "ivan_barber", MaxUsername = "ivan_max" });
        harness.ViewModel.TelegramUsername = "   ";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Profile.UpdateRequests).Request;

        // Пустая строка, а не null: null в правке значит «не менять».
        Assert.Equal(string.Empty, request.TelegramUsername);
        Assert.Equal("ivan_max", request.MaxUsername);
    }

    [Fact]
    public async Task SaveAsync_UntouchedTelegramUsername_KeepsSavedValue()
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(
            Profile() with { TelegramUsername = "ivan_barber" });

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Profile.UpdateRequests).Request;

        Assert.Equal("ivan_barber", request.TelegramUsername);
    }

    [Theory]
    [InlineData("ivan")]
    [InlineData("иван_барбер")]
    [InlineData("ivan-barber")]
    [InlineData("@@ivan_barber")]
    public async Task SaveAsync_InvalidTelegramUsername_ShowsFieldErrorWithoutRequest(
        string value)
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(Profile());
        harness.ViewModel.TelegramUsername = value;

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(
            "Имя пользователя Telegram — от 5 до 32 латинских букв, цифр и подчёркивания.",
            harness.ViewModel.TelegramUsernameError);
        Assert.True(harness.ViewModel.HasTelegramUsernameError);
        Assert.Empty(harness.Profile.UpdateRequests);
    }

    [Fact]
    public async Task SaveAsync_ServerTelegramCode_ShowsFieldErrorWithoutSaved()
    {
        var harness = new Harness();
        var saved = 0;

        harness.ViewModel.Initialize(Profile());
        harness.ViewModel.Saved += (_, _) => saved++;

        harness.Profile.Update = (_, _) => Task.FromException(
            BarberCabinetApiError.Create(
                HttpStatusCode.BadRequest,
                "barberProfile.telegramUsername"));

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(
            "Имя пользователя Telegram — от 5 до 32 латинских букв, цифр и подчёркивания.",
            harness.ViewModel.TelegramUsernameError);
        Assert.True(harness.ViewModel.HasTelegramUsernameError);
        Assert.Null(harness.ViewModel.FormError);
        Assert.Equal(0, saved);
    }

    [Fact]
    public void Initialize_ProfileWithMaxUsername_FillsField()
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(
            Profile() with { MaxUsername = "ivan_max" });

        Assert.Equal("ivan_max", harness.ViewModel.MaxUsername);
        Assert.Null(harness.ViewModel.MaxUsernameError);
        Assert.False(harness.ViewModel.HasMaxUsernameError);
    }

    [Fact]
    public async Task SaveAsync_MaxUsernameChanged_SendsCanonicalValue()
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(
            Profile() with { TelegramUsername = null, MaxUsername = "old_name" });
        harness.ViewModel.MaxUsername = "  @New_Name  ";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Profile.UpdateRequests).Request;

        Assert.Equal("new_name", request.MaxUsername);
    }

    [Fact]
    public async Task SaveAsync_MaxUsernameCleared_SendsEmptyString()
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(
            Profile() with { MaxUsername = "ivan_max" });
        harness.ViewModel.MaxUsername = "   ";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Profile.UpdateRequests).Request;

        // Пустая строка, а не null: null в правке значит «не менять».
        Assert.Equal(string.Empty, request.MaxUsername);
        Assert.Equal("saved_tg", request.TelegramUsername);
    }

    [Fact]
    public async Task SaveAsync_UntouchedMaxUsername_KeepsSavedValue()
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(
            Profile() with { TelegramUsername = null, MaxUsername = "ivan_max" });

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Profile.UpdateRequests).Request;

        Assert.Equal("ivan_max", request.MaxUsername);
    }

    [Theory]
    [InlineData("ivan")]
    [InlineData("иван_макс")]
    [InlineData("ivan-max")]
    [InlineData("@@ivan_max")]
    public async Task SaveAsync_InvalidMaxUsername_ShowsFieldErrorWithoutRequest(
        string value)
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(Profile());
        harness.ViewModel.MaxUsername = value;

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(
            "Имя пользователя Max — от 5 до 32 латинских букв, цифр и подчёркивания.",
            harness.ViewModel.MaxUsernameError);
        Assert.True(harness.ViewModel.HasMaxUsernameError);
        Assert.Empty(harness.Profile.UpdateRequests);
    }

    [Fact]
    public async Task SaveAsync_ServerMaxCode_ShowsFieldErrorWithoutSaved()
    {
        var harness = new Harness();
        var saved = 0;

        harness.ViewModel.Initialize(Profile());
        harness.ViewModel.Saved += (_, _) => saved++;

        harness.Profile.Update = (_, _) => Task.FromException(
            BarberCabinetApiError.Create(
                HttpStatusCode.BadRequest,
                "barberProfile.updateProfile.maxUsername"));

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(
            "Имя пользователя Max — от 5 до 32 латинских букв, цифр и подчёркивания.",
            harness.ViewModel.MaxUsernameError);
        Assert.True(harness.ViewModel.HasMaxUsernameError);
        Assert.Null(harness.ViewModel.FormError);
        Assert.Equal(0, saved);
    }

    [Fact]
    public async Task SaveAsync_NoUsernames_ShowsCrossFieldErrorWithoutRequest()
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(
            Profile() with { TelegramUsername = null, MaxUsername = null });

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(UsernamesRequiredText, harness.ViewModel.UsernamesError);
        Assert.True(harness.ViewModel.HasUsernamesError);
        Assert.Null(harness.ViewModel.FormError);
        Assert.Equal(string.Empty, harness.ViewModel.TelegramUsername);
        Assert.Equal(string.Empty, harness.ViewModel.MaxUsername);
        Assert.Empty(harness.Profile.UpdateRequests);
    }

    [Theory]
    [InlineData("only_telegram", null)]
    [InlineData(null, "only_max")]
    public async Task SaveAsync_ExactlyOneUsername_AllowsSave(
        string? telegramUsername,
        string? maxUsername)
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(
            Profile() with
            {
                TelegramUsername = telegramUsername,
                MaxUsername = maxUsername,
            });

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Profile.UpdateRequests).Request;

        Assert.Equal(telegramUsername ?? string.Empty, request.TelegramUsername);
        Assert.Equal(maxUsername ?? string.Empty, request.MaxUsername);
        Assert.Null(harness.ViewModel.UsernamesError);
        Assert.False(harness.ViewModel.HasUsernamesError);
    }

    [Fact]
    public async Task SaveAsync_BothUsernames_ShowsCrossFieldErrorWithoutRequest()
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(
            Profile() with { TelegramUsername = "both_telegram", MaxUsername = "both_max" });

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(UsernamesRequiredText, harness.ViewModel.UsernamesError);
        Assert.True(harness.ViewModel.HasUsernamesError);
        Assert.Null(harness.ViewModel.FormError);
        Assert.Empty(harness.Profile.UpdateRequests);
    }

    [Theory]
    [InlineData("only_telegram", null, true)]
    [InlineData(null, "only_max", false)]
    public async Task SaveAsync_ClearingOnlyUsername_ShowsCrossFieldErrorWithoutRequest(
        string? telegramUsername,
        string? maxUsername,
        bool clearTelegram)
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(
            Profile() with
            {
                TelegramUsername = telegramUsername,
                MaxUsername = maxUsername,
            });

        if (clearTelegram)
        {
            harness.ViewModel.TelegramUsername = "   ";
        }
        else
        {
            harness.ViewModel.MaxUsername = "   ";
        }

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(UsernamesRequiredText, harness.ViewModel.UsernamesError);
        Assert.True(harness.ViewModel.HasUsernamesError);
        Assert.Empty(harness.Profile.UpdateRequests);
    }

    [Fact]
    public async Task SaveAsync_ClearingBothUsernames_ShowsCrossFieldErrorWithoutRequest()
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(Profile());
        harness.ViewModel.TelegramUsername = string.Empty;
        harness.ViewModel.MaxUsername = "   ";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(UsernamesRequiredText, harness.ViewModel.UsernamesError);
        Assert.True(harness.ViewModel.HasUsernamesError);
        Assert.Empty(harness.Profile.UpdateRequests);
    }

    [Fact]
    public async Task SaveAsync_AfterBothUsernamesError_ClearingOneAllowsSave()
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(
            Profile() with { TelegramUsername = "both_telegram", MaxUsername = "both_max" });

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(UsernamesRequiredText, harness.ViewModel.UsernamesError);

        harness.ViewModel.MaxUsername = "   ";

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Profile.UpdateRequests).Request;

        Assert.Equal("both_telegram", request.TelegramUsername);
        Assert.Equal(string.Empty, request.MaxUsername);
        Assert.Null(harness.ViewModel.UsernamesError);
        Assert.False(harness.ViewModel.HasUsernamesError);
    }

    [Fact]
    public async Task SaveAsync_ServerUsernameRequiredCode_ShowsCrossFieldError()
    {
        var harness = new Harness();
        var saved = 0;

        harness.ViewModel.Initialize(Profile());
        harness.ViewModel.Saved += (_, _) => saved++;

        harness.Profile.Update = (_, _) => Task.FromException(
            BarberCabinetApiError.Create(
                HttpStatusCode.BadRequest,
                "barberProfile.updateProfile.usernameRequired"));

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(UsernamesRequiredText, harness.ViewModel.UsernamesError);
        Assert.True(harness.ViewModel.HasUsernamesError);
        Assert.Null(harness.ViewModel.FormError);
        Assert.Equal(0, saved);
    }

    [Fact]
    public async Task SaveAsync_InvalidName_ShowsFieldErrorWithoutRequest()
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(Profile());

        var viewModel = harness.ViewModel;

        viewModel.DisplayName = "   ";

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Укажите, как вас представить.", viewModel.DisplayNameError);
        Assert.Empty(harness.Profile.UpdateRequests);

        viewModel.DisplayName = new string('А', 121);

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Не длиннее 120 символов.", viewModel.DisplayNameError);
        Assert.Empty(harness.Profile.UpdateRequests);
    }

    [Fact]
    public async Task SaveAsync_ExperienceOutOfRange_ShowsRangeError()
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(Profile());

        var viewModel = harness.ViewModel;

        viewModel.ExperienceYears = "71";

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Опыт — от 1 до 70 лет.", viewModel.ExperienceError);
        Assert.Empty(harness.Profile.UpdateRequests);
    }

    [Fact]
    public async Task SaveAsync_NoLanguageSelected_ShowsLanguagesError()
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(Profile());

        var viewModel = harness.ViewModel;

        foreach (var language in viewModel.Languages)
        {
            language.IsSelected = false;
        }

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Выберите хотя бы один язык.", viewModel.LanguagesError);
        Assert.Empty(harness.Profile.UpdateRequests);
    }

    [Fact]
    public async Task SaveAsync_BioTooLong_ShowsBioError()
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(Profile());

        var viewModel = harness.ViewModel;

        viewModel.Bio = new string('а', 2001);

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal("О себе — не длиннее 2000 символов.", viewModel.BioError);
        Assert.Empty(harness.Profile.UpdateRequests);
    }

    [Fact]
    public async Task SaveAsync_Valid_SendsWholePayloadAndRaisesSaved()
    {
        var harness = new Harness();
        var saved = 0;

        harness.ViewModel.Initialize(Profile());
        harness.ViewModel.Saved += (_, _) => saved++;

        var viewModel = harness.ViewModel;

        viewModel.DisplayName = "  Тимур Мастеров  ";
        viewModel.PhoneNumber = "  +79991234567  ";
        viewModel.ExperienceYears = " 9 ";
        viewModel.Bio = "  Новая история  ";
        viewModel.LatePolicy = "  Жду 5 минут  ";
        viewModel.BufferMinutes = " 12 ";
        viewModel.Certificates = " Сертификат \r\n\r\n Курс ";
        viewModel.Achievements = "Победа";
        viewModel.AdditionalServices = "Отец и сын";

        foreach (var language in viewModel.Languages)
        {
            language.IsSelected = language.Language is Language.Ru or Language.De;
        }

        foreach (var method in viewModel.PaymentMethods)
        {
            method.IsSelected = method.Method == PaymentMethod.Card;
        }

        await viewModel.SaveCommand.ExecuteAsync(null);

        var write = Assert.Single(harness.Profile.UpdateRequests);
        var request = write.Request;

        Assert.Equal(BarberCabinetFixtures.BarberProfileId, write.ProfileId);
        Assert.Equal("Тимур Мастеров", request.DisplayName);
        Assert.Equal(ValidPhone, request.PhoneNumber);
        Assert.Equal(9, request.YearsOfExperience);
        Assert.Equal("saved_tg", request.TelegramUsername);
        Assert.Equal(string.Empty, request.MaxUsername);
        Assert.Equal("Новая история", request.Bio);
        Assert.Equal("Жду 5 минут", request.LatePolicy);
        Assert.Equal(12, request.BufferMinutes);
        Assert.Equal([Language.Ru, Language.De], request.Languages);
        Assert.Equal([PaymentMethod.Card], request.PaymentMethods);
        Assert.Equal(["Сертификат", "Курс"], request.CertificatesAndTraining);
        Assert.Equal(["Победа"], request.Achievements);
        Assert.Equal(["Отец и сын"], request.AdditionalServices);
        Assert.Equal(1, saved);
        Assert.Null(viewModel.FormError);
        Assert.False(viewModel.IsSaving);
        Assert.True(viewModel.CanSave);
    }

    [Fact]
    public async Task SaveAsync_ServerFieldCodes_LandOnTheirFields()
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(Profile());

        var viewModel = harness.ViewModel;

        harness.Profile.Update = (_, _) => Task.FromException(
            BarberCabinetApiError.Create(HttpStatusCode.BadRequest, "barberProfile.displayName"));

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Укажите, как вас представить.", viewModel.DisplayNameError);
        Assert.Null(viewModel.FormError);

        harness.Profile.Update = (_, _) => Task.FromException(
            BarberCabinetApiError.Create(HttpStatusCode.BadRequest, "barberProfile.yearsOfExperience"));

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Опыт — от 1 до 70 лет.", viewModel.ExperienceError);
        Assert.Equal(2, harness.Profile.UpdateRequests.Count);
    }

    [Fact]
    public void Initialize_ProfileWithoutPhone_LeavesFieldEmptyAndRequired()
    {
        var harness = new Harness();

        // Старый профиль без рабочего телефона: поле пустое, и первое сохранение
        // попросит его ввести — сервер не примет карточку без номера.
        harness.ViewModel.Initialize(
            BarberCabinetData.Profile() with { PhoneNumber = null });

        Assert.Equal(string.Empty, harness.ViewModel.PhoneNumber);
        Assert.False(harness.ViewModel.HasPhoneNumberError);
    }

    [Theory]
    [InlineData("", "Укажите рабочий телефон.")]
    [InlineData("   ", "Укажите рабочий телефон.")]
    [InlineData("+7", PhoneInvalidText)]
    [InlineData("12345", PhoneInvalidText)]
    public async Task SaveAsync_InvalidPhone_ShowsFieldErrorWithoutRequest(
        string value,
        string expected)
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(Profile());

        var viewModel = harness.ViewModel;

        viewModel.PhoneNumber = value;

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(expected, viewModel.PhoneNumberError);
        Assert.True(viewModel.HasPhoneNumberError);
        Assert.Empty(harness.Profile.UpdateRequests);
    }

    [Fact]
    public async Task SaveAsync_ServerPhoneCode_ShowsFieldErrorWithoutSaved()
    {
        var harness = new Harness();
        var saved = 0;

        harness.ViewModel.Initialize(Profile());
        harness.ViewModel.Saved += (_, _) => saved++;

        var viewModel = harness.ViewModel;

        // Клиентская проверка может пропустить значение, которого не знает домен:
        // серверный отказ принадлежит полю, а не общей строке формы.
        harness.Profile.Update = (_, _) => Task.FromException(
            BarberCabinetApiError.Create(HttpStatusCode.BadRequest, "barberProfile.phoneNumber"));

        await viewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal(PhoneInvalidText, viewModel.PhoneNumberError);
        Assert.True(viewModel.HasPhoneNumberError);
        Assert.Null(viewModel.FormError);
        Assert.Equal(0, saved);
    }

    [Fact]
    public async Task SaveAsync_Forbidden_ShowsPermissionReason()
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(Profile());

        harness.Profile.Update = (_, _) => Task.FromException(
            BarberCabinetApiError.Create(HttpStatusCode.Forbidden, "barberProfile.forbidden"));

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        Assert.Equal("Нет прав на изменение профиля.", harness.ViewModel.FormError);
    }

    [Fact]
    public async Task SaveAsync_TransportFailure_AttemptsOnceAndShowsGenericReason()
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(Profile());

        harness.Profile.Update = (_, _) => Task.FromException(
            new HttpRequestException("offline"));

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        // Запись не повторяется сама: после сбоя исход неизвестен, решает человек.
        Assert.Single(harness.Profile.UpdateRequests);
        Assert.Equal(SaveFailedText, harness.ViewModel.FormError);
        Assert.False(harness.ViewModel.IsSaving);
    }

    [Fact]
    public void Initialize_ProfileWithBuffer_FillsField()
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(Profile(bufferMinutes: 15));

        Assert.Equal("15", harness.ViewModel.BufferMinutes);
        Assert.Null(harness.ViewModel.BufferError);
        Assert.False(harness.ViewModel.HasBufferError);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    public async Task SaveAsync_EmptyOrNonNumericBuffer_SendsZero(string value)
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(Profile());
        harness.ViewModel.BufferMinutes = value;

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Profile.UpdateRequests).Request;

        // Пустое или нечисловое поле — «перерыва нет», а не null: контракт принимает число.
        Assert.Equal(0, request.BufferMinutes);
    }

    [Fact]
    public async Task SaveAsync_ZeroBuffer_SendsZero()
    {
        var harness = new Harness();

        harness.ViewModel.Initialize(Profile());

        Assert.Equal("0", harness.ViewModel.BufferMinutes);

        await harness.ViewModel.SaveCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Profile.UpdateRequests).Request;

        Assert.Equal(0, request.BufferMinutes);
    }

    [Fact]
    public async Task SaveAsync_ServerBufferRange_ShowsFieldErrorWithoutSaved()
    {
        var harness = new Harness();
        var saved = 0;

        harness.ViewModel.Initialize(Profile());
        harness.ViewModel.Saved += (_, _) => saved++;

        var viewModel = harness.ViewModel;

        // Клиентской границы нет: 61 уходит на сервер, и отказ принадлежит полю.
        viewModel.BufferMinutes = "61";

        harness.Profile.Update = (_, _) => Task.FromException(
            BarberCabinetApiError.Create(HttpStatusCode.BadRequest, "barberProfile.bufferMinutes.range"));

        await viewModel.SaveCommand.ExecuteAsync(null);

        var request = Assert.Single(harness.Profile.UpdateRequests).Request;

        Assert.Equal(61, request.BufferMinutes);
        Assert.Equal("Перерыв — от 0 до 60 минут.", viewModel.BufferError);
        Assert.True(viewModel.HasBufferError);
        Assert.Null(viewModel.FormError);
        Assert.Equal(0, saved);
    }

    /// <summary>
    /// Карточка с заполненным рабочим телефоном и ровно одним именем мессенджера: без
    /// телефона или без одного имени форма не сохраняется.
    /// </summary>
    /// <param name="bufferMinutes">Перерыв между клиентами.</param>
    /// <returns>Карточка для правки.</returns>
    private static BarberProfileResponse Profile(int bufferMinutes = 0) =>
        BarberCabinetData.Profile(bufferMinutes: bufferMinutes) with
        {
            PhoneNumber = ValidPhone,
            TelegramUsername = "saved_tg",
            MaxUsername = null,
        };

    /// <summary>
    /// Собранная форма: подменённый клиент профиля и заполненная карточка.
    /// </summary>
    private sealed class Harness
    {
        public FakeBarberProfileApi Profile { get; } = new();

        public BarberProfileEditViewModel ViewModel => _viewModel ??= new BarberProfileEditViewModel(Profile);

        private BarberProfileEditViewModel? _viewModel;
    }
}
