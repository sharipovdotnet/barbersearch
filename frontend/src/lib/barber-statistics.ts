import { t } from '@/i18n'
import { ApiError, apiRequest } from '@/lib/api'
import { BARBER_STATISTICS_PATH } from '@/lib/barber-cabinet-path'
import { describeApiFailure } from '@/lib/errors'
import { isBarberStatistics } from '@/lib/response-guards'
import {
  addUtcDays,
  STATISTICS_MAX_DAYS,
  statisticsDays,
} from '@/lib/statistics-period'

/**
 * Статистика мастера (`GET api/v1/barber/statistics`).
 *
 * Контракт типизирован по секциям: экран не собирает KPI из массива. Доли приходят
 * числами `0..1` или `null`, когда знаменатель нулевой; деньги — числом, валюта
 * отдаётся отдельно (`RUB`). Оборот — сумма цен завершённых визитов, а не выручка:
 * платформа не принимает деньги.
 *
 * Период — локальные дни салона, обе границы включительно, максимум 366 дней.
 * Экран держит его в URL (`?from=&to=&compare=1|0`), сравнение по умолчанию
 * включено. Неверные или слишком длинные параметры заменяются дефолтом в 30 дней
 * без ошибки: сервер всё равно валидирует период, а URL — лишь подсказка формы.
 *
 * `salonId` зарезервирован контрактом, но v1 его не передаёт: экран показывает
 * все салоны мастера сразу.
 */

/** Границы периода в ISO-датах и режим сравнения с прошлым периодом. */
export type BarberStatisticsPeriod = {
  from: string
  to: string
  compare: boolean
}

/** Период в ответе: длина, пояс салона и прошлый период при `compare=true`. */
export type BarberStatisticsPeriodInfo = {
  from: string
  to: string
  days: number
  timeZone: string
  previous: { from: string; to: string } | null
}

/** Неявки: абсолютное число, знаменатель и доля (null при нулевом знаменателе). */
export type BarberStatisticsNoShow = {
  count: number
  sample: number
  rate: number | null
}

/** Показатели обзора за период; те же поля приходят в `previous`. */
export type BarberStatisticsOverviewValues = {
  visits: number
  turnover: number
  averageCheck: number | null
  bookingsCreated: number
  cancellations: number
  noShow: BarberStatisticsNoShow
}

export type BarberStatisticsOverview = BarberStatisticsOverviewValues & {
  previous: BarberStatisticsOverviewValues | null
}

/** Точка ряда: созданные записи и завершённые визиты за день/неделю. */
export type BarberStatisticsSeriesPoint = {
  date: string
  created: number
  completed: number
}

export type BarberStatisticsSeries = {
  granularity: 'day' | 'week'
  points: BarberStatisticsSeriesPoint[]
}

/** ISO-день недели: 1 — понедельник, 7 — воскресенье. */
export type BarberStatisticsWeekday = {
  weekday: 1 | 2 | 3 | 4 | 5 | 6 | 7
  visits: number
  occurrences: number
  average: number | null
}

export type BarberStatisticsClientsValues = {
  withVisit: number
  new: number
  returning: number
  guestVisits: number
  returnRate: number | null
}

export type BarberStatisticsClients = BarberStatisticsClientsValues & {
  previous: BarberStatisticsClientsValues | null
}

export type BarberStatisticsServiceRow = {
  barberServiceId: string
  name: string
  visits: number
  turnover: number
}

export type BarberStatisticsServices = {
  rows: BarberStatisticsServiceRow[]
  other: { visits: number; turnover: number } | null
}

export type BarberStatisticsSalonRow = {
  salonId: string
  name: string
  visits: number
  turnover: number
}

export type BarberStatisticsQuality = {
  rating: number | null
  reviewsCount: number
  newReviews: number
  pendingReviews: number
}

/** Снимок «требуют внимания»: не зависит от выбранного периода. */
export type BarberStatisticsAttention = {
  unclosedVisits: number
  oldestStartAt: string | null
}

export type BarberStatistics = {
  period: BarberStatisticsPeriodInfo
  generatedAt: string
  currency: string
  overview: BarberStatisticsOverview
  series: BarberStatisticsSeries
  weekdays: BarberStatisticsWeekday[]
  clients: BarberStatisticsClients
  services: BarberStatisticsServices
  salons: BarberStatisticsSalonRow[]
  quality: BarberStatisticsQuality
  attention: BarberStatisticsAttention
}

/** Дефолт экрана: последние 30 дней, включая сегодня. */
export const DEFAULT_BARBER_STATISTICS_DAYS = 30

/**
 * Сегодняшняя дата браузера в ISO-днях.
 *
 * `toISOString()` здесь не годится: он даёт UTC-сутки, а мастер выбирает даты по
 * своим локальным дням, и вечером в поясах восточнее UTC форма показала бы вчера.
 * После ответа подпись периода всё равно берётся из `period`: сервер — источник
 * истины по поясу салона.
 */
export function todayLocal(): string {
  const today = new Date()

  return [
    String(today.getFullYear()).padStart(4, '0'),
    String(today.getMonth() + 1).padStart(2, '0'),
    String(today.getDate()).padStart(2, '0'),
  ].join('-')
}

