import { act, renderHook, waitFor } from '@testing-library/react'
import { http, HttpResponse } from 'msw'
import { describe, expect, it } from 'vitest'

import { useBarberStatistics } from '@/hooks/use-barber-statistics'
import type {
  BarberStatistics,
  BarberStatisticsPeriod,
} from '@/lib/barber-statistics'
import { barberStatisticsFixture } from '@/test/barber-statistics'
import { problemDetails, unauthorized } from '@/test/msw/handlers'
import { countRequests } from '@/test/msw/requests'
import { server } from '@/test/msw/server'

/**
 * Хук статистики мастера: одно чтение на период, тихое обновление и отмена.
 *
 * Сеть — только MSW. «Ворота» вместо таймера: тест сам решает, когда ответ уйдёт
 * в хук, поэтому сценарий не зависит от скорости машины (как в `use-barber-slots`).
 */

const STATISTICS_PATH = '/api/v1/barber/statistics'

const PERIOD: BarberStatisticsPeriod = {
  from: '2026-10-10',
  to: '2026-11-08',
  compare: true,
}

const NEXT_PERIOD: BarberStatisticsPeriod = {
  from: '2026-09-01',
  to: '2026-09-30',
  compare: false,
}

/** Фикстура за конкретный период с отличимыми числами обзора. */
function statisticsFor(
  period: BarberStatisticsPeriod,
  visits: number
): BarberStatistics {
  const fixture = barberStatisticsFixture(period.from, period.to, period.compare)

  return {
    ...fixture,
    overview: { ...fixture.overview, visits },
  }
}

/** Ворота ответа: `open()` отпускает обработчик MSW. */
function gate(): { promise: Promise<void>; open: () => void } {
  let open = () => {}
  const promise = new Promise<void>((resolve) => {
    open = resolve
  })

  return { promise, open }
}

const sleep = (ms: number) =>
  new Promise((resolve) => window.setTimeout(resolve, ms))

