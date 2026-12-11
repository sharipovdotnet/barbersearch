import { http, HttpResponse } from 'msw'
import { afterEach, describe, expect, it, vi } from 'vitest'

import { ApiError } from '@/lib/api'
import {
  barberStatisticsPath,
  barberStatisticsPresetPeriod,
  DEFAULT_BARBER_STATISTICS_DAYS,
  defaultBarberStatisticsPeriod,
  describeBarberStatisticsError,
  fetchBarberStatistics,
  isEmptyBarberStatistics,
  parseBarberStatisticsPeriod,
  resolveBarberStatisticsPeriod,
  todayLocal,
  weekdayLabel,
  type BarberStatistics,
  type BarberStatisticsPeriod,
} from '@/lib/barber-statistics'
import { isBarberStatistics } from '@/lib/response-guards'
import { barberStatisticsFixture } from '@/test/barber-statistics'
import { problemDetails } from '@/test/msw/handlers'
import { server } from '@/test/msw/server'

const PERIOD: BarberStatisticsPeriod = {
  from: '2026-10-10',
  to: '2026-11-08',
  compare: false,
}

const TODAY = '2026-12-11'

describe('barber-statistics, период', () => {
  afterEach(() => {
    vi.useRealTimers()
  })

  it('берёт локальную дату браузера, а не UTC-срез', () => {
    vi.useFakeTimers({ toFake: ['Date'] })

    // Локальная полночь: в поясах восточнее UTC `toISOString()` дал бы вчера.
    vi.setSystemTime(new Date(2026, 11, 11, 0, 0, 0))
    expect(todayLocal()).toBe('2026-12-11')

    vi.setSystemTime(new Date(2026, 11, 11, 23, 59, 59))
    expect(todayLocal()).toBe('2026-12-11')

    // Месяц и день дополняются нулями до ISO-вида.
    vi.setSystemTime(new Date(2026, 0, 5, 12, 0, 0))
    expect(todayLocal()).toBe('2026-01-05')
  })

  it('строит дефолт и пресеты включительно, сохраняя сравнение', () => {
    expect(DEFAULT_BARBER_STATISTICS_DAYS).toBe(30)

    expect(defaultBarberStatisticsPeriod(true, TODAY)).toEqual({
      from: '2026-11-12',
      to: '2026-12-11',
      compare: true,
    })
    expect(defaultBarberStatisticsPeriod(false, TODAY)).toEqual({
      from: '2026-11-12',
      to: '2026-12-11',
      compare: false,
    })

    expect(barberStatisticsPresetPeriod(7, true, TODAY)).toEqual({
      from: '2026-12-05',
      to: '2026-12-11',
      compare: true,
    })
    expect(barberStatisticsPresetPeriod(7, false, TODAY)).toEqual({
      from: '2026-12-05',
      to: '2026-12-11',
      compare: false,
    })
    expect(barberStatisticsPresetPeriod(365, true, TODAY)).toEqual({
      from: '2025-12-12',
      to: '2026-12-11',
      compare: true,
    })
  })

  it('использует todayLocal() по умолчанию', () => {
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(new Date(2026, 11, 11, 10, 0, 0))

    expect(defaultBarberStatisticsPeriod()).toEqual({
      from: '2026-11-12',
      to: '2026-12-11',
      compare: true,
    })
  })

  it('нормализует кривые, обратные и слишком длинные периоды без ошибки', () => {
    expect(
      resolveBarberStatisticsPeriod('2026-11-01', '2026-11-30', true, TODAY)
    ).toEqual({ from: '2026-11-01', to: '2026-11-30', compare: true })

    // Ровно 366 дней включительно — допустимый предел.
    expect(
      resolveBarberStatisticsPeriod('2025-12-11', '2026-12-11', true, TODAY)
    ).toEqual({ from: '2025-12-11', to: '2026-12-11', compare: true })

    expect(
      resolveBarberStatisticsPeriod('2025-12-10', '2026-12-11', true, TODAY)
    ).toEqual({ from: '2026-11-12', to: '2026-12-11', compare: true })

    expect(
      resolveBarberStatisticsPeriod('кривая', '2026-12-11', false, TODAY)
    ).toEqual({ from: '2026-11-12', to: '2026-12-11', compare: false })

    expect(
      resolveBarberStatisticsPeriod('2026-12-11', '2026-12-01', false, TODAY)
    ).toEqual({ from: '2026-11-12', to: '2026-12-11', compare: false })

    // Невалидный календарный день (30 февраля) — тоже дефолт.
    expect(
      resolveBarberStatisticsPeriod('2026-02-30', '2026-03-10', true, TODAY)
    ).toEqual({ from: '2026-11-12', to: '2026-12-11', compare: true })
  })

  it('разбирает compare=1|0 и включает сравнение по умолчанию', () => {
    expect(
      parseBarberStatisticsPeriod(
        '?from=2026-11-01&to=2026-11-30&compare=1',
        TODAY
      )
    ).toEqual({ from: '2026-11-01', to: '2026-11-30', compare: true })
    expect(
      parseBarberStatisticsPeriod(
        '?from=2026-11-01&to=2026-11-30&compare=0',
        TODAY
      )
    ).toEqual({ from: '2026-11-01', to: '2026-11-30', compare: false })
    expect(
      parseBarberStatisticsPeriod(
        '?from=2026-11-01&to=2026-11-30&compare=true',
        TODAY
      )
    ).toEqual({ from: '2026-11-01', to: '2026-11-30', compare: true })
    expect(
      parseBarberStatisticsPeriod(
        '?from=2026-11-01&to=2026-11-30&compare=false',
        TODAY
      )
    ).toEqual({ from: '2026-11-01', to: '2026-11-30', compare: false })

    // Отсутствующий флаг — сравнение включено (дефолт экрана).
    expect(
      parseBarberStatisticsPeriod('?from=2026-11-01&to=2026-11-30', TODAY)
    ).toEqual({ from: '2026-11-01', to: '2026-11-30', compare: true })

    // Пустой адрес — дефолт в 30 дней, сравнение сохраняется.
    expect(parseBarberStatisticsPeriod('', TODAY)).toEqual({
      from: '2026-11-12',
      to: '2026-12-11',
      compare: true,
    })
    expect(parseBarberStatisticsPeriod('?compare=0', TODAY)).toEqual({
      from: '2026-11-12',
      to: '2026-12-11',
      compare: false,
    })

    // Кривой или слишком длинный период откатывается на дефолт.
    expect(
      parseBarberStatisticsPeriod(
        '?from=2026-12-11&to=2026-12-01&compare=1',
        TODAY
      )
    ).toEqual({ from: '2026-11-12', to: '2026-12-11', compare: true })
    expect(
      parseBarberStatisticsPeriod(
        '?from=2024-01-01&to=2026-12-11&compare=0',
        TODAY
      )
    ).toEqual({ from: '2026-11-12', to: '2026-12-11', compare: false })
  })

  it('строит адрес с явным compare и без salonId', () => {
    expect(barberStatisticsPath(PERIOD)).toBe(
      '/barber/statistics?from=2026-10-10&to=2026-11-08&compare=0'
    )
    expect(barberStatisticsPath({ ...PERIOD, compare: true })).toBe(
      '/barber/statistics?from=2026-10-10&to=2026-11-08&compare=1'
    )
    expect(barberStatisticsPath(PERIOD)).not.toContain('salonId')
  })
})

