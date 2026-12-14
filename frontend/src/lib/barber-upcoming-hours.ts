import type { BarberBookingSalon } from '@/lib/barber-bookings'
import type { DayOfWeek } from '@/lib/barber-profile-labels'
import {
  parseSalonWorkingHours,
  type BarberSchedule,
  type BarberScheduleSalon,
} from '@/lib/barber-schedule'
import { salonDateTimeToUtc } from '@/lib/salon-time'

/**
 * Рабочие окна барбера для краёв «Ближайших»: до и после записей.
 *
 * Записи хранятся UTC-инстантами, а недельный шаблон, исключения и часы салона —
 * локальным временем салона (`TimeOnly`). Здесь локальные границы дня переводятся
 * в UTC теми же помощниками, что и слоты, поэтому пояс браузера не участвует.
 * Отпуска, наоборот, приходят UTC-интервалами и вычитаются уже из UTC-блоков.
 */

/** UTC-интервал полуоткрытым [startAt, endAt). */
export type UtcInterval = {
  startAt: string
  endAt: string
}

/** Диапазон дат, за который загружены исключения расписания. */
export type ScheduleDateRange = {
  from: string
  to: string
}

/** Полуоткрытый интервал в миллисекундах UTC: `[start, end)`. */
export type MsInterval = {
  start: number
  end: number
}

type CalendarDate = {
  year: number
  month: number
  day: number
}

const DATE_PATTERN = /^(\d{4})-(\d{2})-(\d{2})$/
const TIME_PATTERN = /^([01]\d|2[0-3]):([0-5]\d)(?::[0-5]\d)?$/

const WEEKDAYS: readonly DayOfWeek[] = [
  'Sunday',
  'Monday',
  'Tuesday',
  'Wednesday',
  'Thursday',
  'Friday',
  'Saturday',
]

function parseCalendarDate(value: string): CalendarDate | null {
  const match = DATE_PATTERN.exec(value)

  if (match === null) {
    return null
  }

  const year = Number(match[1])
  const month = Number(match[2])
  const day = Number(match[3])
  const probe = new Date(Date.UTC(year, month - 1, day))

  if (
    probe.getUTCFullYear() !== year
    || probe.getUTCMonth() !== month - 1
    || probe.getUTCDate() !== day
  ) {
    return null
  }

  return { year, month, day }
}

/**
 * День недели календарной даты салона `YYYY-MM-DD`.
 *
 * Дата разбирается как UTC-полночь: календарный день не должен зависеть от пояса
 * браузера. Невалидная дата даёт `null`.
 */
export function weekdayOfSalonDate(date: string): DayOfWeek | null {
  const parsed = parseCalendarDate(date)

  if (parsed === null) {
    return null
  }

  const index = new Date(
    Date.UTC(parsed.year, parsed.month - 1, parsed.day)
  ).getUTCDay()

  return WEEKDAYS[index] ?? null
}

/** Минуты от полуночи; секунды не нужны — UI и контракт работают с минутами. */
function parseTimeMinutes(value: string): number | null {
  const match = TIME_PATTERN.exec(value)

  if (match === null) {
    return null
  }

  return Number(match[1]) * 60 + Number(match[2])
}

/** Минуты от полуночи → `HH:mm` для `salonDateTimeToUtc`. */
function clockFromMinutes(total: number): string {
  const hours = Math.floor(total / 60)
  const minutes = total % 60

  return `${String(hours).padStart(2, '0')}:${String(minutes).padStart(2, '0')}`
}

/**
 * Салон расписания для салона записи.
 *
 * У записи есть только имя, город и пояс, а у расписания — ещё и id. Связываем по
 * точному совпадению всех трёх полей и только при единственном совпадении: при
 * дубликате имён нельзя угадывать, какой график применить. `isPrimary` не запасной
 * ключ — это разные салоны.
 */
export function matchScheduleSalon(
  schedule: BarberSchedule | null | undefined,
  salon: BarberBookingSalon
): BarberScheduleSalon | null {
  if (schedule === null || schedule === undefined) {
    return null
  }

  const matches = schedule.salons.filter(
    (candidate) =>
      candidate.name === salon.name
      && candidate.city === salon.city
      && candidate.timeZoneId === salon.timeZoneId
  )

  return matches.length === 1 ? (matches[0] ?? null) : null
}

function isWithinRange(
  date: string,
  range: ScheduleDateRange | null | undefined
): boolean {
  if (range === null || range === undefined) {
    return true
  }

  return date >= range.from && date <= range.to
}

/**
 * Вычитает один интервал из набора полуоткрытых интервалов.
 *
 * Общий помощник для рабочих блоков и дневной ленты барбера: отпуск и чужая
 * запись вырезаются одинаково.
 */
