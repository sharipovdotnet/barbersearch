import type { BarberBooking } from '@/lib/barber-bookings'
import {
  compareBookings,
  findBookingGaps,
  type BookingGap,
} from '@/lib/barber-day'
import { salonDateFromInstant } from '@/lib/salon-time'

/**
 * Группировка «Ближайших» по календарным дням салона.
 *
 * День считается в поясе салона (`salon.timeZoneId`), а не браузера: барбер может
 * открыть кабинет из другого пояса, а запись всё равно относится к дню салона.
 * Порядок переданных строк сохраняется: новая группа начинается там, где меняется
 * день или пояс салона. Кабинет передаёт строки уже в защищённом порядке.
 */

export type UpcomingDayGroup = {
  /**
   * Ключ группы: пояс и дата — один день в разных поясах не склеивается.
   * Повторная группа того же дня после другого пояса получает суффикс `#N`,
   * чтобы ключ оставался уникальным для React.
   */
  key: string
  /** Календарная дата `YYYY-MM-DD` в поясе салона. */
  date: string
  /** Пояс салона, в котором посчитан день. */
  timeZoneId: string
  /** Записи дня в переданном порядке. */
  items: BarberBooking[]
}

/** Окно «Ближайших»: между соседними записями текущей страницы. */
export type UpcomingGap = BookingGap & {
  /** Календарная дата следующей записи в поясе её салона. */
  date: string
}

/**
 * Защитный порядок строк: по началу, затем по `id`.
 *
 * Сервер уже сортирует список, но локально перенесённая или изменённая строка не
 * должна оставаться на старом месте — от порядка зависят и группы, и окна.
 */
export function sortUpcomingBookings(
  bookings: readonly BarberBooking[]
): BarberBooking[] {
  return bookings.toSorted(compareBookings)
}

/**
 * Свободные окна «Ближайших» по текущей странице.
 *
 * Считаются глобально по всем строкам страницы в абсолютном времени: соседние
 * записи из разных салонов тоже образуют окно. Привязка — к следующей записи
 * (`nextId`), поэтому окно рисуется в её группе. Окно не пересекает календарный
 * день салона следующей записи, не показывается после её конца и до первой строки
 * страницы; окна между страницами не угадываются.
 */
export function findUpcomingGaps(
  bookings: readonly BarberBooking[],
  now: number
): UpcomingGap[] {
  const byId = new Map(bookings.map((booking) => [booking.id, booking]))
  const gaps: UpcomingGap[] = []

  for (const gap of findBookingGaps(bookings)) {
    const next = byId.get(gap.nextId)

    if (next === undefined) {
      continue
    }

    const timeZoneId = next.salon.timeZoneId
    const date = salonDayKey(next.startAt, timeZoneId)

    if (
      salonDayKey(gap.startAt, timeZoneId) !== date ||
      salonDayKey(gap.endAt, timeZoneId) !== date
    ) {
      continue
    }

    if (Date.parse(gap.endAt) <= now) {
      continue
    }

    gaps.push({ ...gap, date })
  }

  return gaps
}

/**
 * Календарный день момента в поясе салона.
 *
 * `salonDateFromInstant` уже считает `YYYY-MM-DD` через `Intl` с `timeZone`, а для
 * неизвестного пояса не роняет экран. Обёртка оставляет группировке один словарь
 * дат — тот же, что у импорта и слотов.
 */
export function salonDayKey(iso: string, timeZoneId: string): string {
  return salonDateFromInstant(iso, timeZoneId)
}

/**
 * Длительность визита в минутах.
 *
 * `formatDuration` ждёт положительное число; кривые даты дают `0`, и время в
 * строке просто не показывается.
 */
export function bookingDurationMinutes(booking: BarberBooking): number {
  const minutes = Math.round(
    (Date.parse(booking.endAt) - Date.parse(booking.startAt)) / 60_000
  )

  return Number.isFinite(minutes) && minutes > 0 ? minutes : 0
}

/**
 * Раскладывает записи по дням, не меняя порядок строк.
 *
 * Группы идут в порядке первого появления дня во входном списке. Если один и тот же
 * день встретился повторно после другого пояса, он станет отдельной группой: строки
 * остаются ровно в переданном порядке, а не переставляются ради склейки заголовков.
 */
export function groupUpcomingByDay(
  bookings: readonly BarberBooking[]
): UpcomingDayGroup[] {
  const groups: UpcomingDayGroup[] = []
  const occurrences = new Map<string, number>()
  let current: UpcomingDayGroup | null = null

  for (const booking of bookings) {
    const timeZoneId = booking.salon.timeZoneId
    const date = salonDayKey(booking.startAt, timeZoneId)
    const base = `${timeZoneId}|${date}`

    if (
      current === null ||
      current.timeZoneId !== timeZoneId ||
      current.date !== date
    ) {
      const occurrence = occurrences.get(base) ?? 0

      occurrences.set(base, occurrence + 1)
      current = {
        key: occurrence === 0 ? base : `${base}#${occurrence}`,
        date,
        timeZoneId,
        items: [],
      }
      groups.push(current)
    }

    current.items.push(booking)
  }

  return groups
}
