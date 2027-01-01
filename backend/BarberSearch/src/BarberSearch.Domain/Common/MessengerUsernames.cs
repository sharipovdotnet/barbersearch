using BarberSearch.Domain.Common.ValueObjects;
using Shared;

namespace BarberSearch.Domain.Common;

/// <summary>
/// Общее требование к профилю клиента и мастера: должно быть задано ровно одно имя
/// мессенджера — <see cref="TelegramUsername"/> или <see cref="MaxUsername"/> (не ни одного
/// и не оба).
/// </summary>
/// <remarks>
/// Требование относится только к обновлению профиля; <c>Create</c> остаётся необязательным
/// ради старых клиентов. Поэтому проверка вынесена в отдельный шаг над итоговым состоянием
/// после слияния полей, а не в фабрики агрегатов. Публичный код ошибки передаёт агрегат:
/// он входит в контракт каждого профиля.
/// </remarks>
public static class MessengerUsernames
{
    /// <summary>
    /// Возвращает ошибку валидации, если оба имени отсутствуют или заданы оба, иначе <c>null</c>.
    /// </summary>
    /// <param name="code">Публичный код ошибки агрегата.</param>
    /// <param name="telegramUsername">Итоговое имя Telegram.</param>
    /// <param name="maxUsername">Итоговое имя MAX.</param>
    public static Error? ExactlyOneError(
        string code,
        TelegramUsername? telegramUsername,
        MaxUsername? maxUsername)
    {
        var hasTelegram = telegramUsername is not null;
        var hasMax = maxUsername is not null;

        return hasTelegram == hasMax
            ? Error.Validation(code, DomainMessages.MESSENGER_USERNAME_REQUIRED)
            : null;
    }
}