export function subtractInterval(
  segments: readonly MsInterval[],
  removal: MsInterval
): MsInterval[] {
  const result: MsInterval[] = []

  for (const segment of segments) {
    if (removal.end <= segment.start || removal.start >= segment.end) {
      result.push(segment)
      continue
    }

    if (removal.start > segment.start) {
      result.push({
        start: segment.start,
        end: Math.min(segment.end, removal.start),
      })
    }

    if (removal.end < segment.end) {
      result.push({
        start: Math.max(segment.start, removal.end),
        end: segment.end,
      })
    }
  }

  return result
}

/**
 * Рабочие блоки барбера в салоне записи на локальную дату салона.
 *
 * `null` — день неразрешён (расписания нет, салон не сопоставлен, дата вне
 * загруженного диапазона, битые данные): вызывающий оставляет прежние окна между
 * записями. Пустой массив — день разрешён и закрыт: выходной по неделе,
 * исключению, часам салона или отпуску; краевых окон в такой день быть не должно.
 *
 * Порядок применения повторяет бэкенд: исключение полностью заменяет неделю,
 * затем результат пересекается с полной неделей часов салона (рамка), затем
 * вычитаются общие для профиля UTC-отпуска (верхняя граница не включается).
 */
export function effectiveWorkingBlocks(
  schedule: BarberSchedule | null | undefined,
  salon: BarberBookingSalon,
  date: string,
  range?: ScheduleDateRange | null
): UtcInterval[] | null {
  if (
    schedule === null
    || schedule === undefined
    || !isWithinRange(date, range)
  ) {
    return null
  }

  const weekday = weekdayOfSalonDate(date)

  if (weekday === null) {
    return null
  }

  const scheduleSalon = matchScheduleSalon(schedule, salon)

  if (scheduleSalon === null) {
    return null
  }

  const exception = scheduleSalon.exceptions.find(
    (candidate) => candidate.date === date
  )
  let baseStart: number | null
  let baseEnd: number | null

  if (exception !== undefined) {
    if (exception.isDayOff) {
      return []
    }

    baseStart = parseTimeMinutes(exception.startTime)
    baseEnd = parseTimeMinutes(exception.endTime)
  } else {
    // Недельный шаблон заполнен на семь дней; отсутствующий день — выходной.
    const day = scheduleSalon.weekly.find(
      (candidate) => candidate.dayOfWeek === weekday
    )

    if (day === undefined || day.isDayOff) {
      return []
    }

    baseStart = parseTimeMinutes(day.startTime)
    baseEnd = parseTimeMinutes(day.endTime)
  }

  if (baseStart === null || baseEnd === null) {
    return null
  }

  if (baseEnd <= baseStart) {
    return []
  }

  let startMinutes = baseStart
  let endMinutes = baseEnd
  const frame = parseSalonWorkingHours(scheduleSalon.workingHours)

  // Рамка салона действует только полной неделей: пустой или битый набор — «не задано».
  if (frame.length === 7) {
    const frameDay = frame.find((candidate) => candidate.dayOfWeek === weekday)

    if (frameDay === undefined) {
      return []
    }

    if (frameDay.isDayOff) {
      return []
    }

    const frameStart = parseTimeMinutes(frameDay.startTime)
    const frameEnd = parseTimeMinutes(frameDay.endTime)

    if (frameStart === null || frameEnd === null) {
      return null
    }

    startMinutes = Math.max(startMinutes, frameStart)
    endMinutes = Math.min(endMinutes, frameEnd)

    if (endMinutes <= startMinutes) {
      return []
    }
  }

  const startIso = salonDateTimeToUtc(
    date,
    clockFromMinutes(startMinutes),
    scheduleSalon.timeZoneId
  )
  const endIso = salonDateTimeToUtc(
    date,
    clockFromMinutes(endMinutes),
    scheduleSalon.timeZoneId
  )

  if (startIso === null || endIso === null) {
    return null
  }

  let segments: MsInterval[] = [
    { start: Date.parse(startIso), end: Date.parse(endIso) },
  ]

  if (
    !Number.isFinite(segments[0].start)
    || !Number.isFinite(segments[0].end)
    || segments[0].end <= segments[0].start
  ) {
    return []
  }

  for (const timeOff of schedule.timeOffs) {
    const offStart = Date.parse(timeOff.startAt)
    const offEnd = Date.parse(timeOff.endAt)

    if (
      !Number.isFinite(offStart)
      || !Number.isFinite(offEnd)
      || offEnd <= offStart
    ) {
      continue
    }

    segments = subtractInterval(segments, { start: offStart, end: offEnd })

    if (segments.length === 0) {
      return []
    }
  }

  segments.sort((left, right) => left.start - right.start)

  const merged: MsInterval[] = []

  for (const segment of segments) {
    const last = merged[merged.length - 1]

    if (last !== undefined && segment.start <= last.end) {
      last.end = Math.max(last.end, segment.end)
      continue
    }

    merged.push({ start: segment.start, end: segment.end })
  }

  return merged.map((segment) => ({
    startAt: new Date(segment.start).toISOString(),
    endAt: new Date(segment.end).toISOString(),
  }))
}
