import type { BarberBooking } from '@/lib/barber-bookings'
import { isActiveBooking } from '@/lib/booking-status'

/**
 * Лента дня кабинета барбера.
 *
 * Отдельного эндпоинта «день» нет: сервер уже сортирует так, что сегодняшние
 * строки всегда первые в обоих скоупах (`upcoming` — по возрастанию, `past` — по
 * убыванию). Поэтому день собирается из первых страниц двух списков и фильтра по
 * календарной дате браузера — здесь, чистыми функциями, без запросов.
 *
 * Пояс: дата дня — в поясе браузера (барбер смотрит свой телефон), а время строки
 * остаётся в поясе салона и форматируется уже в компоненте.
 */

/** Минимальное окно, которое стоит показывать: меньше — визуальный шум. */
export const MIN_VISIBLE_GAP_MINUTES = 20

export type DayGap = {
  /** ISO, начало свободного времени. */
  startAt: string
  /** ISO, конец свободного времени. */
  endAt: string
  minutes: number
}

/** Окно между соседними записями вместе с id следующей записи. */
export type BookingGap = DayGap & {
  /** id записи, которая начинается сразу после окна. */
  nextId: string
}

// `en-CA` отдаёт `YYYY-MM-DD`, а без `timeZone` формат работает в поясе браузера —
// ровно том, в котором барбер читает «сегодня».
const localDayFormatter = new Intl.DateTimeFormat('en-CA', {
  year: 'numeric',
  month: '2-digit',
  day: '2-digit',
})

function localDayKey(value: number | string): string {
  const date = typeof value === 'number' ? new Date(value) : new Date(value)

  return localDayFormatter.format(date)
}

/** `YYYY-MM-DD` — календарная дата момента в поясе браузера. */
export function localDateKey(now: number): string {
  return localDayKey(now)
}

/** Одна календарная дата в поясе браузера. */
export function isSameLocalDay(iso: string, now: number): boolean {
  return localDayKey(iso) === localDayKey(now)
}

/**
 * Порядок ленты: строго по началу, одинаковое начало — по `id`.
 *
 * `Array.prototype.sort` стабилен, но порядок источника у двух списков разный,
 * поэтому `id` нужен как явный вторичный ключ.
 */
export function compareBookings(
  left: BarberBooking,
  right: BarberBooking
): number {
  const difference = Date.parse(left.startAt) - Date.parse(right.startAt)

  if (difference !== 0) {
    return difference
  }

  return left.id < right.id ? -1 : left.id > right.id ? 1 : 0
}

/**
 * Слияние двух списков в один день: фильтр, дедупликация по `id`, сортировка.
 *
 * Возвращает **весь** сегодняшний день, включая `Completed`/`Cancelled`/`NoShow`:
 * видимые строки отбирает `selectDayFeedBookings`, а окна считаются по всему дню.
 *
 * Входные массивы не мутируются. При одинаковом `id` выигрывает строка из
 * `upcoming`: статус в ней свежее — терминальные строки живут только в `past`.
 */
export function mergeDayBookings(
  upcoming: readonly BarberBooking[],
  past: readonly BarberBooking[],
  now: number
): BarberBooking[] {
  const byId = new Map<string, BarberBooking>()

  for (const booking of past) {
    if (isSameLocalDay(booking.startAt, now)) {
      byId.set(booking.id, booking)
    }
  }

  for (const booking of upcoming) {
    if (isSameLocalDay(booking.startAt, now)) {
      byId.set(booking.id, booking)
    }
  }

  return [...byId.values()].sort(compareBookings)
}

/**
 * Строки ленты «Сегодня»: только живые брони.
 * Завершённые, отменённые и неявки остаются в «Истории».
 *
 * `upcomingIds` — `id` строк, которые сервер ещё отдаёт в скоупе `upcoming`.
 * С серверной паузой в 10 минут после конца визита активная бронь (статус не
 * меняется) сначала живёт в `upcoming`, а потом переезжает в `past`. Поэтому
 * `Pending`/`Confirmed` из одного лишь `past` в «Сегодня» не показываем: визит уже
 * прошёл, и мастер увидит его в «Истории». Без набора фильтр прежний.
 */
export function selectDayFeedBookings(
  bookings: readonly BarberBooking[],
  upcomingIds?: ReadonlySet<string>
): BarberBooking[] {
  return bookings.filter(
    (booking) =>
      isActiveBooking(booking.status) &&
      (upcomingIds === undefined || upcomingIds.has(booking.id))
  )
}

/**
 * Видимые строки дня из двух сырых скоупов.
 *
 * Слияние по дате плюс отбор живых строк, которые сервер всё ещё держит в
 * `upcoming`. После 10-минутной паузы активная бронь остаётся только в `past` и
 * уходит из «Сегодня», но не теряется — она ждёт в «Истории».
 */
export function selectVisibleDayBookings(
  upcoming: readonly BarberBooking[],
  past: readonly BarberBooking[],
  now: number
): BarberBooking[] {
  const upcomingIds = new Set(upcoming.map((booking) => booking.id))

  return selectDayFeedBookings(
    mergeDayBookings(upcoming, past, now),
    upcomingIds
  )
}

/**
 * Окна между соседними записями.
 *
 * Вызывается со всем днём, включая скрытые терминальные строки: визит, который
 * только что завершили, расчищает время до следующего клиента. Видимые окна
 * отбирает вызывающий — по концу окна, совпадающему с началом видимой строки.
 *
 * Границы дня окнами не считаются: рабочие часы требуют расписания по каждому
 * салону; края рабочего дня и исключения считает дневной слой
 * (`findDayWindows` в `lib/barber-upcoming.ts`). Пересечение (одна запись внутри
 * другой) и микроокно меньше `MIN_VISIBLE_GAP_MINUTES` окном не являются.
 */
export function findBookingGaps(
  bookings: readonly BarberBooking[]
): BookingGap[] {
  const ordered = bookings.toSorted(compareBookings)
  const gaps: BookingGap[] = []

  for (let index = 1; index < ordered.length; index += 1) {
    const previous = ordered[index - 1]
    const next = ordered[index]
    const minutes = Math.round(
      (Date.parse(next.startAt) - Date.parse(previous.endAt)) / 60_000
    )

    if (minutes < MIN_VISIBLE_GAP_MINUTES) {
      continue
    }

    gaps.push({
      startAt: previous.endAt,
      endAt: next.startAt,
      minutes,
      nextId: next.id,
    })
  }

  return gaps
}

/** Окна между соседними записями — без привязки к следующей строке. */
export function findDayGaps(bookings: readonly BarberBooking[]): DayGap[] {
  return findBookingGaps(bookings).map((gap) => ({
    startAt: gap.startAt,
    endAt: gap.endAt,
    minutes: gap.minutes,
  }))
}

/**
 * Ближайшая живая запись, которая ещё не закончилась.
 *
 * Завершённая, отменённая запись и неявка «следующим клиентом» не считаются, даже
 * если их `endAt` ещё впереди: фильтр статуса здесь — защита для вызывающих,
 * которые передают сырой день. Идущий визит подходит: его `endAt` ещё впереди.
 */
export function findNextBooking(
  bookings: readonly BarberBooking[],
  now: number
): BarberBooking | null {
  const ordered = bookings.toSorted(compareBookings)

  for (const booking of ordered) {
    if (isActiveBooking(booking.status) && Date.parse(booking.endAt) > now) {
      return booking
    }
  }

  return null
}
