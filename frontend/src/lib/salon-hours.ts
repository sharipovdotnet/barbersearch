import { t } from '@/i18n'
import type { DayOfWeek } from '@/lib/barber-profile-labels'
import {
  DEFAULT_END_TIME,
  DEFAULT_START_TIME,
  toTimeInputValue,
  WEEK_ORDER,
  weekdayTemplate,
  type BarberScheduleDay,
} from '@/lib/barber-schedule'

/**
 * Подписи часов работы салона.
 *
 * Функции чистые: их использует и рамка в редакторе недели, и будущий экран
 * владельца. Рамка существует только при полной неделе, поэтому неполный список
 * даёт пустую строку, а не обрезанное «пн–ср».
 */

/** Короткая подпись дня для строки рамки: `Monday` → «пн». */
function dayShortLabel(dayOfWeek: DayOfWeek): string {
  switch (dayOfWeek) {
    case 'Monday':
      return t('пн')
    case 'Tuesday':
      return t('вт')
    case 'Wednesday':
      return t('ср')
    case 'Thursday':
      return t('чт')
    case 'Friday':
      return t('пт')
    case 'Saturday':
      return t('сб')
    case 'Sunday':
      return t('вс')
  }
}

/** «пн» для одного дня и «пн–пт» для непрерывного отрезка. */
function formatDayRange(days: readonly DayOfWeek[]): string {
  const first = days[0]
  const last = days[days.length - 1]

  return first === last
    ? dayShortLabel(first)
    : `${dayShortLabel(first)}–${dayShortLabel(last)}`
}

/** Дни можно свернуть, только если у них совпадают выходной и оба времени. */
function hasSameHours(
  left: BarberScheduleDay,
  right: BarberScheduleDay
): boolean {
  return (
    left.isDayOff === right.isDayOff
    && left.startTime === right.startTime
    && left.endTime === right.endTime
  )
}

/** Одна группа: «пн–пт 10:00–20:00» или «вс — закрыт». */
function formatGroup(
  days: readonly DayOfWeek[],
  day: BarberScheduleDay
): string {
  const range = formatDayRange(days)

  return day.isDayOff
    ? `${range} — ${t('закрыт')}`
    : `${range} ${toTimeInputValue(day.startTime)}–${toTimeInputValue(day.endTime)}`
}

/**
 * Часы салона одной строкой со свёрнутыми подряд идущими днями.
 *
 * `пн–пт 10:00–20:00, сб 11:00–18:00, вс — закрыт`. Пустой или неполный список —
 * пустая строка: частичная неделя не рамка.
 */
export function formatSalonHours(hours: readonly BarberScheduleDay[]): string {
  if (hours.length !== WEEK_ORDER.length) {
    return ''
  }

  const byDay = new Map<DayOfWeek, BarberScheduleDay>()

  for (const day of hours) {
    byDay.set(day.dayOfWeek, day)
  }

  if (byDay.size !== WEEK_ORDER.length) {
    return ''
  }

  const groups: string[] = []
  let index = 0

  while (index < WEEK_ORDER.length) {
    const first = byDay.get(WEEK_ORDER[index])

    if (first === undefined) {
      return ''
    }

    let end = index + 1

    while (end < WEEK_ORDER.length) {
      const next = byDay.get(WEEK_ORDER[end])

      if (next === undefined || !hasSameHours(first, next)) {
        break
      }

      end += 1
    }

    groups.push(formatGroup(WEEK_ORDER.slice(index, end), first))
    index = end
  }

  return groups.join(', ')
}

/** Список дней для объявления: `вт, пт`. Дубликаты убираются, порядок — недельный. */
export function formatSalonDayList(days: readonly DayOfWeek[]): string {
  const selected = new Set(days)

  return WEEK_ORDER.filter((dayOfWeek) => selected.has(dayOfWeek))
    .map(dayShortLabel)
    .join(', ')
}

/** Строка формы часов салона: значения `time`-инпутов в `HH:mm`. */
export type SalonHoursFormValues = {
  dayOfWeek: DayOfWeek
  isDayOff: boolean
  /** `HH:mm`, как у `<input type="time">`; в API уходит `HH:mm:ss`. */
  startTime: string
  endTime: string
}

