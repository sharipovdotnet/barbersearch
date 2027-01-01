using BarberSearch.Domain.Bookings;
using BarberSearch.Domain.BarberProfiles.Enums;
using BarberSearch.Domain.Salons;
using BarberSearch.Domain.Users;
using BarberSearch.Mobile.Core.Formatting;
using BarberSearch.Mobile.Core.Localization;
using CoreLocalization = BarberSearch.Mobile.Core.Localization.Localization;
using Xunit;

namespace BarberSearch.Mobile.Core.Tests;

/// <summary>
/// Перевод, плюрализация и культура показа.
/// </summary>
public sealed class LocalizationTests
{
    [Fact]
    public void T_English_TranslatesRussianSource()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("Search", Loc.T("Поиск"));
        Assert.Equal("No bookings yet", Loc.T("Пока ни одной записи"));
        Assert.Equal("Other services", Loc.T("Прочие услуги"));
        Assert.Equal(
            "Booking for 15 November at 18:30 cancelled.",
            Loc.T("Запись на {0} отменена.", "15 November at 18:30"));
    }

    [Fact]
    public void TelegramUsernameTexts_English_AreTranslated()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("Telegram", Loc.T("Telegram"));
        Assert.Equal(
            "Used for Telegram notifications. Enter at least one of the fields: Telegram or Max.",
            Loc.T("Используется для уведомлений в Telegram. Укажите хотя бы одно из полей: Telegram или Max."));
        Assert.Equal(
            "Telegram username must be 5 to 32 characters and contain only Latin letters, digits and underscores.",
            Loc.T("Имя пользователя Telegram — от 5 до 32 латинских букв, цифр и подчёркивания."));
    }

    [Fact]
    public void MaxUsernameTexts_English_AreTranslated()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("Max", Loc.T("Max"));
        Assert.Equal(
            "Used for Max notifications. Enter at least one of the fields: Telegram or Max.",
            Loc.T("Используется для уведомлений в Max. Укажите хотя бы одно из полей: Telegram или Max."));
        Assert.Equal(
            "Max username must be 5 to 32 characters and contain only Latin letters, digits and underscores.",
            Loc.T("Имя пользователя Max — от 5 до 32 латинских букв, цифр и подчёркивания."));
        Assert.Equal(
            "Enter at least one of the fields: Telegram or Max.",
            Loc.T("Укажите хотя бы одно из полей: Telegram или Max."));
    }

    [Fact]
    public void RegistrationAndOnboardingNotes_English_AreTranslated()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal(
            "You only need a name, email and password to sign up. The rest of your profile — including phone, Telegram and Max — can be completed after successful registration.",
            Loc.T("Для регистрации нужны только имя, email и пароль. Остальные данные профиля, включая телефон, Telegram и Max, можно будет заполнить после успешной регистрации."));
        Assert.Equal(
            "Telegram and Max can be completed later in your barber profile.",
            Loc.T("Telegram и Max можно будет заполнить позже в профиле мастера."));
    }

    [Fact]
    public void HairServiceGroupTexts_English_UseWebWording()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("Any service", Loc.T("Любая услуга"));
        Assert.Equal("Other services", Loc.T("Прочие услуги"));
    }

    [Fact]
    public void CabinetExitText_English_UsesWebWording()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("My account", Loc.T("Мой кабинет"));
    }

    [Fact]
    public void CabinetMoreTabText_English_UsesWebWording()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("More", Loc.T("Ещё"));
    }

    [Fact]
    public void CabinetSupportBadgeText_English_UsesUnreadWording()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("Support", Loc.T("Поддержка"));
        Assert.Equal(
            "More, unread: 3",
            Loc.T("{0}, непрочитанных: {1}", Loc.T("Ещё"), "3"));
        Assert.Equal("Back to history", Loc.T("Назад к истории"));
    }

    [Fact]
    public void SalonEditPageTexts_English_UseWebWording()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("Edit salon", Loc.T("Правка салона"));
        Assert.Equal(
            "Change the address and contacts. The name, place type and owner cannot be changed.",
            Loc.T("Измените адрес и контакты. Название, тип места и владельца изменить нельзя."));
        Assert.Equal("Place type", Loc.T("Тип места"));
        Assert.Equal("The name is set at creation.", Loc.T("Название задаётся при создании."));
        Assert.Equal(
            "Salon · in the catalog. The place type is set at creation.",
            BarberSalonText.PlaceKindLine(PlaceKind.Salon, true));
        Assert.Equal(
            "At home · not in the catalog. The place type is set at creation.",
            BarberSalonText.PlaceKindLine(PlaceKind.Home, false));
    }

    [Fact]
    public void T_Russian_ReturnsSource()
    {
        using var _ = UseLocale(Locale.Ru);

        Assert.Equal("Поиск", Loc.T("Поиск"));
        Assert.Equal(
            "Запись на 15 ноября отменена.",
            Loc.T("Запись на {0} отменена.", "15 ноября"));
    }

    [Fact]
    public void T_MissingTranslation_FallsBackToRussian()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("Строка без перевода", Loc.T("Строка без перевода"));
    }

    [Fact]
    public void PortfolioPhotoTexts_English_UseWebWording()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("Add photo", Loc.T("Добавить фото"));
        Assert.Equal("New photo", Loc.T("Новое фото"));
        Assert.Equal("Photo", Loc.T("Фотография"));
        Assert.Equal("Photo 2 of 3", Loc.T("Фото {0} из {1}", "2", "3"));
        Assert.Equal("Move up", Loc.T("Выше"));
        Assert.Equal("Move down", Loc.T("Ниже"));
        Assert.Equal("Save caption", Loc.T("Сохранить подпись"));
        Assert.Equal("File", Loc.T("Файл"));
        Assert.Equal("Caption", Loc.T("Подпись"));
        Assert.Equal("Upload", Loc.T("Загрузить"));
        Assert.Equal("Delete this photo?", Loc.T("Удалить фото?"));
        Assert.Equal(
            "The file is too large. 5 MB maximum.",
            Loc.T("Файл слишком большой. Максимум — 5 МБ."));
        Assert.Equal(
            "Photo not found. Refresh the page.",
            Loc.T("Фото не найдено. Обновите страницу."));
        Assert.Equal(
            "The server could not handle the request. Try again.",
            Loc.T("Сервер не справился. Повторите попытку."));
    }

    [Fact]
    public void ServiceChangeAndBufferTexts_English_UseWebWording()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("Choose 14:30", Loc.T("Выбрать {0}", "14:30"));
        Assert.Equal("Break between clients, min", Loc.T("Перерыв между клиентами, мин"));
        Assert.Equal(
            "Not shown to clients; shifts the next available time",
            Loc.T("Не показывается клиенту; сдвигает следующее свободное время"));
        Assert.Equal("The break must be between 0 and 60 minutes.", Loc.T("Перерыв — от 0 до 60 минут."));
        Assert.Equal(
            "14:00 doesn’t fit “Стрижка” (60 min). The nearest free time is 14:30.",
            Loc.T(
                "Время {0} не подходит для услуги „{1}“ ({2} мин). Ближайшее свободное — {3}.",
                "14:00",
                "Стрижка",
                60,
                "14:30"));
    }

    [Theory]
    [InlineData(1, "1 review")]
    [InlineData(2, "2 reviews")]
    [InlineData(5, "5 reviews")]
    [InlineData(11, "11 reviews")]
    public void Plural_English_UsesSingularAndPlural(int count, string expected)
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal(expected, Loc.Plural(PluralKey.Reviews, count));
    }

    [Theory]
    [InlineData(1, "1 отзыв")]
    [InlineData(2, "2 отзыва")]
    [InlineData(5, "5 отзывов")]
    [InlineData(11, "11 отзывов")]
    [InlineData(21, "21 отзыв")]
    public void Plural_Russian_UsesThreeForms(int count, string expected)
    {
        using var _ = UseLocale(Locale.Ru);

        Assert.Equal(expected, Loc.Plural(PluralKey.Reviews, count));
    }

    [Theory]
    [InlineData(1, "1 попытка")]
    [InlineData(2, "2 попытки")]
    [InlineData(5, "5 попыток")]
    [InlineData(11, "11 попыток")]
    [InlineData(21, "21 попытка")]
    public void Plural_Attempts_Russian_UsesThreeForms(int count, string expected)
    {
        using var _ = UseLocale(Locale.Ru);

        Assert.Equal(expected, Loc.Plural(PluralKey.Attempts, count));
    }

    [Theory]
    [InlineData(1, "1 attempt")]
    [InlineData(2, "2 attempts")]
    public void Plural_Attempts_English_UsesSingularAndPlural(int count, string expected)
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal(expected, Loc.Plural(PluralKey.Attempts, count));
    }

    [Theory]
    [InlineData(1, "1 запись ждёт подтверждения")]
    [InlineData(2, "2 записи ждут подтверждения")]
    [InlineData(5, "5 записей ждут подтверждения")]
    [InlineData(11, "11 записей ждут подтверждения")]
    [InlineData(21, "21 запись ждёт подтверждения")]
    public void Plural_PendingBookings_Russian_UsesThreeForms(int count, string expected)
    {
        using var _ = UseLocale(Locale.Ru);

        Assert.Equal(expected, Loc.Plural(PluralKey.PendingBookings, count));
    }

    [Theory]
    [InlineData(1, "1 booking awaits confirmation")]
    [InlineData(2, "2 bookings await confirmation")]
    public void Plural_PendingBookings_English_UsesSingularAndPlural(int count, string expected)
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal(expected, Loc.Plural(PluralKey.PendingBookings, count));
    }

    [Theory]
    [InlineData(1, "1 отмена")]
    [InlineData(2, "2 отмены")]
    [InlineData(5, "5 отмен")]
    [InlineData(11, "11 отмен")]
    [InlineData(21, "21 отмена")]
    public void Plural_Cancellations_Russian_UsesThreeForms(int count, string expected)
    {
        using var _ = UseLocale(Locale.Ru);

        Assert.Equal(expected, Loc.Plural(PluralKey.Cancellations, count));
    }

    [Theory]
    [InlineData(1, "1 cancellation")]
    [InlineData(2, "2 cancellations")]
    public void Plural_Cancellations_English_UsesSingularAndPlural(int count, string expected)
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal(expected, Loc.Plural(PluralKey.Cancellations, count));
    }

    [Fact]
    public void DaySummaryLabels_English_KeepExistingMapping()
    {
        using var _ = UseLocale(Locale.En);

        // «Отмена» — подпись кнопки Cancel; легенда графика использует тот же ключ.
        Assert.Equal("Cancel", Loc.T("Отмена"));
        Assert.Equal("Done", Loc.T("Сделано"));
        Assert.Equal("Remaining", Loc.T("Осталось"));
    }

    [Fact]
    public void NextVisitLabel_English_TranslatesRussianSource()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("Next visit", Loc.T("Следующий визит"));
    }

    [Fact]
    public void MasterHomeZeroState_English_UsesFriendlyCopy()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("Free day", Loc.T("Свободный день"));
        Assert.Equal("Your next client will appear here", Loc.T("Здесь появится ближайший клиент"));
        Assert.Equal("All clear", Loc.T("Всё под контролем"));
        Assert.Equal(
            "No bookings need attention right now.",
            Loc.T("Сейчас нет записей, требующих внимания."));
    }

    [Fact]
    public async Task SetLocale_PersistsChoiceAndRaisesEvent()
    {
        var store = new InMemoryLocaleStore();
        var localization = new CoreLocalization(store);
        localization.Initialize();

        var raised = 0;
        localization.LocaleChanged += (_, _) => raised++;

        await localization.SetLocaleAsync(Locale.En);

        Assert.Equal(Locale.En, localization.Locale);
        Assert.Equal(Locale.En, store.Read());
        Assert.Equal(1, raised);
    }

    [Fact]
    public void Initialize_ReadsStoredLocale()
    {
        var store = new InMemoryLocaleStore(Locale.En);
        var localization = new CoreLocalization(store);

        localization.Initialize();

        Assert.Equal(Locale.En, localization.Locale);
        Assert.Equal("Search", localization.T("Поиск"));
    }

    [Fact]
    public void BarberText_English_UsesWebConventions()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("RUB 2,400", BarberText.Price(2400m));
        Assert.Equal("2 reviews", BarberText.Reviews(2));
        Assert.Equal("1 h 30 min", BarberText.Duration(90));
        Assert.Equal("8 years", BarberText.Experience(8));
        Assert.Equal("Showing 2 barbers", BarberText.ShownBarbers(2));
        Assert.Equal("Senior barber", BarberText.GradeText(Grade.SeniorBarber));
        Assert.Equal("4.8", BarberText.Rating(4.8m));
    }

    [Fact]
    public void BookingText_English_FormatsDatesAndCountdown()
    {
        using var _ = UseLocale(Locale.En);

        var moment = new DateTimeOffset(2026, 11, 15, 18, 30, 0, TimeSpan.Zero);

        Assert.Equal("Sun, 15 November at 18:30", BookingText.Moment(moment, null));
        Assert.Equal("Sun, 15 Nov", BookingText.ShortDate(DateOnly.FromDateTime(moment.UtcDateTime)));
        Assert.Equal("Awaiting confirmation", BookingText.Status(BookingStatus.Pending));
        Assert.Equal(
            "in 2 hours",
            BookingText.Countdown(moment, moment.AddHours(-2)));
    }

    [Fact]
    public void AccountText_English_FormatsRolesAndMoments()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("Administrator", AccountText.RoleText(UserRole.Admin));
        Assert.Equal("Not yet", AccountText.Never);
        Assert.Equal(
            "Sun, 15 November at 18:30",
            AccountText.Moment(
                new DateTimeOffset(2026, 11, 15, 18, 30, 0, TimeSpan.Zero),
                TimeZoneInfo.Utc,
                new DateTimeOffset(2026, 11, 18, 12, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void ReviewText_English_FormatsStatusAndDates()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("Published", ReviewText.Status(true));
        Assert.Equal("Pending review", ReviewText.Status(false));
        Assert.Equal(
            "15 November 2026",
            ReviewText.ReviewDate(
                new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero),
                TimeZoneInfo.Utc));
    }

    [Fact]
    public void SupportChatTexts_English_UseWebWording()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("Support chat", Loc.T("Чат с поддержкой"));
        Assert.Equal(
            "Describe your question — the reply will appear here.",
            Loc.T("Опишите вопрос — ответ появится здесь."));
        Assert.Equal(
            "Support never asks for your password or a code from an email. Do not send them in chat.",
            Loc.T("Поддержка никогда не просит пароль или код из письма. Не отправляйте их в чат."));
        Assert.Equal("Support", Loc.T("Поддержка"));
        Assert.Equal("You", Loc.T("Вы"));
        Assert.Equal("Awaiting support reply", Loc.T("Ожидает ответа поддержки"));
        Assert.Equal("Awaiting customer reply", Loc.T("Ожидает ответа клиента"));
        Assert.Equal("Awaiting your reply", Loc.T("Ожидает вашего ответа"));
        Assert.Equal("Closed", Loc.T("Закрыто"));
        Assert.Equal("Request history", Loc.T("История обращений"));
        Assert.Equal("Show more", Loc.T("Показать ещё"));
        Assert.Equal("No messages yet.", Loc.T("Сообщений пока нет."));
        Assert.Equal("Request not found.", Loc.T("Обращение не найдено."));
        Assert.Equal(
            "The message is too long: 2000 characters maximum.",
            Loc.T("Слишком длинное сообщение: максимум {0} символов.", 2000));
        Assert.Equal("Created 10 Dec 10:05", Loc.T("Создано {0}", "10 Dec 10:05"));
        Assert.Equal("Messages, unread: 3", Loc.T("Сообщения, непрочитанных: {0}", 3));
        Assert.Equal("Messages and support", Loc.T("Сообщения и поддержка"));
        Assert.Equal("Back to the current request", Loc.T("Вернуться к текущему обращению"));
        Assert.Equal("Start a new request", Loc.T("Начать новое обращение"));
        Assert.Equal("Sign in to open support", Loc.T("Войдите, чтобы открыть поддержку"));
    }

    [Fact]
    public void SalonClock_English_FormatsCalendarDate()
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal("Sunday, 15 November", SalonClock.FormatDate(new DateOnly(2026, 11, 15)));
        Assert.Equal(
            "Sunday, 27 December",
            SalonClock.FormatDateCapitalized(new DateOnly(2026, 12, 27)));
        Assert.Equal("15 November", SalonClock.FormatDayMonth(new DateOnly(2026, 11, 15)));
    }

    [Fact]
    public void SalonClock_CapitalizedDate_Russian_UppercasesFirstLetter()
    {
        using var _ = UseLocale(Locale.Ru);

        Assert.Equal(
            "Воскресенье, 27 декабря",
            SalonClock.FormatDateCapitalized(new DateOnly(2026, 12, 27)));
    }

    [Fact]
    public void Distance_English_UsesEnglishUnitsAndDot()
    {
        using var _ = UseLocale(Locale.En);

        // en-GB: точка в числе и английские единицы, а не «850 м».
        Assert.Equal("850 m", BarberText.Distance(0.854));
        Assert.Equal("1.2 km", BarberText.Distance(1.24));
        Assert.Equal("12 km", BarberText.Distance(12.4));
    }

    [Theory]
    [InlineData("Код-пароль", "4-digit code")]
    [InlineData(
        "Вход по коду из 4 цифр вместо пароля. Код проверяется на сервере; после трёх неудачных попыток вход по коду отключается.",
        "Sign in with a 4-digit code instead of a password. The code is checked on the server; after three failed attempts code sign-in is turned off.")]
    [InlineData(
        "Код из 4 цифр не хранится на телефоне: его проверяет сервер. После трёх неудачных попыток вход по коду отключается.",
        "The 4-digit code is not stored on this phone: the server checks it. After three failed attempts code sign-in is turned off.")]
    [InlineData(
        "Код из 4 цифр не хранится на телефоне: его проверяет сервер.",
        "The 4-digit code is not stored on this phone: the server checks it.")]
    [InlineData("Придумайте код из 4 цифр", "Choose a 4-digit code")]
    [InlineData("Повторите код", "Repeat the code")]
    [InlineData("Коды не совпадают.", "The codes do not match.")]
    [InlineData("Введите код", "Enter the code")]
    [InlineData("Неверный код.", "Incorrect code.")]
    [InlineData("Вход по коду из 4 цифр", "Sign in with a 4-digit code")]
    [InlineData("Код-пароль включён.", "The 4-digit code is on.")]
    [InlineData("Код-пароль изменён.", "The 4-digit code has been changed.")]
    [InlineData(
        "Код-пароль выключен. При следующем входе понадобится пароль.",
        "The 4-digit code is off. The next sign-in will need the password.")]
    [InlineData(
        "Не удалось включить код. Попробуйте ещё раз.",
        "Could not turn on the code. Try again.")]
    [InlineData(
        "Код-пароль отключён после трёх неудачных попыток. Войдите по паролю — включить его снова можно в «Безопасности».",
        "The 4-digit code was turned off after three failed attempts. Sign in with your password; you can turn it on again in Security.")]
    [InlineData("Сменить код", "Change the code")]
    [InlineData("Задать код", "Set the code")]
    [InlineData("Сохраняем…", "Saving…")]
    [InlineData("Стереть", "Delete")]
    [InlineData("Цифра {0}", "Digit {0}")]
    public void PinSignInStrings_English_UseWebWording(string source, string expected)
    {
        using var _ = UseLocale(Locale.En);

        Assert.Equal(expected, Loc.T(source));
    }

    [Fact]
    public void PluralKey_Attempts_IsDeclaredOnce()
    {
        // Код и биометрия делят один счётчик попыток: второй такой же ключ развёл бы их.
        var values = Enum.GetValues<PluralKey>();

        Assert.Equal(1, values.Count(value => value == PluralKey.Attempts));
    }

    private static RestoreLocale UseLocale(Locale locale)
    {
        var previous = Loc.Current;

        var localization = new CoreLocalization(
            new InMemoryLocaleStore(locale),
            initialLocale: locale);

        localization.Initialize();
        Loc.Current = localization;

        return new RestoreLocale(previous);
    }

    private sealed class RestoreLocale(ILocalization previous) : IDisposable
    {
        public void Dispose() => Loc.Current = previous;
    }
}
