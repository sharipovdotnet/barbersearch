using BarberSearch.Mobile.Core.Localization;

namespace BarberSearch.Mobile.Core.Formatting;

/// <summary>
/// Тексты входа по 4-значному коду.
/// </summary>
/// <remarks>
/// <para>
/// Чистые функции, как у <see cref="QuickSignInText"/>: экран не собирает предложения сам, а
/// берёт готовую строку, поэтому «Профиль», «Безопасность» и страница задания кода говорят
/// одно и то же на обоих языках.
/// </para>
/// <para>
/// «Осталась 1 попытка» и «Осталось 2 попытки» — две исходные строки (<see cref="PluralKey.Attempts"/>),
/// а не одна с подстановкой числа: в русском меняется и глагол, и существительное. Формат
/// общий с биометрией, чтобы две карточки не разошлись в формулировке.
/// </para>
/// </remarks>
public static class PinSignInText
{
    /// <summary>
    /// Заголовок карточки в «Безопасности» и страницы задания кода.
    /// </summary>
    public static string Title => Loc.T("Код-пароль");

    /// <summary>
    /// Описание карточки в «Безопасности».
    /// </summary>
    public static string Description => Loc.T(
        "Вход по коду из 4 цифр вместо пароля. Код проверяется на сервере; после трёх неудачных попыток вход по коду отключается.");

    /// <summary>
    /// Объяснение на странице задания кода: где хранится код и что будет после трёх неудач.
    /// </summary>
    public static string SetupDescription => Loc.T(
        "Код из 4 цифр не хранится на телефоне: его проверяет сервер. После трёх неудачных попыток вход по коду отключается.");

    /// <summary>
    /// Первый шаг страницы задания кода.
    /// </summary>
    public static string ChooseCode => Loc.T("Придумайте код из 4 цифр");

    /// <summary>
    /// Второй шаг страницы задания кода.
    /// </summary>
    public static string RepeatCode => Loc.T("Повторите код");

    /// <summary>
    /// Введённые коды не совпали: возврат к первому шагу без запроса на сервер.
    /// </summary>
    public static string Mismatch => Loc.T("Коды не совпадают.");

    /// <summary>
    /// Подсказка ввода кода на карточке и на странице задания.
    /// </summary>
    public static string CodeHint => Loc.T("Введите код");

    /// <summary>
    /// Почему карточка просит код: подпись карточки «Профиля» и описание для чтения с экрана.
    /// </summary>
    public static string SignInReason => Loc.T("Вход по коду из 4 цифр");

    /// <summary>
    /// Неверный код и остаток из ответа сервера.
    /// </summary>
    /// <param name="attemptsLeft">
    /// Сколько попыток осталось по серверу; <c>null</c> — привязки нет и остатка не показываем.
    /// </param>
    /// <returns>«Неверный код.» или «Неверный код. Осталось 2 попытки».</returns>
    public static string WrongCode(int? attemptsLeft) =>
        attemptsLeft is int left
            ? $"{Loc.T("Неверный код.")} {AttemptsLeft(left)}"
            : Loc.T("Неверный код.");

    /// <summary>
    /// Привязка отозвана: выход, смена пароля или три неудачных кода.
    /// </summary>
    public static string Blocked => Loc.T(
        "Код-пароль отключён после трёх неудачных попыток. Войдите по паролю — включить его снова можно в «Безопасности».");

    /// <summary>
    /// Нет связи с сервером: попытка не потрачена, ввод остаётся доступным.
    /// </summary>
    public static string Network =>
        Loc.T("Нет связи с сервером. Проверьте подключение и повторите попытку.");

    /// <summary>
    /// Флуд по IP: попытка не потрачена, нужно подождать.
    /// </summary>
    public static string TooMany => Loc.T("Слишком много запросов. Подождите минуту и повторите.");

    /// <summary>
    /// Сколько попыток осталось: «Осталась 1 попытка», «Осталось 2 попытки».
    /// </summary>
    /// <param name="attemptsLeft">Остаток попыток.</param>
    /// <returns>Фраза целиком.</returns>
    public static string AttemptsLeft(int attemptsLeft) =>
        QuickSignInText.AttemptsLeft(attemptsLeft);

    /// <summary>
    /// Подпись карточки на «Профиле»: «Вы вошли как {0}».
    /// </summary>
    /// <param name="name">Имя или email из настроек, взятые при включении.</param>
    /// <returns>Подпись карточки.</returns>
    public static string SignedInAs(string name) => Loc.T("Вы вошли как {0}", name);

    /// <summary>
    /// Вход по коду включён.
    /// </summary>
    public static string Enabled => Loc.T("Код-пароль включён.");

    /// <summary>
    /// Код изменён.
    /// </summary>
    public static string Changed => Loc.T("Код-пароль изменён.");

    /// <summary>
    /// Вход по коду выключен человеком.
    /// </summary>
    public static string Disabled =>
        Loc.T("Код-пароль выключен. При следующем входе понадобится пароль.");

    /// <summary>
    /// Включить не удалось: экран возвращает <c>Switch</c> и показывает эту строку.
    /// </summary>
    public static string EnableFailed =>
        Loc.T("Не удалось включить код. Попробуйте ещё раз.");

    /// <summary>
    /// Кнопка карточки «Безопасности», когда кода ещё нет.
    /// </summary>
    public static string SetCode => Loc.T("Задать код");

    /// <summary>
    /// Кнопка карточки «Безопасности», когда код уже задан.
    /// </summary>
    public static string ChangeCode => Loc.T("Сменить код");

    /// <summary>
    /// Сохранение кода на странице задания.
    /// </summary>
    public static string Saving => Loc.T("Сохраняем…");

    /// <summary>
    /// Клавиша «стереть» на цифровой клавиатуре.
    /// </summary>
    public static string Delete => Loc.T("Стереть");

    /// <summary>
    /// Подпись цифровой клавиши для чтения с экрана.
    /// </summary>
    /// <param name="digit">Цифра от 0 до 9.</param>
    /// <returns>«Цифра 7».</returns>
    public static string Digit(int digit) => Loc.T("Цифра {0}", digit);

    /// <summary>
    /// Проверка кода идёт прямо сейчас.
    /// </summary>
    public static string Checking => Loc.T("Проверяем…");

    /// <summary>
    /// Заголовок карточки «вход по коду был включён» на «Профиле».
    /// </summary>
    public static string RestoreTitle => Loc.T("Вход по коду был включён");

    /// <summary>
    /// Предложение задать код снова после выхода: старый код отозван и не восстанавливается.
    /// </summary>
    public static string RestoreOffer => Loc.T(
        "Вы включали вход по коду. После выхода код отключён — задайте новый.");

    /// <summary>
    /// Кнопка предложения: открыть страницу задания кода.
    /// </summary>
    public static string RestoreAction => Loc.T("Задать код");
}