/** Дефолт: последние 30 дней, включая сегодня; сравнение включено. */
export function defaultBarberStatisticsPeriod(
  compare = true,
  today = todayLocal()
): BarberStatisticsPeriod {
  return {
    from: addUtcDays(today, -(DEFAULT_BARBER_STATISTICS_DAYS - 1)),
    to: today,
    compare,
  }
}

/**
 * Период пресета: последние `days` дней, включая сегодня.
 *
 * Сравнение — отдельный флажок, а не часть пресета: пользователь включает его
 * поверх любого периода, поэтому пресет его сохраняет, а не сбрасывает.
 */
export function barberStatisticsPresetPeriod(
  days: number,
  compare: boolean,
  today = todayLocal()
): BarberStatisticsPeriod {
  return { from: addUtcDays(today, -(days - 1)), to: today, compare }
}

/**
 * Нормализует период из полей формы.
 *
 * Пустая или кривая дата, обратный порядок и период длиннее 366 дней дают дефолт
 * в 30 дней без сообщения об ошибке: это подсказка URL и формы, а настоящую
 * валидацию всё равно делает сервер.
 */
export function resolveBarberStatisticsPeriod(
  from: string,
  to: string,
  compare: boolean,
  today = todayLocal()
): BarberStatisticsPeriod {
  const days = statisticsDays(from, to)

  if (days === null || days > STATISTICS_MAX_DAYS) {
    return defaultBarberStatisticsPeriod(compare, today)
  }

  return { from, to, compare }
}

/** Разбирает `?from=&to=&compare=1|0`; неверное — дефолт 30 дней без ошибки. */
export function parseBarberStatisticsPeriod(
  search: string,
  today = todayLocal()
): BarberStatisticsPeriod {
  const params = new URLSearchParams(search)
  const from = params.get('from') ?? ''
  const to = params.get('to') ?? ''
  const value = params.get('compare')
  // Отсутствующий `compare` включает сравнение; выключают только явные `0`/`false`.
  const compare = value !== '0' && value !== 'false'

  return resolveBarberStatisticsPeriod(from, to, compare, today)
}

/** Адрес раздела: период в query, `compare` пишется всегда (`1|0`). */
export function barberStatisticsPath(period: BarberStatisticsPeriod): string {
  const params = new URLSearchParams({
    from: period.from,
    to: period.to,
    compare: period.compare ? '1' : '0',
  })

  return `${BARBER_STATISTICS_PATH}?${params.toString()}`
}

/**
 * Читает статистику за период; `signal` отменяет запрос при смене периода.
 *
 * `compare` передаётся всегда явно (`true|false`): серверный дефолт — `false`,
 * а экран включённым сравнением не должен зависеть от чужой догадки. `salonId`
 * в v1 не передаётся.
 */
export async function fetchBarberStatistics(
  period: BarberStatisticsPeriod,
  signal?: AbortSignal
): Promise<BarberStatistics> {
  const params = new URLSearchParams({
    from: period.from,
    to: period.to,
    compare: String(period.compare),
  })

  return apiRequest<BarberStatistics>(
    `${BARBER_STATISTICS_PATH}?${params.toString()}`,
    { signal },
    { validate: isBarberStatistics }
  )
}

/**
 * Пустой период по §4.2: ни визитов, ни созданных записей, ни отмен, ни клиентов.
 *
 * Период, где есть только будущие созданные записи, пустым **не** считается:
 * `bookingsCreated` уже больше нуля, и плитки показывают честные нули с подсказкой
 * «Завершённых визитов пока нет».
 */
export function isEmptyBarberStatistics(statistics: BarberStatistics): boolean {
  const { overview, clients } = statistics

  return (
    overview.visits === 0
    && overview.bookingsCreated === 0
    && overview.cancellations === 0
    && clients.withVisit === 0
  )
}

/**
 * Русские ключи дней недели: литералы словаря, вывод — только через `t()`.
 *
 * Ключи начинаются с понедельника, как ISO: сервер нумерует дни 1..7.
 */
export const WEEKDAY_KEYS: Record<BarberStatisticsWeekday['weekday'], string> = {
  1: 'Пн',
  2: 'Вт',
  3: 'Ср',
  4: 'Чт',
  5: 'Пт',
  6: 'Сб',
  7: 'Вс',
}

/** «Пн» / «Mon»: подпись дня недели для бара и таблицы. */
export function weekdayLabel(
  weekday: BarberStatisticsWeekday['weekday']
): string {
  return t(WEEKDAY_KEYS[weekday])
}

/**
 * Русский текст ошибки статистики: `403` — роль, `429` — частота, `400` — период.
 *
 * Английский `detail` не показывается: неизвестный сбой уходит в запасной текст.
 */
export function describeBarberStatisticsError(
  cause: unknown,
  fallback: string
): string {
  if (!(cause instanceof ApiError)) {
    return t(fallback)
  }

  if (cause.status === 403 || cause.hasCode('auth.forbidden')) {
    return t('Раздел доступен только мастеру.')
  }

  if (cause.status === 429) {
    return t('Слишком много запросов. Подождите минуту и повторите.')
  }

  if (cause.status === 400 || cause.hasCode('barber.statistics.period')) {
    return t('Проверьте период: максимум — 366 дней.')
  }

  return describeApiFailure(cause, fallback)
}
