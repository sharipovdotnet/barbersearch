import { act, renderHook, waitFor } from '@testing-library/react'
import { http, HttpResponse } from 'msw'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'

import { useBarberBookings } from '@/hooks/use-barber-bookings'
import {
  PARTIAL_ERROR,
  useBarberDay,
  type UseBarberDayOptions,
} from '@/hooks/use-barber-day'
import type { BarberBooking } from '@/lib/barber-bookings'
import {
  WEEK_ORDER,
  type BarberSchedule,
  type BarberScheduleDay,
} from '@/lib/barber-schedule'
import { salonDayKey } from '@/lib/barber-upcoming'
import { describeBarberBookingsChange } from '@/lib/booking-changes'
import { salonDateTimeToUtc } from '@/lib/salon-time'
import { problemDetails } from '@/test/msw/handlers'
import { server } from '@/test/msw/server'

/**
 * Лента дня поверх двух существующих контроллеров.
 *
 * Часы заморожены на полудне: «сегодня» в тесте не должно зависеть от того, когда
 * его запустили, иначе строка в 23:59 иногда попадала бы на соседний день.
 */

const NOW = new Date(2026, 10, 8, 12, 0, 0, 0)

function at(hours: number, minutes: number, dayOffset = 0): string {
  const date = new Date(2026, 10, 8, hours, minutes, 0, 0)
  date.setDate(date.getDate() + dayOffset)

  return date.toISOString()
}

function booking(
  id: string,
  startAt: string,
  endAt: string,
  status: BarberBooking['status'] = 'Confirmed'
): BarberBooking {
  return {
    id,
    status,
    startAt,
    endAt,
    price: 2000,
    customerNote: null,
    barberNote: null,
    cancellationReason: null,
    customer: { displayName: 'Анна Петрова', phoneNumber: null, avatarUrl: null },
    service: { name: 'Стрижка' },
    salon: {
      name: 'Салон на Ленина',
      address: 'ул. Ленина, 1',
      city: 'Екатеринбург',
      timeZoneId: 'Asia/Yekaterinburg',
    },
  }
}

function scheduleDay(
  dayOfWeek: BarberScheduleDay['dayOfWeek']
): BarberScheduleDay {
  return {
    dayOfWeek,
    isDayOff: false,
    startTime: '00:00:00',
    endTime: '23:59:00',
  }
}

/** Расписание барбера: все дни 00:00–23:59 по Екатеринбургу. */
const SCHEDULE: BarberSchedule = {
  barberProfileId: 'barber-1',
  salons: [
    {
      salonId: 'salon-1',
      name: 'Салон на Ленина',
      city: 'Екатеринбург',
      timeZoneId: 'Asia/Yekaterinburg',
      isPrimary: true,
      kind: 'Salon',
      workingHours: [],
      weekly: WEEK_ORDER.map(scheduleDay),
      exceptions: [],
    },
  ],
  timeOffs: [],
}

type Lists = { upcoming: BarberBooking[]; past: BarberBooking[] }

/**
 * Один обработчик на оба скоупа и журнал запросов: тесту важны и строки, и то,
 * какой список перечитали после действия.
 */
function serveLists(
  lists: Lists,
  cursors: { upcoming?: string | null; past?: string | null } = {}
): string[] {
  const calls: string[] = []

  server.use(
    http.get('/api/v1/barber/bookings', ({ request }) => {
      const url = new URL(request.url)
      const scope = url.searchParams.get('scope') === 'past' ? 'past' : 'upcoming'

      calls.push(scope)

      return HttpResponse.json({
        items: lists[scope],
        nextCursor: cursors[scope] ?? null,
      })
    })
  )

  return calls
}

function useCabinet(options: UseBarberDayOptions = {}) {
  const upcoming = useBarberBookings('upcoming')
  const past = useBarberBookings('past')
  const day = useBarberDay(upcoming, past, options)

  return { upcoming, past, day }
}

beforeEach(() => {
  vi.useFakeTimers({ now: NOW, toFake: ['Date'] })
})

afterEach(() => {
  vi.useRealTimers()
})

