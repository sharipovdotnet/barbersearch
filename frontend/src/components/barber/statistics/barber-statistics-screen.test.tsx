import {
  fireEvent,
  render,
  screen,
  waitFor,
} from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { http, HttpResponse, type JsonBodyType } from 'msw'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'

import { BarberStatisticsScreen } from '@/components/barber/statistics/barber-statistics-screen'
import { SessionContext, type SessionContextValue } from '@/hooks/use-session'
import type { BarberStatistics } from '@/lib/barber-statistics'
import { barberStatisticsFixture } from '@/test/barber-statistics'
import { problemDetails, testBarberProfile } from '@/test/msw/handlers'
import { server } from '@/test/msw/server'

/**
 * Экран статистики мастера: период в URL, сравнение, малые выборки, пустые
 * состояния, ошибки и тихое обновление.
 *
 * Сеть — только MSW на границе HTTP. Проверяем обещания экрана, которых не видит
 * unit-тест контракта: числа из ответа, смену периода новым запросом со скелетоном,
 * отсутствие дельт без прошлого периода, `401`-гейт и сохранение секций при
 * обновлении.
 */

const ENDPOINT = '/api/v1/barber/statistics'
const PROFILE_ID = testBarberProfile.id
const FROM = '2026-10-10'
const TO = '2026-11-08'
const COMPARED_SEARCH = `?from=${FROM}&to=${TO}&compare=true`
const PLAIN_SEARCH = `?from=${FROM}&to=${TO}&compare=0`

const BARBER = {
  id: '33333333-3333-4333-8333-333333333333',
  email: 'barber@barbersearch.test',
  role: 'Barber',
  barberProfileId: PROFILE_ID,
  isEmailVerified: true,
} as const

function sessionValue(): SessionContextValue {
  return {
    status: 'authenticated',
    user: BARBER,
    signIn: async () => BARBER,
    signOut: async () => {},
    retrySession: () => {},
  }
}

function renderScreen() {
  return render(
    <SessionContext.Provider value={sessionValue()}>
      <BarberStatisticsScreen barberProfileId={PROFILE_ID} />
    </SessionContext.Provider>
  )
}

/** Простое обещание с наружным `resolve`: им держим ответ MSW до проверки скелетона. */
function deferred() {
  let resolve!: () => void
  const promise = new Promise<void>((finish) => {
    resolve = finish
  })

  return { promise, resolve }
}

/** Ответ за период из адреса запроса: фикстура всегда совпадает с датами URL. */
function requestedFixture(url: URL): BarberStatistics {
  const from = url.searchParams.get('from') ?? FROM
  const to = url.searchParams.get('to') ?? TO
  const compare =
    url.searchParams.get('compare') === 'true' ||
    url.searchParams.get('compare') === '1'

  return barberStatisticsFixture(from, to, compare)
}

function mockStatisticsHandler(
  handler: (url: URL) => Response | Promise<Response>
): string[] {
  const requests: string[] = []

  server.use(
    http.get(ENDPOINT, async ({ request }) => {
      requests.push(request.url)

      return handler(new URL(request.url))
    })
  )

  return requests
}

/** Тело ответа ровно за запрошенный период; ошибки и ожидания — свой обработчик. */
function mockStatistics(
  handler: (url: URL) => unknown = requestedFixture
): string[] {
  return mockStatisticsHandler(async (url) =>
    HttpResponse.json((await handler(url)) as JsonBodyType)
  )
}

function withVisits(
  body: BarberStatistics,
  visits: number
): BarberStatistics {
  return {
    ...body,
    overview: {
      ...body.overview,
      visits,
      turnover: visits * 1000,
      averageCheck: visits === 0 ? null : 1000,
    },
  }
}

/** Пустой период §4.2: ни визитов, ни записей, ни отмен, ни клиентов. */
function emptyPeriod(body: BarberStatistics): BarberStatistics {
  return {
    ...body,
    period: { ...body.period, previous: null },
    overview: {
      ...body.overview,
      visits: 0,
      turnover: 0,
      averageCheck: null,
      bookingsCreated: 0,
      cancellations: 0,
      noShow: { count: 0, sample: 0, rate: null },
      previous: null,
    },
    clients: {
      ...body.clients,
      withVisit: 0,
      new: 0,
      returning: 0,
      guestVisits: 0,
      returnRate: null,
      previous: null,
    },
  }
}