describe('barber-statistics, запрос', () => {
  it('передаёт период и всегда явный compare', async () => {
    const requests: string[] = []

    server.use(
      http.get('/api/v1/barber/statistics', ({ request }) => {
        const url = new URL(request.url)
        const from = url.searchParams.get('from') ?? ''
        const to = url.searchParams.get('to') ?? ''

        requests.push(request.url)

        return HttpResponse.json(
          barberStatisticsFixture(
            from,
            to,
            url.searchParams.get('compare') === 'true'
          )
        )
      })
    )

    const statistics = await fetchBarberStatistics({
      ...PERIOD,
      compare: true,
    })

    expect(statistics.overview.visits).toBe(47)
    expect(requests).toHaveLength(1)

    const url = new URL(requests[0])

    expect(url.pathname).toBe('/api/v1/barber/statistics')
    expect(url.searchParams.get('from')).toBe('2026-10-10')
    expect(url.searchParams.get('to')).toBe('2026-11-08')
    expect(url.searchParams.get('compare')).toBe('true')
    expect(url.searchParams.has('salonId')).toBe(false)

    await fetchBarberStatistics({ ...PERIOD, compare: false })

    expect(new URL(requests[1]).searchParams.get('compare')).toBe('false')
  })

  it('читает период из дефолтного обработчика MSW', async () => {
    const statistics = await fetchBarberStatistics({ ...PERIOD, compare: true })

    expect(statistics.period.from).toBe('2026-10-10')
    expect(statistics.period.to).toBe('2026-11-08')
    expect(statistics.period.previous).not.toBeNull()
    expect(statistics.series.points).toHaveLength(30)
  })

  it('превращает битое тело в ApiError', async () => {
    server.use(
      http.get('/api/v1/barber/statistics', () =>
        HttpResponse.json({
          ...barberStatisticsFixture(),
          weekdays: [],
        })
      )
    )

    await expect(fetchBarberStatistics(PERIOD)).rejects.toBeInstanceOf(ApiError)
  })
})