describe('useBarberDay: день из двух списков', () => {
  it('на монтировании собирает ленту без завершённых строк и окна по всему дню', async () => {
    const calls = serveLists({
      upcoming: [
        booking('b', at(11, 0), at(11, 30)),
        booking('c', at(13, 0), at(13, 30)),
      ],
      past: [
        booking('a', at(10, 0), at(10, 30), 'Completed'),
        booking('tomorrow', at(10, 0, 1), at(10, 30, 1)),
      ],
    })

    const { result } = renderHook(() => useCabinet())

    await waitFor(() => {
      expect(result.current.day.items).toHaveLength(2)
    })

    expect(calls).toStrictEqual(['upcoming', 'past'])
    // Завершённая строка «a» остаётся в «Истории», но время занимает. Окно после
    // неё (10:30–11:00) уже прошло и скрыто, как в «Ближайших»; окно перед будущей
    // «c» (11:30–13:00) видно.
    expect(result.current.day.items.map((item) => item.id)).toStrictEqual([
      'b',
      'c',
    ])
    expect(result.current.day.windows).toStrictEqual([
      {
        startAt: at(11, 30),
        endAt: at(13, 0),
        minutes: 90,
        bookingId: 'c',
        placement: 'before',
        date: salonDayKey(at(13, 0), 'Asia/Yekaterinburg'),
      },
    ])
    expect(result.current.day.nextBooking?.id).toBe('c')
    expect(result.current.day.status).toBe('ready')
    expect(result.current.day.isTruncated).toBe(false)
  })

  it('с расписанием добавляет окна до первой и после последней записи', async () => {
    serveLists({
      upcoming: [
        booking('b', at(13, 0), at(13, 30)),
        booking('c', at(14, 0), at(14, 30)),
      ],
      past: [],
    })

    const { result } = renderHook(() =>
      useCabinet({ schedule: SCHEDULE })
    )

    await waitFor(() => {
      expect(result.current.day.items).toHaveLength(2)
    })
    await waitFor(() => {
      expect(result.current.day.windows).toHaveLength(3)
    })

    const timeZoneId = 'Asia/Yekaterinburg'
    const dayKey = salonDayKey(at(13, 0), timeZoneId)
    const dayStart = salonDateTimeToUtc(dayKey, '00:00', timeZoneId)
    const dayEnd = salonDateTimeToUtc(dayKey, '23:59', timeZoneId)

    expect(dayStart).not.toBeNull()
    expect(dayEnd).not.toBeNull()
    expect(result.current.day.windows).toStrictEqual([
      {
        startAt: dayStart,
        endAt: at(13, 0),
        minutes: Math.round(
          (Date.parse(at(13, 0)) - Date.parse(dayStart ?? '')) / 60_000
        ),
        bookingId: 'b',
        placement: 'before',
        date: dayKey,
      },
      {
        startAt: at(13, 30),
        endAt: at(14, 0),
        minutes: 30,
        bookingId: 'c',
        placement: 'before',
        date: dayKey,
      },
      {
        startAt: at(14, 30),
        endAt: dayEnd,
        minutes: Math.round(
          (Date.parse(dayEnd ?? '') - Date.parse(at(14, 30))) / 60_000
        ),
        bookingId: 'c',
        placement: 'after',
        date: dayKey,
      },
    ])
  })

  it('двадцать строк без следующей страницы всё равно оставляют хвост дня', async () => {
    const upcoming = Array.from({ length: 20 }, (_, index) => {
      const start = new Date(
        NOW.getTime() + (index + 1) * 30 * 60_000
      ).toISOString()
      const end = new Date(
        NOW.getTime() + ((index + 1) * 30 + 15) * 60_000
      ).toISOString()

      return booking(`row-${index}`, start, end)
    })

    serveLists({ upcoming, past: [] })

    const { result } = renderHook(() => useCabinet({ schedule: SCHEDULE }))

    await waitFor(() => {
      expect(result.current.day.items).toHaveLength(20)
    })

    // Синтетический признак шапки видит ровно двадцать строк, но следующей
    // страницы у `upcoming` нет — хвост последней строки всё равно виден.
    expect(result.current.day.isTruncated).toBe(true)
    await waitFor(() => {
      expect(result.current.day.windows).toContainEqual(
        expect.objectContaining({
          bookingId: 'row-19',
          placement: 'after',
        })
      )
    })
  })

  it('не показывает ведущее окно первой строки, пока у «Истории» есть следующая страница', async () => {
    serveLists(
      { upcoming: [booking('b', at(12, 5), at(12, 35))], past: [] },
      { past: 'older-page' }
    )

    const { result } = renderHook(() => useCabinet({ schedule: SCHEDULE }))

    await waitFor(() => {
      expect(result.current.day.items).toHaveLength(1)
    })
    // Хвост после ещё будущего визита доказывает, что расписание применилось;
    // ведущего окна при этом нет: более ранние строки дня могли остаться в `past`.
    await waitFor(() => {
      expect(
        result.current.day.windows.some(
          (window) => window.placement === 'after'
        )
      ).toBe(true)
    })
    expect(
      result.current.day.windows.filter(
        (window) => window.placement === 'before'
      )
    ).toStrictEqual([])
  })

  it('показывает ведущее окно, когда продолжение «Истории» уже не может содержать сегодняшних строк', async () => {
    serveLists(
      {
        upcoming: [booking('b', at(13, 0), at(13, 30))],
        // Страница истории уже дошла до вчерашних строк: следующие страницы
        // уходят ещё раньше, поэтому все сегодняшние строки истории загружены.
        past: [
          booking('yesterday', at(10, 0, -1), at(10, 30, -1), 'Completed'),
        ],
      },
      { past: 'older-page' }
    )

    const { result } = renderHook(() =>
      useCabinet({ schedule: SCHEDULE })
    )

    await waitFor(() => {
      expect(result.current.day.items).toHaveLength(1)
    })

    const timeZoneId = 'Asia/Yekaterinburg'
    const dayKey = salonDayKey(at(13, 0), timeZoneId)
    const dayStart = salonDateTimeToUtc(dayKey, '00:00', timeZoneId)

    await waitFor(() => {
      expect(result.current.day.windows).toContainEqual({
        startAt: dayStart,
        endAt: at(13, 0),
        minutes: Math.round(
          (Date.parse(at(13, 0)) - Date.parse(dayStart ?? '')) / 60_000
        ),
        bookingId: 'b',
        placement: 'before',
        date: dayKey,
      })
    })
  })

  it('скрывает ведущее окно, пока продолжение «Истории» может содержать сегодняшние строки', async () => {
    serveLists(
      {
        upcoming: [booking('b', at(13, 0), at(13, 30))],
        // Самая старая загруженная строка истории ещё сегодняшняя: более ранняя
        // сегодняшняя запись может остаться на следующей странице.
        past: [booking('later-today', at(15, 0), at(15, 30), 'Cancelled')],
      },
      { past: 'older-page' }
    )

    const { result } = renderHook(() =>
      useCabinet({ schedule: SCHEDULE })
    )

    await waitFor(() => {
      expect(result.current.day.items).toHaveLength(1)
    })
    // Хвост после «b» доказывает, что расписание применилось, а ведущего окна нет.
    await waitFor(() => {
      expect(
        result.current.day.windows.some(
          (window) => window.placement === 'after'
        )
      ).toBe(true)
    })

    expect(
      result.current.day.windows.filter(
        (window) => window.placement === 'before'
      )
    ).toStrictEqual([])
  })

  it('показывает хвост дня, когда продолжение «Ближайших» уже из следующих дней', async () => {
    serveLists(
      {
        upcoming: [
          booking('b', at(13, 0), at(13, 30)),
          // Самая новая загруженная строка уже завтрашняя: следующие страницы
          // ещё более поздние и сегодняшних строк добавить не могут.
          booking('tomorrow', at(10, 0, 1), at(10, 30, 1)),
        ],
        past: [],
      },
      { upcoming: 'next-page' }
    )

    const { result } = renderHook(() =>
      useCabinet({ schedule: SCHEDULE })
    )

    await waitFor(() => {
      expect(result.current.day.items).toHaveLength(1)
    })
    await waitFor(() => {
      expect(result.current.day.windows).toContainEqual(
        expect.objectContaining({
          bookingId: 'b',
          placement: 'after',
        })
      )
    })
  })

  it('не показывает хвост дня, пока продолжение «Ближайших» может содержать сегодняшние строки', async () => {
    serveLists(
      {
        upcoming: [booking('b', at(13, 0), at(13, 30))],
        past: [],
      },
      { upcoming: 'next-page' }
    )

    const { result } = renderHook(() =>
      useCabinet({ schedule: SCHEDULE })
    )

    await waitFor(() => {
      expect(result.current.day.items).toHaveLength(1)
    })
    // Ведущее окно так же доказывает, что расписание применилось.
    await waitFor(() => {
      expect(
        result.current.day.windows.some(
          (window) => window.placement === 'before'
        )
      ).toBe(true)
    })

    expect(
      result.current.day.windows.filter(
        (window) => window.placement === 'after'
      )
    ).toStrictEqual([])
  })

  it('подтверждение уходит в «Ближайшие» и меняет строку локально', async () => {
    let confirmations = 0

    serveLists({
      upcoming: [booking('pending', at(13, 0), at(13, 30), 'Pending')],
      past: [],
    })
    server.use(
      http.post('/api/v1/bookings/pending/confirmation', () => {
        confirmations += 1
        return new HttpResponse(null, { status: 204 })
      })
    )

    const { result } = renderHook(() => useCabinet())

    await waitFor(() => {
      expect(result.current.day.items).toHaveLength(1)
    })

    await act(async () => {
      await result.current.day.confirm('pending')
    })

    expect(confirmations).toBe(1)
    expect(result.current.day.items[0].status).toBe('Confirmed')
  })

  it('завершение убирает строку из ленты и перечитывает второй список', async () => {
    let completions = 0
    const lists: Lists = {
      upcoming: [booking('row', at(10, 0), at(10, 30))],
      past: [],
    }
    const calls = serveLists(lists)
    server.use(
      http.post('/api/v1/bookings/row/completion', () => {
        completions += 1
        // Визит переехал в «Историю»: после перечитывания он не должен вернуться в ленту.
        lists.upcoming = []
        lists.past = [booking('row', at(10, 0), at(10, 30), 'Completed')]
        return new HttpResponse(null, { status: 204 })
      })
    )

    const { result } = renderHook(() => useCabinet())

    await waitFor(() => {
      expect(result.current.day.items).toHaveLength(1)
    })

    const before = calls.length

    await act(async () => {
      await result.current.day.complete('row')
    })

    await waitFor(() => {
      expect(result.current.past.items).toHaveLength(1)
    })

    expect(completions).toBe(1)
    expect(calls.slice(before)).toStrictEqual(['past'])
    expect(result.current.day.items).toStrictEqual([])
  })

  it('перенос уходит в контроллер-владелец, не перечитывая второй список', async () => {
    const calls = serveLists({
      upcoming: [booking('row', at(13, 0), at(13, 30))],
      past: [],
    })
    let posts = 0

    server.use(
      http.post('/api/v1/bookings/row/reschedule', () => {
        posts += 1

        return new HttpResponse(null, { status: 204 })
      })
    )

    const { result } = renderHook(() => useCabinet())

    await waitFor(() => {
      expect(result.current.day.items).toHaveLength(1)
    })

    const before = calls.length

    await act(async () => {
      await result.current.day.reschedule('row', {
        startAt: at(15, 0),
        endAt: at(15, 30),
      })
    })

    expect(posts).toBe(1)
    expect(result.current.day.items[0]).toMatchObject({
      id: 'row',
      startAt: at(15, 0),
      endAt: at(15, 30),
    })
    // Визит остаётся активным: второй список не перечитывается.
    expect(calls.slice(before)).toStrictEqual([])
  })

  it('завершённые, отменённые и неявки не становятся следующим клиентом', async () => {
    serveLists({
      upcoming: [],
      // Конец у всех трёх в будущем: без фильтра статуса первая же строка стала бы
      // «следующим клиентом», хотя визита не будет.
      past: [
        booking('done', at(13, 0), at(14, 0), 'Completed'),
        booking('cancelled', at(13, 30), at(14, 30), 'Cancelled'),
        booking('no-show', at(14, 0), at(15, 0), 'NoShow'),
      ],
    })

    const { result } = renderHook(() => useCabinet())

    await waitFor(() => {
      expect(result.current.day.status).toBe('ready')
    })

    expect(result.current.day.items).toStrictEqual([])
    expect(result.current.day.nextBooking).toBeNull()
  })

  it('тихое обновление не объявляет скрытую терминальную строку', async () => {
    const lists: Lists = {
      upcoming: [booking('active', at(13, 0), at(13, 30))],
      past: [],
    }

    serveLists(lists)

    const { result } = renderHook(() => useCabinet())

    await waitFor(() => {
      expect(result.current.day.items).toHaveLength(1)
    })

    // Завершённый визит появился в «Истории»: в ленте его нет, объявлять нечего.
    lists.past = [booking('done', at(10, 0), at(10, 30), 'Completed')]

    const appeared = await act(async () => result.current.day.refresh())

    expect(appeared).toStrictEqual({ added: [], removed: [], updated: [] })

    // И обратно: строка ушла из «Истории», но видимая лента дня та же.
    lists.past = []

    const disappeared = await act(async () => result.current.day.refresh())

    expect(disappeared).toStrictEqual({ added: [], removed: [], updated: [] })
  })

  it('чужую отмену живой записи тихое обновление объявляет удалённой', async () => {
    const lists: Lists = {
      upcoming: [booking('active', at(13, 0), at(13, 30), 'Confirmed')],
      past: [],
    }

    serveLists(lists)

    const { result } = renderHook(() => useCabinet())

    await waitFor(() => {
      expect(result.current.day.items).toHaveLength(1)
    })

    // Клиент отменил визит: строка ушла из «Ближайших» в «Историю».
    lists.upcoming = []
    lists.past = [booking('active', at(13, 0), at(13, 30), 'Cancelled')]

    const change = await act(async () => result.current.day.refresh())

    expect(change?.added).toStrictEqual([])
    expect(change?.removed.map((item) => item.id)).toStrictEqual(['active'])
  })

  it('активная строка, уехавшая в «Историю» по времени, уходит из дня без объявления отмены', async () => {
    const lists: Lists = {
      upcoming: [booking('active', at(11, 0), at(11, 30), 'Confirmed')],
      past: [],
    }

    serveLists(lists)

    const { result } = renderHook(() => useCabinet())

    await waitFor(() => {
      expect(result.current.day.items).toHaveLength(1)
    })

    // 10 минут после конца визита истекли: сервер увёл активную строку в past,
    // статус при этом не менялся. Кэш «Истории» обновится при её открытии.
    lists.upcoming = []
    lists.past = [booking('active', at(11, 0), at(11, 30), 'Confirmed')]

    const change = await act(async () => result.current.day.refresh())

    expect(result.current.day.items).toStrictEqual([])
    expect(result.current.day.nextBooking).toBeNull()
    expect(change?.added).toStrictEqual([])
    expect(change?.removed.map((item) => item.id)).toStrictEqual(['active'])
    // Начало визита уже в прошлом: как отмену такую строку не объявляем.
    expect(
      change === null ? null : describeBarberBookingsChange(change, Date.now())
    ).toBeNull()
  })

  it('401 любого из двух списков — гейт входа', async () => {
    server.use(
      http.get('/api/v1/barber/bookings', ({ request }) => {
        const scope = new URL(request.url).searchParams.get('scope')

        if (scope === 'past') {
          return HttpResponse.json(
            problemDetails(401, { errorCodes: ['auth.required'] }),
            { status: 401 }
          )
        }

        return HttpResponse.json({ items: [], nextCursor: null })
      })
    )

    const { result } = renderHook(() => useCabinet())

    await waitFor(() => {
      expect(result.current.day.requiresSignIn).toBe(true)
    })
  })

  it('ошибка «Истории» при готовых «Ближайших» оставляет ленту и даёт частичную ошибку', async () => {
    server.use(
      http.get('/api/v1/barber/bookings', ({ request }) => {
        const scope = new URL(request.url).searchParams.get('scope')

        if (scope === 'past') {
          return HttpResponse.json(problemDetails(500), { status: 500 })
        }

        return HttpResponse.json({
          items: [booking('row', at(13, 0), at(13, 30))],
          nextCursor: null,
        })
      })
    )

    const { result } = renderHook(() => useCabinet())

    await waitFor(() => {
      expect(result.current.day.items).toHaveLength(1)
    })

    expect(result.current.day.status).toBe('ready')
    expect(result.current.day.error).toBeNull()
    expect(result.current.day.partialError).toBe(PARTIAL_ERROR)
  })

  it('оба списка упали — ошибка дня без строк', async () => {
    server.use(
      http.get('/api/v1/barber/bookings', () =>
        HttpResponse.json(problemDetails(500), { status: 500 })
      )
    )

    const { result } = renderHook(() => useCabinet())

    await waitFor(() => {
      expect(result.current.day.status).toBe('error')
    })

    expect(result.current.day.items).toStrictEqual([])
    expect(result.current.day.error).toBeTruthy()
    expect(result.current.day.partialError).toBeNull()
  })
})
