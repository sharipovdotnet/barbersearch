import type {
  BarberStatistics,
  BarberStatisticsSeriesPoint,
  BarberStatisticsWeekday,
} from '@/lib/barber-statistics'
import { addUtcDays } from '@/lib/statistics-period'

const DAY_MS = 24 * 60 * 60 * 1000

/** Сколько дней в периоде включительно; в фикстуре даты всегда валидны. */
function daysBetween(from: string, to: string): number {
  return (
    Math.round(
      (Date.parse(`${to}T00:00:00Z`) - Date.parse(`${from}T00:00:00Z`)) /
        DAY_MS
    ) + 1
  )
}

/** ISO-номер дня недели: 1 — понедельник, 7 — воскресенье. */
function isoWeekday(date: string): number {
  const weekday = new Date(`${date}T00:00:00Z`).getUTCDay()

  return weekday === 0 ? 7 : weekday
}

/** Плотный дневной ряд: пустые дни — нули, как в реальном ответе. */
function daySeries(from: string, days: number): BarberStatisticsSeriesPoint[] {
  const points: BarberStatisticsSeriesPoint[] = []

  for (let index = 0; index < days; index += 1) {
    points.push({
      date: addUtcDays(from, index),
      created: index === 0 ? 3 : 0,
      completed: index === 0 ? 2 : 0,
    })
  }

  return points
}

/**
 * Недельный ряд для длинных периодов: точки — понедельники ISO-недель.
 *
 * Первая и последняя недели могут быть неполными, поэтому ряд строится от
 * понедельника недели, в которую попала начальная дата, до недели конечной даты.
 */
function weekSeries(from: string, to: string): BarberStatisticsSeriesPoint[] {
  const points: BarberStatisticsSeriesPoint[] = []
  const lastDay = Date.parse(`${to}T00:00:00Z`)
  let index = 0
  let date = addUtcDays(from, -(isoWeekday(from) - 1))

  while (Date.parse(`${date}T00:00:00Z`) <= lastDay) {
    points.push({
      date,
      created: index === 0 ? 12 : 0,
      completed: index === 0 ? 8 : 0,
    })

    index += 1
    date = addUtcDays(date, 7)
  }

  return points
}

/** Семь дней недели: визиты, число вхождений дня в период и среднее. */
function weekdayRows(
  from: string,
  days: number
): BarberStatisticsWeekday[] {
  const occurrences = [0, 0, 0, 0, 0, 0, 0]

  for (let index = 0; index < days; index += 1) {
    occurrences[isoWeekday(addUtcDays(from, index)) - 1] += 1
  }

  // Сумма визитов по дням недели — 47, как у обзора: понедельник самый загруженный.
  const visits = [9, 6, 7, 5, 9, 6, 5]

  return visits.map((value, index) => {
    const count = occurrences[index]
    const weekday = (index + 1) as BarberStatisticsWeekday['weekday']

    if (count === 0) {
      // В коротком периоде день мог не встретиться: визитов нет, среднее — `null`.
      return { weekday, visits: 0, occurrences: 0, average: null }
    }

    return {
      weekday,
      visits: value,
      occurrences: count,
      average: Math.round((value / count) * 100) / 100,
    }
  })
}

/**
 * Ответ статистики мастера для тестов: полный контракт §3 и плотный ряд под период.
 *
 * `previous` заполняется только при `withPrevious`: так тесты сравнения не путают
 * отсутствие прошлого периода с его нулями. Дневная гранулярность — при периоде
 * до 92 дней, дальше сервер отдаёт ISO-недели.
 */
export function barberStatisticsFixture(
  from = '2026-10-10',
  to = '2026-11-08',
  withPrevious = false
): BarberStatistics {
  const days = daysBetween(from, to)
  const granularity = days > 92 ? 'week' : 'day'

  return {
    period: {
      from,
      to,
      days,
      timeZone: 'Asia/Yekaterinburg',
      previous: withPrevious
        ? { from: addUtcDays(from, -days), to: addUtcDays(from, -1) }
        : null,
    },
    generatedAt: '2026-11-08T09:30:00+05:00',
    currency: 'RUB',
    overview: {
      visits: 47,
      turnover: 58400,
      averageCheck: 1242.55,
      bookingsCreated: 52,
      cancellations: 2,
      noShow: { count: 3, sample: 50, rate: 0.06 },
      previous: withPrevious
        ? {
            visits: 42,
            turnover: 54000,
            averageCheck: 1285.71,
            bookingsCreated: 46,
            cancellations: 4,
            noShow: { count: 5, sample: 47, rate: 0.106 },
          }
        : null,
    },
    series: {
      granularity,
      points:
        granularity === 'day' ? daySeries(from, days) : weekSeries(from, to),
    },
    weekdays: weekdayRows(from, days),
    clients: {
      withVisit: 41,
      new: 15,
      returning: 26,
      guestVisits: 9,
      returnRate: 0.634,
      previous: withPrevious
        ? {
            withVisit: 38,
            new: 12,
            returning: 26,
            guestVisits: 7,
            returnRate: 0.684,
          }
        : null,
    },
    services: {
      rows: [
        {
          barberServiceId: '9e800000-0000-4000-8000-000000000001',
          name: 'Стрижка',
          visits: 21,
          turnover: 26000,
        },
        {
          barberServiceId: '9e800000-0000-4000-8000-000000000003',
          name: 'Оформление бороды',
          visits: 14,
          turnover: 18200,
        },
      ],
      other: { visits: 12, turnover: 14200 },
    },
    salons: [
      {
        salonId: '9e800000-0000-4000-8000-000000000002',
        name: 'Барбершоп на Ленина',
        visits: 47,
        turnover: 58400,
      },
    ],
    quality: {
      rating: 4.8,
      reviewsCount: 26,
      newReviews: 4,
      pendingReviews: 1,
    },
    attention: {
      unclosedVisits: 3,
      oldestStartAt: '2026-11-05T14:00:00+05:00',
    },
  }
}