/** First-run §4.2: визитов ещё нет, но записи уже создаются. */
function firstRun(body: BarberStatistics): BarberStatistics {
  return {
    ...body,
    overview: {
      ...body.overview,
      visits: 0,
      turnover: 0,
      averageCheck: null,
      bookingsCreated: 5,
      cancellations: 0,
      noShow: { count: 0, sample: 0, rate: null },
    },
    series: {
      ...body.series,
      points: body.series.points.map((point) => ({
        ...point,
        created: 0,
        completed: 0,
      })),
    },
    clients: {
      ...body.clients,
      withVisit: 0,
      new: 0,
      returning: 0,
      guestVisits: 0,
      returnRate: null,
    },
  }
}

describe('BarberStatisticsScreen', () => {
  beforeEach(() => {
    window.history.replaceState(
      null,
      '',
      `/barber/statistics${COMPARED_SEARCH}`
    )
  })

  afterEach(() => {
    window.history.replaceState(null, '', '/')
    vi.useRealTimers()
  })

  it('по умолчанию открывает 30 дней со сравнением и показывает плитки', async () => {
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(new Date(2026, 10, 8, 12, 0, 0))

    window.history.replaceState(null, '', '/barber/statistics')

    const requests = mockStatistics()

    renderScreen()

    expect(await screen.findByText('47 визитов')).toBeInTheDocument()

    const url = new URL(requests[0])

    expect(url.searchParams.get('from')).toBe(FROM)
    expect(url.searchParams.get('to')).toBe(TO)
    expect(url.searchParams.get('compare')).toBe('true')

    expect(screen.getByText(/58\s*400\s*₽/)).toBeInTheDocument()
    expect(screen.getByText(/1\s*242,55\s*₽/)).toBeInTheDocument()
    expect(screen.getByText('3 · 6 %')).toBeInTheDocument()

    // Дельта — процент к прошлому периоду, у неявок — процентные пункты.
    expect(screen.getByText('+11,9 %')).toBeInTheDocument()
    expect(screen.getByText('+8,1 %')).toBeInTheDocument()
    expect(screen.getByText('−3,4 %')).toBeInTheDocument()
    expect(screen.getByText('−4,6 п.п.')).toBeInTheDocument()

    expect(window.location.search).toContain('compare=1')
  })

  it('сравнение — отдельный чекбокс: без прошлого периода дельт нет', async () => {
    const user = userEvent.setup()

    window.history.replaceState(null, '', `/barber/statistics${PLAIN_SEARCH}`)

    const requests = mockStatistics()

    renderScreen()

    await screen.findByText('47 визитов')

    const checkbox = screen.getByRole('checkbox', {
      name: 'Сравнить с прошлым периодом',
    })

    expect(checkbox).not.toBeChecked()
    expect(screen.queryByText('+11,9 %')).not.toBeInTheDocument()
    expect(screen.queryByText('к прошлому периоду')).not.toBeInTheDocument()

    await user.click(checkbox)

    await waitFor(() => {
      expect(requests).toHaveLength(2)
    })

    expect(new URL(requests[1]).searchParams.get('compare')).toBe('true')
    expect(await screen.findByText('+11,9 %')).toBeInTheDocument()

    await user.click(checkbox)

    await waitFor(() => {
      expect(requests).toHaveLength(3)
    })

    expect(new URL(requests[2]).searchParams.get('compare')).toBe('false')

    await waitFor(() => {
      expect(screen.queryByText('+11,9 %')).not.toBeInTheDocument()
    })
    expect(window.location.search).toContain('compare=0')
  })

  it('малую выборку неявок показывает абсолютными числами', async () => {
    mockStatistics((url) => {
      const body = requestedFixture(url)

      return {
        ...body,
        overview: {
          ...body.overview,
          noShow: { count: 3, sample: 8, rate: 0.375 },
        },
      }
    })

    renderScreen()

    expect(await screen.findByText('3 из 8')).toBeInTheDocument()
    expect(screen.queryByText(/37,5\s*%/)).not.toBeInTheDocument()
  })

  it('пресеты 7 и 90 дней перезапрашивают период и показывают скелетон', async () => {
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(new Date(2026, 10, 8, 12, 0, 0))

    const user = userEvent.setup()
    const second = deferred()
    const third = deferred()
    let calls = 0

    const requests = mockStatistics(async (url) => {
      calls += 1

      if (calls === 1) {
        return requestedFixture(url)
      }

      if (calls === 2) {
        await second.promise

        return withVisits(requestedFixture(url), 12)
      }

      await third.promise

      return withVisits(requestedFixture(url), 21)
    })

    renderScreen()

    await screen.findByText('47 визитов')

    await user.click(screen.getByRole('button', { name: '7 дней' }))

    await waitFor(() => {
      expect(calls).toBe(2)
    })

    // Пока новый период не ответил, старые числа не выдаются за текущие.
    expect(screen.getByText('Загрузка статистики')).toBeInTheDocument()
    expect(screen.queryByText('47 визитов')).not.toBeInTheDocument()

    second.resolve()

    expect(await screen.findByText('12 визитов')).toBeInTheDocument()
    expect(new URL(requests[1]).searchParams.get('from')).toBe('2026-11-02')
    expect(new URL(requests[1]).searchParams.get('to')).toBe(TO)

    await user.click(screen.getByRole('button', { name: '90 дней' }))

    await waitFor(() => {
      expect(calls).toBe(3)
    })

    expect(screen.getByText('Загрузка статистики')).toBeInTheDocument()

    third.resolve()

    expect(await screen.findByText('21 визит')).toBeInTheDocument()
    expect(new URL(requests[2]).searchParams.get('from')).toBe('2026-08-11')
  })

  it('свои даты уходят в запрос и адрес обеими границами', async () => {
    const requests = mockStatistics()

    renderScreen()

    await screen.findByText('47 визитов')

    fireEvent.change(screen.getByLabelText('С даты'), {
      target: { value: '2026-09-01' },
    })

    await waitFor(() => {
      expect(requests).toHaveLength(2)
    })

    expect(new URL(requests[1]).searchParams.get('from')).toBe('2026-09-01')
    expect(new URL(requests[1]).searchParams.get('to')).toBe(TO)

    fireEvent.change(screen.getByLabelText('По дату'), {
      target: { value: '2026-09-30' },
    })

    await waitFor(() => {
      expect(requests).toHaveLength(3)
    })

    const url = new URL(requests[2])

    expect(url.searchParams.get('from')).toBe('2026-09-01')
    expect(url.searchParams.get('to')).toBe('2026-09-30')
    expect(window.location.search).toContain('from=2026-09-01')
    expect(window.location.search).toContain('to=2026-09-30')
  })

  it('пустой период: сообщение, панель периода и «Как считаем» остаются', async () => {
    mockStatistics((url) => emptyPeriod(requestedFixture(url)))

    renderScreen()

    expect(
      await screen.findByText(
        'За этот период данных нет. Попробуйте расширить период.'
      )
    ).toBeInTheDocument()

    expect(screen.getByLabelText('С даты')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Обновить' })).toBeInTheDocument()
    expect(screen.getByText('Как считаем')).toBeInTheDocument()
    expect(screen.queryByRole('img')).not.toBeInTheDocument()
  })

  it('first-run: честные нули и подсказка о первом визите', async () => {
    window.history.replaceState(null, '', `/barber/statistics${PLAIN_SEARCH}`)

    mockStatistics((url) => firstRun(requestedFixture(url)))

    renderScreen()

    expect(await screen.findByText('0 визитов')).toBeInTheDocument()
    expect(screen.getByText('0 ₽')).toBeInTheDocument()
    expect(screen.getAllByText('—').length).toBeGreaterThanOrEqual(2)
    expect(screen.getByText('визитов не было')).toBeInTheDocument()
    expect(
      screen.getByText(
        'Завершённых визитов пока нет. Статистика появится после первого визита.'
      )
    ).toBeInTheDocument()
    expect(
      screen.queryByText(
        'За этот период данных нет. Попробуйте расширить период.'
      )
    ).not.toBeInTheDocument()
  })

  it('«Требуют внимания» виден только при незакрытых визитах', async () => {
    mockStatistics()

    const first = renderScreen()

    await screen.findByText('47 визитов')

    expect(
      screen.getByText(
        'Прошедшие визиты не закрыты: 3 визита. Завершите их, чтобы они попали в статистику.'
      )
    ).toBeInTheDocument()
    expect(screen.getByRole('link', { name: 'Открыть записи' })).toHaveAttribute(
      'href',
      '/barber'
    )

    first.unmount()

    mockStatistics((url) => {
      const body = requestedFixture(url)

      return {
        ...body,
        attention: { unclosedVisits: 0, oldestStartAt: null },
      }
    })

    renderScreen()

    await screen.findByText('47 визитов')

    expect(
      screen.queryByText(/Прошедшие визиты не закрыты/)
    ).not.toBeInTheDocument()
    expect(
      screen.queryByRole('link', { name: 'Открыть записи' })
    ).not.toBeInTheDocument()
  })

  it('«Открыть карточку» ведёт на публичную карточку мастера', async () => {
    mockStatistics()

    renderScreen()

    expect(
      await screen.findByRole('link', { name: 'Открыть карточку' })
    ).toHaveAttribute('href', `/barbers/${PROFILE_ID}`)
  })

  it('ошибка периода объясняется и «Повторить» читает снова', async () => {
    const user = userEvent.setup()
    let calls = 0

    const requests = mockStatisticsHandler((url) => {
      calls += 1

      if (calls === 1) {
        return HttpResponse.json(
          problemDetails(400, {
            errorCodes: ['barber.statistics.period'],
          }),
          { status: 400 }
        )
      }

      return HttpResponse.json(requestedFixture(url))
    })

    renderScreen()

    expect(
      await screen.findByText('Не удалось загрузить статистику')
    ).toBeInTheDocument()
    expect(
      screen.getByText('Проверьте период: максимум — 366 дней.')
    ).toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: 'Повторить' }))

    expect(await screen.findByText('47 визитов')).toBeInTheDocument()
    expect(requests).toHaveLength(2)
  })

  it('«Обновить» сохраняет секции и объявляет тихое обновление', async () => {
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(new Date(2026, 10, 8, 12, 0, 0))

    const user = userEvent.setup()
    const gate = deferred()
    let calls = 0

    mockStatistics(async (url) => {
      calls += 1

      if (calls === 1) {
        return requestedFixture(url)
      }

      await gate.promise

      return requestedFixture(url)
    })

    renderScreen()

    await screen.findByText('47 визитов')

    vi.setSystemTime(new Date(2026, 10, 8, 12, 0, 1))

    await user.click(screen.getByRole('button', { name: 'Обновить' }))

    await waitFor(() => {
      expect(calls).toBe(2)
    })

    // Пока обновление идёт, прежние секции остаются и не подменяются скелетоном.
    expect(screen.getByText('47 визитов')).toBeInTheDocument()
    expect(screen.queryByText('Загрузка статистики')).not.toBeInTheDocument()
    expect(
      screen.getByText('47 визитов').closest('[aria-busy]')
    ).toHaveAttribute('aria-busy', 'true')

    gate.resolve()

    expect(await screen.findByRole('status')).toHaveTextContent(
      'Статистика обновлена'
    )
    expect(screen.getByText('47 визитов')).toBeInTheDocument()
  })

  it('ошибка тихого обновления не стирает секции', async () => {
    const user = userEvent.setup()
    let calls = 0

    mockStatisticsHandler((url) => {
      calls += 1

      if (calls === 1) {
        return HttpResponse.json(requestedFixture(url))
      }

      return HttpResponse.json(problemDetails(500), { status: 500 })
    })

    renderScreen()

    await screen.findByText('47 визитов')

    await user.click(screen.getByRole('button', { name: 'Обновить' }))

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Не удалось загрузить статистику.'
    )

    expect(screen.getByText('47 визитов')).toBeInTheDocument()
    expect(
      screen.queryByRole('button', { name: 'Повторить' })
    ).not.toBeInTheDocument()
  })

  it('401 показывает гейт входа, а не ошибку экрана', async () => {
    mockStatisticsHandler(() =>
      HttpResponse.json(
        problemDetails(401, { errorCodes: ['auth.required'] }),
        { status: 401 }
      )
    )

    renderScreen()

    expect(
      await screen.findByText('Войдите, чтобы увидеть статистику')
    ).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Войти' })).toBeInTheDocument()
    expect(
      screen.queryByText('Не удалось загрузить статистику')
    ).not.toBeInTheDocument()
  })

  it('салоны показываются только при двух и более', async () => {
    mockStatistics()

    const first = renderScreen()

    await screen.findByText('47 визитов')

    expect(
      screen.queryByRole('region', { name: 'Салоны' })
    ).not.toBeInTheDocument()

    first.unmount()

    mockStatistics((url) => {
      const body = requestedFixture(url)

      return {
        ...body,
        salons: [
          ...body.salons,
          {
            salonId: '9e800000-0000-4000-8000-000000000009',
            name: 'Барбершоп на Мира',
            visits: 12,
            turnover: 15000,
          },
        ],
      }
    })

    renderScreen()

    expect(
      await screen.findByRole('region', { name: 'Салоны' })
    ).toBeInTheDocument()
    expect(screen.getByText('Барбершоп на Мира')).toBeInTheDocument()
  })
})

