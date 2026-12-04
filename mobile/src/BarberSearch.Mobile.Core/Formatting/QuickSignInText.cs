using BarberSearch.Mobile.Core.Auth.QuickSignIn;
using BarberSearch.Mobile.Core.Localization;

namespace BarberSearch.Mobile.Core.Formatting;

/// <summary>
/// Тексты быстрого входа по биометрии.
/// </summary>
/// <remarks>
/// <para>
/// Чистые функции, как у остальных форматтеров: экран не собирает предложения сам, а берёт
/// готовую строку, поэтому русский и английский варианты не расходятся между «Профилем»,
/// «Безопасностью» и системным диалогом.
/// </para>
/// <para>
/// «Осталась 1 попытка» и «Осталось 2 попытки» — две исходные строки, а не одна с подстановкой
/// числа: в русском меняется не только существительное, но и глагол, и склейка «Осталось {0}»
/// дала бы «Осталось 1 попытка».
/// </para>
/// </remarks>
public static class QuickSignInText
{
    /// <summary>
    /// Заголовок карточки на «Безопасности».
    /// </summary>
    public static string Title => Loc.T("Быстрый вход по биометрии");

    /// <summary>
    /// Описание карточки на «Безопасности».
    /// </summary>
    public static string Description => Loc.T(
        "Вход по отпечатку пальца или Face ID вместо пароля. Пароль остаётся доступен всегда.");

    /// <summary>
    /// Заголовок системного диалога.
    /// </summary>
    public static string DialogTitle => Loc.T("Быстрый вход");

    /// <summary>
    /// Описание системного диалога при включении.
    /// </summary>
    public static string EnableReason => Loc.T("Подтвердите личность, чтобы включить быстрый вход");

    /// <summary>
    /// Описание системного диалога при входе и выключении.
    /// </summary>
    public static string UnlockReason => Loc.T("Подтвердите личность, чтобы войти");

    /// <summary>
    /// Негативная кнопка системного диалога: отказ, а не ошибка.
    /// </summary>
    public static string NegativeButton => Loc.T("Войти по паролю");

    /// <summary>
    /// Сколько попыток осталось: «Осталась 1 попытка», «Осталось 2 попытки».
    /// </summary>
    /// <param name="attemptsLeft">Остаток попыток.</param>
    /// <returns>Фраза целиком.</returns>
    public static string AttemptsLeft(int attemptsLeft)
    {
        var counter = Loc.Plural(PluralKey.Attempts, attemptsLeft);

        return attemptsLeft == 1
            ? Loc.T("Осталась {0}", counter)
            : Loc.T("Осталось {0}", counter);
    }

    /// <summary>
    /// Подпись кнопки разблокировки по виду биометрии телефона.
    /// </summary>
    /// <param name="kind">Вид биометрии.</param>
    /// <returns>«Войти по Face ID», «Войти по отпечатку пальца» или «Войти по биометрии».</returns>
    public static string UnlockButton(BiometryKind kind) => kind switch
    {
        BiometryKind.Face => Loc.T("Войти по Face ID"),
        BiometryKind.Fingerprint => Loc.T("Войти по отпечатку пальца"),
        _ => Loc.T("Войти по биометрии"),
    };

    /// <summary>
    /// Почему быстрый вход сейчас недоступен.
    /// </summary>
    /// <param name="availability">Состояние платформы.</param>
    /// <returns>Объяснение или пустая строка, если всё доступно.</returns>
    public static string Unavailable(SessionKeyAvailability availability) => availability switch
    {
        SessionKeyAvailability.NoHardware => Loc.T("Быстрый вход недоступен на этом устройстве."),
        SessionKeyAvailability.NothingEnrolled => Loc.T(
            "Быстрый вход недоступен: в телефоне не добавлены отпечаток или Face ID."),
        SessionKeyAvailability.NoDeviceCredential => Loc.T(
            "Быстрый вход недоступен: в телефоне не задан код-пароль."),
        _ => string.Empty,
    };

    /// <summary>
    /// Быстрый вход включён.
    /// </summary>
    public static string Enabled => Loc.T("Быстрый вход включён.");

    /// <summary>
    /// Быстрый вход выключен человеком.
    /// </summary>
    public static string Disabled =>
        Loc.T("Быстрый вход выключен. При следующем входе понадобится пароль.");

    /// <summary>
    /// Включить не удалось: диалог отменён или ключ не создан.
    /// </summary>
    public static string EnableFailed =>
        Loc.T("Не удалось подтвердить личность. Быстрый вход не включён.");

    /// <summary>
    /// Подтвердить личность не удалось.
    /// </summary>
    public static string UnlockFailed => Loc.T("Не удалось подтвердить личность.");

    /// <summary>
    /// Подпись карточки на «Профиле».
    /// </summary>
    /// <param name="name">Имя из настроек, взятое при включении.</param>
    /// <returns>«Вы вошли как {0}».</returns>
    public static string SignedInAs(string name) => Loc.T("Вы вошли как {0}", name);

    /// <summary>
    /// Привязка уничтожена политикой трёх попыток.
    /// </summary>
    public static string Blocked => Loc.T(
        "Быстрый вход отключён после трёх неудачных попыток. Войдите по паролю — включить его снова можно в «Безопасности».");

    /// <summary>
    /// Система заблокировала биометрию после нескольких неудач.
    /// </summary>
    public static string LockedOut => Loc.T(
        "Биометрия заблокирована системой после нескольких неудач. Войдите по паролю.");

    /// <summary>
    /// Ключ мёртв: в системе появилась новая биометрия.
    /// </summary>
    public static string Invalidated => Loc.T(
        "Биометрия в телефоне изменилась, и быстрый вход больше не работает. Войдите по паролю.");

    /// <summary>
    /// Подтверждение идёт прямо сейчас.
    /// </summary>
    public static string Checking => Loc.T("Проверяем…");

    /// <summary>
    /// Заголовок карточки «быстрый вход был включён» на «Профиле».
    /// </summary>
    public static string RestoreTitle => Loc.T("Быстрый вход был включён");

    /// <summary>
    /// Предложение включить биометрию снова после выхода.
    /// </summary>
    /// <param name="kind">Вид биометрии телефона.</param>
    /// <returns>Готовая фраза для карточки «Профиля».</returns>
    public static string RestoreOffer(BiometryKind kind) => kind switch
    {
        BiometryKind.Face => Loc.T(
            "Вы включали быстрый вход по Face ID. После выхода он отключён — включите снова."),
        BiometryKind.Fingerprint => Loc.T(
            "Вы включали быстрый вход по отпечатку пальца. После выхода он отключён — включите снова."),
        _ => Loc.T(
            "Вы включали быстрый вход по биометрии. После выхода он отключён — включите снова."),
    };

    /// <summary>
    /// Кнопка предложения: включить режим снова.
    /// </summary>
    public static string RestoreAction => Loc.T("Включить");

    /// <summary>
    /// Кнопка предложения, пока идёт системный диалог.
    /// </summary>
    public static string RestoreBusy => Loc.T("Включаем…");

    /// <summary>
    /// Отказ от предложения: больше не спрашивать.
    /// </summary>
    public static string RestoreDismiss => Loc.T("Не сейчас");
}