describe('describeBarberStatisticsError', () => {
  it('маппит 403, 429, 400 и неизвестную ошибку в русский текст', () => {
    const forbidden = new ApiError(
      403,
      problemDetails(403, { errorCodes: ['auth.forbidden'] }),
      'Forbidden'
    )
    const tooMany = new ApiError(429, problemDetails(429), 'Too many')
    const badPeriod = new ApiError(
      400,
      problemDetails(400, { errorCodes: ['barber.statistics.period'] }),
      'Bad period'
    )
    const unknown = new ApiError(500, problemDetails(500), 'Boom')

    expect(describeBarberStatisticsError(forbidden, 'fallback')).toBe(
      'Раздел доступен только мастеру.'
    )
    expect(describeBarberStatisticsError(tooMany, 'fallback')).toBe(
      'Слишком много запросов. Подождите минуту и повторите.'
    )
    expect(describeBarberStatisticsError(badPeriod, 'fallback')).toBe(
      'Проверьте период: максимум — 366 дней.'
    )
    expect(describeBarberStatisticsError(unknown, 'fallback')).toBe('fallback')
    expect(describeBarberStatisticsError(new Error('x'), 'fallback')).toBe(
      'fallback'
    )
  })
})

describe('пустой период', () => {
  it('не считает пустым период с созданными будущими записями', () => {
    const body = barberStatisticsFixture()

    expect(isEmptyBarberStatistics(body)).toBe(false)

    const empty: BarberStatistics = {
      ...body,
      overview: {
        ...body.overview,
        visits: 0,
        turnover: 0,
        averageCheck: null,
        bookingsCreated: 0,
        cancellations: 0,
        noShow: { count: 0, sample: 0, rate: null },
      },
      clients: { ...body.clients, withVisit: 0 },
    }

    expect(isEmptyBarberStatistics(empty)).toBe(true)

    // Только созданные (в том числе будущие) записи — это не пустой период.
    expect(
      isEmptyBarberStatistics({
        ...empty,
        overview: { ...empty.overview, bookingsCreated: 5 },
      })
    ).toBe(false)
  })
})

describe('weekdayLabel', () => {
  it('переводит дни недели через t()', () => {
    expect(weekdayLabel(1)).toBe('Пн')
    expect(weekdayLabel(7)).toBe('Вс')
  })
})

