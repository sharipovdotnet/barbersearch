namespace BarberSearch.Mobile.Core.Offline;

/// <summary>
/// Вид операции outbox — что именно нужно повторить на сервере.
/// </summary>
/// <remarks>
/// Значения пишутся в базу именами перечисления: строковое представление — часть схемы
/// <c>offline-outbox.db</c> и формата очереди. Новый вид без миграции схемы читается как
/// неизвестный и не отправляется.
/// </remarks>
public enum OutboxOperationKind
{
    /// <summary>Добавить или убрать мастера из избранного.</summary>
    FavoriteSet = 1,

    /// <summary>Отменить запись клиента.</summary>
    BookingCancel = 2,

    /// <summary>Создать отзыв о завершённом визите.</summary>
    ReviewCreate = 3,

    /// <summary>Изменить оценку и текст отзыва.</summary>
    ReviewUpdate = 4,

    /// <summary>Удалить отзыв.</summary>
    ReviewDelete = 5,

    /// <summary>Отправить сообщение в обращение поддержки.</summary>
    SupportMessageSend = 6,

    /// <summary>Создать обращение поддержки с первым сообщением.</summary>
    SupportRequestCreate = 7,

    /// <summary>Сохранить имя, фамилию и телефон профиля.</summary>
    ProfileUpdate = 8,

    /// <summary>Создать запись клиента после подтверждения сервером.</summary>
    CreateBooking = 9,

    /// <summary>Перенести запись клиента после подтверждения сервером.</summary>
    RescheduleBooking = 10,
}