const DEFAULT_START_INPUT = toTimeInputValue(DEFAULT_START_TIME)
const DEFAULT_END_INPUT = toTimeInputValue(DEFAULT_END_TIME)

/** Полная неделя — единственная форма, которая образует рамку. */
function isFullWeek(hours: readonly BarberScheduleDay[]): boolean {
  if (hours.length !== WEEK_ORDER.length) {
    return false
  }

  return new Set(hours.map((day) => day.dayOfWeek)).size === WEEK_ORDER.length
}

/**
 * Часы салона из API в значения формы.
 *
 * Полная неделя сохраняется день в день; пустой или неполный список — «часы ещё
 * не заданы», и форма начинается с будней 10:00–20:00. Выходной получает
 * осмысленные 10:00–20:00: если владелец включит день обратно, поля не начнутся
 * с невалидных `00:00`.
 */
export function salonHoursFromApi(
  hours: readonly BarberScheduleDay[]
): SalonHoursFormValues[] {
  const source = isFullWeek(hours) ? hours : weekdayTemplate()
  const byDay = new Map(source.map((day) => [day.dayOfWeek, day] as const))

  return WEEK_ORDER.map((dayOfWeek) => {
    const day = byDay.get(dayOfWeek)

    if (day === undefined || day.isDayOff) {
      return {
        dayOfWeek,
        isDayOff: true,
        startTime: DEFAULT_START_INPUT,
        endTime: DEFAULT_END_INPUT,
      }
    }

    return {
      dayOfWeek,
      isDayOff: false,
      startTime: toTimeInputValue(day.startTime),
      endTime: toTimeInputValue(day.endTime),
    }
  })
}

/**
 * Ошибки формы часов: у рабочего дня конец обязан быть позже начала.
 *
 * Выходной не проверяется — его время не используется. Сравнение строковое:
 * значения приходят из `time`-инпутов в `HH:mm`, где лексикографический порядок
 * совпадает с хронологическим.
 */
export function validateSalonHours(
  values: readonly SalonHoursFormValues[]
): Partial<Record<DayOfWeek, string>> {
  const errors: Partial<Record<DayOfWeek, string>> = {}

  for (const value of values) {
    if (value.isDayOff) {
      continue
    }

    if (value.endTime <= value.startTime) {
      errors[value.dayOfWeek] = t('Конец должен быть позже начала.')
    }
  }

  return errors
}

/**
 * Дни, в которые график мастера выходит за часы салона.
 *
 * Правило то же, что у серверного `SalonHoursGuard`: касание границ — норма,
 * выходной салона при рабочем дне мастера — нарушение, выходной мастера — нет.
 * Рамку образует только полная неделя: неполный список часов не ограничивает
 * никого. Результат — в порядке недели, понедельник первый.
 */
export function findOutsideDays(
  barberDays: readonly BarberScheduleDay[],
  salonHours: readonly BarberScheduleDay[]
): DayOfWeek[] {
  if (!isFullWeek(salonHours)) {
    return []
  }

  const salonByDay = new Map(
    salonHours.map((day) => [day.dayOfWeek, day] as const)
  )
  const barberByDay = new Map(
    barberDays.map((day) => [day.dayOfWeek, day] as const)
  )
  const outside: DayOfWeek[] = []

  for (const dayOfWeek of WEEK_ORDER) {
    const barberDay = barberByDay.get(dayOfWeek)
    const salonDay = salonByDay.get(dayOfWeek)

    if (
      barberDay === undefined ||
      barberDay.isDayOff ||
      salonDay === undefined
    ) {
      continue
    }

    if (salonDay.isDayOff) {
      outside.push(dayOfWeek)
      continue
    }

    const startsEarly =
      toTimeInputValue(barberDay.startTime) <
      toTimeInputValue(salonDay.startTime)
    const endsLate =
      toTimeInputValue(barberDay.endTime) > toTimeInputValue(salonDay.endTime)

    if (startsEarly || endsLate) {
      outside.push(dayOfWeek)
    }
  }

  return outside
}
