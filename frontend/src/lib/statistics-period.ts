import { getLocale, localeTag } from '@/i18n'

/**
 * Общие помощники периода статистики: границы, длина и подписи дат.
 *
 * Модуль не знает про админскую или кабинетную статистику: экран передаёт
 * `{ from, to }`, поэтому подходит обоим разделам. Даты — UTC-сутки, обе границы
 * включительно; `addUtcDays` меняет календарный день, поэтому переход на летнее
 * время длину периода не затрагивает.
 */

/** Предел периода: год включительно. */
export const STATISTICS_MAX_DAYS = 366

/** Пресеты периода: ровно столько дней, включая сегодня. */
export const STATISTICS_PRESETS = [
  { days: 7, label: '7 дней' },
  { days: 30, label: '30 дней' },
  { days: 90, label: '90 дней' },
  { days: 365, label: 'Год' },
] as const

const DAY_MS = 24 * 60 * 60 * 1000
const ISO_DAY = /^\d{4}-\d{2}-\d{2}$/

/**
 * Форматтеры дат периода кэшируются отдельно для каждого языка: месяц в подписи
 * оси времени и диапазона — часть интерфейса, а не данные из API.
 */
const dayMonthFormatters = new Map<string, Intl.DateTimeFormat>()
const dayMonthYearFormatters = new Map<string, Intl.DateTimeFormat>()

function dayMonthFormatter(): Intl.DateTimeFormat {
  const tag = localeTag(getLocale())
  const cached = dayMonthFormatters.get(tag)

  if (cached) {
    return cached
  }

  const created = new Intl.DateTimeFormat(tag, {
    day: 'numeric',
    month: 'short',
    timeZone: 'UTC',
  })

  dayMonthFormatters.set(tag, created)

  return created
}

function dayMonthYearFormatter(): Intl.DateTimeFormat {
  const tag = localeTag(getLocale())
  const cached = dayMonthYearFormatters.get(tag)

  if (cached) {
    return cached
  }

  const created = new Intl.DateTimeFormat(tag, {
    day: 'numeric',
    month: 'short',
    year: 'numeric',
    timeZone: 'UTC',
  })

  dayMonthYearFormatters.set(tag, created)

  return created
}

function parseDay(date: string): Date {
  return new Date(`${date}T00:00:00Z`)
}

/** ISO-день `yyyy-MM-dd` и существующая календарная дата. */
export function isStatisticsDay(value: string): boolean {
  if (!ISO_DAY.test(value)) {
    return false
  }

  return parseDay(value).toISOString().slice(0, 10) === value
}

/** Сколько дней в периоде, включая обе границы; `null` для кривых дат. */
export function statisticsDays(from: string, to: string): number | null {
  if (!isStatisticsDay(from) || !isStatisticsDay(to)) {
    return null
  }

  const days = Math.round((parseDay(to).getTime() - parseDay(from).getTime()) / DAY_MS) + 1

  return days < 1 ? null : days
}

/** Сдвиг даты на дни в UTC. */
export function addUtcDays(date: string, days: number): string {
  const value = parseDay(date)

  value.setUTCDate(value.getUTCDate() + days)

  return value.toISOString().slice(0, 10)
}

function withoutYearSuffix(value: string): string {
  return value.replace(/\s*г\.$/, '')
}

/** «10 окт. — 8 нояб. 2026» — подпись строки периода. */
export function formatStatisticsRange(period: { from: string; to: string }): string {
  const from = parseDay(period.from)
  const to = parseDay(period.to)
  const sameYear = from.getUTCFullYear() === to.getUTCFullYear()

  const left = sameYear
    ? dayMonthFormatter().format(from)
    : withoutYearSuffix(dayMonthYearFormatter().format(from))
  const right = withoutYearSuffix(dayMonthYearFormatter().format(to))

  return `${left} — ${right}`
}

/** «10 окт.» — подпись оси времени. */
export function formatStatisticsDay(value: string): string {
  return dayMonthFormatter().format(parseDay(value))
}