describe('useBarberStatistics: загрузка', () => {
  it('делает один запрос за период и отдаёт ready с данными', async () => {
    const urls: string[] = []
    const fetches = countRequests(STATISTICS_PATH)

    server.use(
      http.get(STATISTICS_PATH, ({ request }) => {
        urls.push(request.url)

        return HttpResponse.json(statisticsFor(PERIOD, 47))
      })
    )

    const { result } = renderHook(() => useBarberStatistics(PERIOD))

    // До ответа — скелетон: ни данных, ни ошибки.
    expect(result.current.status).toBe('loading')
    expect(result.current.statistics).toBeNull()

    await waitFor(() => {
      expect(result.current.status).toBe('ready')
    })

    expect(result.current.statistics?.period.from).toBe(PERIOD.from)
    expect(result.current.statistics?.period.to).toBe(PERIOD.to)
    expect(result.current.statistics?.overview.visits).toBe(47)
    expect(result.current.error).toBeNull()
    expect(result.current.refreshError).toBeNull()
    expect(result.current.requiresSignIn).toBe(false)
    expect(result.current.isRefreshing).toBe(false)
    expect(typeof result.current.updatedAt).toBe('number')
    expect(fetches()).toBe(1)

    // Период уходит в API явно, `compare` — строкой, `salonId` не передаётся.
    const query = new URL(urls[0] ?? 'http://localhost').searchParams
    expect(query.get('from')).toBe(PERIOD.from)
    expect(query.get('to')).toBe(PERIOD.to)
    expect(query.get('compare')).toBe('true')
    expect(query.get('salonId')).toBeNull()
  })

  it('тихое обновление сохраняет секции и не заменяет их скелетоном', async () => {
    const refreshGate = gate()
    let calls = 0

    server.use(
      http.get(STATISTICS_PATH, async () => {
        calls += 1

        if (calls > 1) {
          await refreshGate.promise
        }

        return HttpResponse.json(statisticsFor(PERIOD, calls > 1 ? 52 : 47))
      })
    )

    const { result } = renderHook(() => useBarberStatistics(PERIOD))

    await waitFor(() => {
      expect(result.current.statistics?.overview.visits).toBe(47)
    })

    act(() => {
      result.current.refresh()
    })

    await waitFor(() => {
      expect(result.current.isRefreshing).toBe(true)
    })

    // Пока обновление в полёте, старые числа остаются на экране.
    expect(result.current.status).toBe('ready')
    expect(result.current.statistics?.overview.visits).toBe(47)
    expect(result.current.refreshError).toBeNull()

    refreshGate.open()

    await waitFor(() => {
      expect(result.current.statistics?.overview.visits).toBe(52)
    })

    expect(result.current.isRefreshing).toBe(false)
    expect(result.current.status).toBe('ready')
    expect(typeof result.current.updatedAt).toBe('number')
  })

  it('isRefreshing переключается false → true → false, status остаётся ready', async () => {
    const refreshGate = gate()
    let calls = 0

    server.use(
      http.get(STATISTICS_PATH, async () => {
        calls += 1

        if (calls > 1) {
          await refreshGate.promise
        }

        return HttpResponse.json(statisticsFor(PERIOD, 47))
      })
    )

    const { result } = renderHook(() => useBarberStatistics(PERIOD))

    await waitFor(() => {
      expect(result.current.status).toBe('ready')
    })

    expect(result.current.isRefreshing).toBe(false)

    act(() => {
      result.current.refresh()
    })

    await waitFor(() => {
      expect(result.current.isRefreshing).toBe(true)
    })

    // Тихое обновление не включает скелетон: данные уже есть.
    expect(result.current.status).toBe('ready')

    refreshGate.open()

    await waitFor(() => {
      expect(result.current.isRefreshing).toBe(false)
    })

    expect(result.current.status).toBe('ready')
  })

  it('смена периода грузит заново со скелетоном, а не тихо', async () => {
    const nextGate = gate()

    server.use(
      http.get(STATISTICS_PATH, async ({ request }) => {
        const from = new URL(request.url).searchParams.get('from') ?? ''

        if (from === NEXT_PERIOD.from) {
          await nextGate.promise
        }

        return HttpResponse.json(
          statisticsFor(
            from === NEXT_PERIOD.from ? NEXT_PERIOD : PERIOD,
            47
          )
        )
      })
    )

    const { result, rerender } = renderHook(
      ({ period }: { period: BarberStatisticsPeriod }) =>
        useBarberStatistics(period),
      { initialProps: { period: PERIOD } }
    )

    await waitFor(() => {
      expect(result.current.statistics?.period.from).toBe(PERIOD.from)
    })

    rerender({ period: NEXT_PERIOD })

    // Данные другого периода нельзя выдавать за текущие.
    expect(result.current.status).toBe('loading')
    expect(result.current.statistics).toBeNull()
    expect(result.current.isRefreshing).toBe(false)

    nextGate.open()

    await waitFor(() => {
      expect(result.current.statistics?.period.from).toBe(NEXT_PERIOD.from)
    })

    expect(result.current.status).toBe('ready')
    // `compare: false` нового периода действительно ушёл в запрос.
    expect(result.current.statistics?.period.previous).toBeNull()
  })

  it('поздний ответ прошлого периода не перезаписывает новый', async () => {
    const oldGate = gate()
    const requested: string[] = []

    server.use(
      http.get(STATISTICS_PATH, async ({ request }) => {
        const from = new URL(request.url).searchParams.get('from') ?? ''
        requested.push(from)

        if (from === PERIOD.from) {
          await oldGate.promise
        }

        return HttpResponse.json(
          statisticsFor(
            from === PERIOD.from ? PERIOD : NEXT_PERIOD,
            from === PERIOD.from ? 47 : 52
          )
        )
      })
    )

    const { result, rerender } = renderHook(
      ({ period }: { period: BarberStatisticsPeriod }) =>
        useBarberStatistics(period),
      { initialProps: { period: PERIOD } }
    )

    // Ждём, пока запрос первого периода действительно уйдёт в сеть: иначе
    // `rerender` на быстрой машине отменит его до MSW.
    await waitFor(() => {
      expect(requested).toContain(PERIOD.from)
    })

    rerender({ period: NEXT_PERIOD })

    await waitFor(() => {
      expect(result.current.statistics?.period.from).toBe(NEXT_PERIOD.from)
    })

    expect(result.current.statistics?.overview.visits).toBe(52)

    // Отпускаем старый ответ: он не должен откатить экран к прошлому периоду.
    oldGate.open()
    await sleep(50)

    expect(result.current.statistics?.period.from).toBe(NEXT_PERIOD.from)
    expect(result.current.statistics?.overview.visits).toBe(52)
    expect(result.current.status).toBe('ready')
    expect(result.current.isRefreshing).toBe(false)
    expect(requested).toStrictEqual([PERIOD.from, NEXT_PERIOD.from])
  })
})