describe('isBarberStatistics', () => {
  it('принимает полный контракт, лишние поля и период сравнения', () => {
    const body = barberStatisticsFixture()

    expect(isBarberStatistics(body)).toBe(true)
    expect(isBarberStatistics({ ...body, extra: 'ok' })).toBe(true)
    expect(isBarberStatistics(barberStatisticsFixture(undefined, undefined, true))).toBe(
      true
    )
  })

  it('требует все секции', () => {
    const body = barberStatisticsFixture()

    for (const section of [
      'period',
      'overview',
      'series',
      'clients',
      'services',
      'salons',
      'quality',
      'attention',
    ] as const) {
      const broken: Record<string, unknown> = { ...body }

      delete broken[section]

      expect(isBarberStatistics(broken), section).toBe(false)
    }

    expect(isBarberStatistics({ ...body, weekdays: undefined })).toBe(false)
  })

  it('отвергает отрицательные счётчики и битые доли', () => {
    const body = barberStatisticsFixture()

    expect(
      isBarberStatistics({
        ...body,
        overview: { ...body.overview, visits: -1 },
      })
    ).toBe(false)
    expect(
      isBarberStatistics({
        ...body,
        overview: { ...body.overview, turnover: -10 },
      })
    ).toBe(false)
    expect(
      isBarberStatistics({
        ...body,
        overview: { ...body.overview, averageCheck: -1 },
      })
    ).toBe(false)
    expect(
      isBarberStatistics({
        ...body,
        weekdays: body.weekdays.map((day, index) =>
          index === 0 ? { ...day, average: -1 } : day
        ),
      })
    ).toBe(false)
    expect(
      isBarberStatistics({
        ...body,
        clients: { ...body.clients, returnRate: 1.5 },
      })
    ).toBe(false)
    expect(
      isBarberStatistics({
        ...body,
        overview: {
          ...body.overview,
          noShow: { count: 0, sample: 0, rate: 2 },
        },
      })
    ).toBe(false)
    expect(
      isBarberStatistics({
        ...body,
        quality: { ...body.quality, newReviews: 1.5 },
      })
    ).toBe(false)
  })

  it('требует непустой часовой пояс и валидные границы', () => {
    const body = barberStatisticsFixture()

    expect(
      isBarberStatistics({
        ...body,
        period: { ...body.period, timeZone: '' },
      })
    ).toBe(false)
    expect(
      isBarberStatistics({
        ...body,
        period: { ...body.period, from: 'кривая дата' },
      })
    ).toBe(false)
    // Форма верная, но календарно такого дня нет — тоже битый ответ.
    expect(
      isBarberStatistics({
        ...body,
        period: { ...body.period, from: '2026-02-30' },
      })
    ).toBe(false)
    expect(
      isBarberStatistics({
        ...body,
        period: { ...body.period, previous: { from: '2026-09-10' } },
      })
    ).toBe(false)
  })

  it('принимает previous null и полный, но не частичный', () => {
    const body = barberStatisticsFixture()
    const compared = barberStatisticsFixture(undefined, undefined, true)

    expect(body.period.previous).toBeNull()
    expect(isBarberStatistics(body)).toBe(true)
    expect(isBarberStatistics(compared)).toBe(true)

    expect(
      isBarberStatistics({
        ...body,
        overview: { ...body.overview, previous: { visits: 1 } },
      })
    ).toBe(false)
    expect(
      isBarberStatistics({
        ...body,
        clients: { ...body.clients, previous: { withVisit: 1 } },
      })
    ).toBe(false)
  })

  it('требует ровно семь уникальных дней недели', () => {
    const body = barberStatisticsFixture()

    expect(
      isBarberStatistics({
        ...body,
        weekdays: body.weekdays.slice(0, 6),
      })
    ).toBe(false)
    expect(
      isBarberStatistics({
        ...body,
        weekdays: body.weekdays.map((day, index) =>
          index === 1 ? { ...day, weekday: 1 } : day
        ),
      })
    ).toBe(false)
  })

  it('допускает нулевые occurrences только в коротком периоде', () => {
    const body = barberStatisticsFixture()
    const short = barberStatisticsFixture('2026-11-01', '2026-11-03')

    expect(short.weekdays.some((day) => day.occurrences === 0)).toBe(true)
    expect(isBarberStatistics(short)).toBe(true)

    // В 30-дневном периоде каждый день недели встречается — ноль уже битый ответ.
    expect(
      isBarberStatistics({
        ...body,
        weekdays: body.weekdays.map((day, index) =>
          index === 0 ? { ...day, occurrences: 0, average: null } : day
        ),
      })
    ).toBe(false)
  })

  it('требует длину дневного ряда, равную периоду, и знает недельный ряд', () => {
    const body = barberStatisticsFixture()

    expect(
      isBarberStatistics({
        ...body,
        series: { granularity: 'day', points: body.series.points.slice(0, 2) },
      })
    ).toBe(false)
    expect(
      isBarberStatistics({
        ...body,
        series: { granularity: 'month', points: body.series.points },
      })
    ).toBe(false)

    // Длинный период сервер отдаёт недельными бакетами.
    const year = barberStatisticsFixture('2026-01-01', '2026-12-31')

    expect(year.series.granularity).toBe('week')
    expect(isBarberStatistics(year)).toBe(true)
  })
})
