using System.Globalization;

namespace BarberSearch.Mobile.Core.ViewModels;

/// <summary>
/// Ближайший слот к желаемому старту — та же семантика, что у веба (<c>findNearestSlot</c>).
/// </summary>
/// <remarks>
/// <para>
/// Сравниваются абсолютные инстанты, а не строки: сервер может отдать <c>startAt</c> в другом
/// смещении, и лексикографическое сравнение соврало бы. Кандидаты — слоты не раньше цели,
/// побеждает самый ранний из них; если таких нет, берётся последний слот сетки: прошедшее
/// сервер уже вырезал, поэтому последний и есть ближайший к запрошенному времени.
/// </para>
/// <para>
/// Битый или пустой ISO не роняет подсказку: возвращается первый слот — как в вебе, где
/// <c>Date.parse</c> даёт <c>NaN</c>. Пустая сетка — <c>null</c>: выбирать нечего.
/// </para>
/// </remarks>
public static class BarberSlotNearest
{
    /// <summary>
    /// Ищет ближайший слот к абсолютному старту.
    /// </summary>
    /// <param name="slots">Сетка в порядке сервера.</param>
    /// <param name="target">Желаемый старт в UTC.</param>
    /// <returns>Ближайший слот либо <c>null</c> для пустой сетки.</returns>
    public static BarberSlotOption? Find(
        IReadOnlyList<BarberSlotOption> slots,
        DateTimeOffset target)
    {
        ArgumentNullException.ThrowIfNull(slots);

        if (slots.Count == 0)
        {
            return null;
        }

        BarberSlotOption? best = null;

        foreach (var slot in slots)
        {
            if (slot.StartAt < target)
            {
                continue;
            }

            if (best is null || slot.StartAt < best.StartAt)
            {
                best = slot;
            }
        }

        return best ?? slots[^1];
    }

    /// <summary>
    /// Ищет ближайший слот по строке ISO: битый текст не должен ронять подсказку.
    /// </summary>
    /// <param name="slots">Сетка в порядке сервера.</param>
    /// <param name="targetIso">Старт в ISO-8601; <c>null</c> или мусор — первый слот.</param>
    /// <returns>Ближайший слот либо <c>null</c> для пустой сетки.</returns>
    public static BarberSlotOption? Find(
        IReadOnlyList<BarberSlotOption> slots,
        string? targetIso)
    {
        ArgumentNullException.ThrowIfNull(slots);

        if (slots.Count == 0)
        {
            return null;
        }

        return DateTimeOffset.TryParse(
            targetIso,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out var target)
                ? Find(slots, target)
                : slots[0];
    }
}

/// <summary>
/// Подсказка после смены услуги: явно выбранный старт не попал в новую сетку.
/// </summary>
/// <remarks>
/// Отдельное состояние, а не ошибка отправки: сетка загрузилась успешно, просто прежнее
/// время не подходит новой длительности. Хранятся и инстант цели, и уже переведённые в пояс
/// салона строки: по инстанту ближайший слот пересчитывается после повторного чтения, а
/// шаблону не нужны часовые пояса.
/// </remarks>
/// <param name="TargetStartAt">Прежний старт в UTC — та же цель, что ушла в поиск.</param>
/// <param name="TargetTimeText">Прежний старт в поясе салона: «14:00».</param>
/// <param name="ServiceName">Название новой услуги.</param>
/// <param name="DurationMinutes">Длительность новой услуги: шаг новой сетки.</param>
/// <param name="Nearest">Ближайший свободный слот текущей сетки.</param>
/// <param name="NearestTimeText">Начало ближайшего слота: «14:30».</param>
public sealed record BarberSlotChangeNotice(
    DateTimeOffset TargetStartAt,
    string TargetTimeText,
    string ServiceName,
    int DurationMinutes,
    BarberSlotOption Nearest,
    string NearestTimeText);