describe('useBarberStatistics: ошибки', () => {
  it('401 поднимает requiresSignIn вместо баннера ошибки', async () => {
    server.use(http.get(STATISTICS_PATH, () => unauthorized()))

    const { result } = renderHook(() => useBarberStatistics(PERIOD))

    await waitFor(() => {
      expect(result.current.requiresSignIn).toBe(true)
    })

    expect(result.current.status).toBe('error')
    expect(result.current.error).toBeNull()
    expect(result.current.statistics).toBeNull()
    expect(result.current.refreshError).toBeNull()
  })

  it('400 barber.statistics.period показывает сообщение о периоде', async () => {
    server.use(
      http.get(STATISTICS_PATH, () =>
        HttpResponse.json(
          problemDetails(400, { errorCodes: ['barber.statistics.period'] }),
          { status: 400 }
        )
      )
    )

    const { result } = renderHook(() => useBarberStatistics(PERIOD))

    await waitFor(() => {
      expect(result.current.status).toBe('error')
    })

    expect(result.current.error).toBe(
      'Проверьте период: максимум — 366 дней.'
    )
    expect(result.current.requiresSignIn).toBe(false)
    expect(result.current.statistics).toBeNull()
  })

  it('ошибка тихого обновления остаётся строкой и не стирает секции', async () => {
    let calls = 0

    server.use(
      http.get(STATISTICS_PATH, () => {
        calls += 1

        if (calls === 1) {
          return HttpResponse.json(statisticsFor(PERIOD, 47))
        }

        return HttpResponse.json(
          problemDetails(400, { errorCodes: ['barber.statistics.period'] }),
          { status: 400 }
        )
      })
    )

    const { result } = renderHook(() => useBarberStatistics(PERIOD))

    await waitFor(() => {
      expect(result.current.status).toBe('ready')
    })

    act(() => {
      result.current.refresh()
    })

    await waitFor(() => {
      expect(result.current.refreshError).not.toBeNull()
    })

    expect(result.current.refreshError).toBe(
      'Проверьте период: максимум — 366 дней.'
    )
    expect(result.current.statistics?.overview.visits).toBe(47)
    expect(result.current.status).toBe('ready')
    expect(result.current.error).toBeNull()
    expect(result.current.isRefreshing).toBe(false)
  })

  it('reload после ошибки снова показывает скелетон и грузит период', async () => {
    let calls = 0

    server.use(
      http.get(STATISTICS_PATH, () => {
        calls += 1

        return calls === 1
          ? new HttpResponse(null, { status: 500 })
          : HttpResponse.json(statisticsFor(PERIOD, 47))
      })
    )

    const { result } = renderHook(() => useBarberStatistics(PERIOD))

    await waitFor(() => {
      expect(result.current.status).toBe('error')
    })

    expect(result.current.error).toBe('Не удалось загрузить статистику.')

    act(() => {
      result.current.reload()
    })

    expect(result.current.status).toBe('loading')
    expect(result.current.error).toBeNull()

    await waitFor(() => {
      expect(result.current.status).toBe('ready')
    })

    expect(result.current.statistics?.overview.visits).toBe(47)
    expect(result.current.error).toBeNull()
  })
})
