import { describe, expect, it } from 'vitest'

import type { BarberBooking } from '@/lib/barber-bookings'
import type { DayOfWeek } from '@/lib/barber-profile-labels'
import {
  WEEK_ORDER,
  type BarberSchedule,
  type BarberScheduleDay,
  type BarberScheduleSalon,
  type BarberScheduleTimeOff,
} from '@/lib/barber-schedule'
import {
  findDayWindows,
  findUpcomingWindows,
  type UpcomingWindow,
} from '@/lib/barber-upcoming'

/**
 * Краевые окна «Ближайших»: до и после записей в пределах рабочих часов.
 *
 * Все даты и времена в фикстурах — UTC-инстанты; комментарии рядом с записями
 * подсказывают местное время салона (Екатеринбург, UTC+5). Расписание задано
 * локальными `TimeOnly`, поэтому ожидания не зависят от пояса машины с тестами.
 */

const NOW = Date.UTC(2026, 10, 8, 19, 0, 0)
const MONDAY = '2026-11-09'
const TUESDAY = '2026-11-10'

function booking(
  id: string,
  startAt: string,
  endAt: string,
  timeZoneId = 'Asia/Yekaterinburg'
): BarberBooking {
  return {
    id,
    status: 'Confirmed',
    startAt,
    endAt,
    price: 2000,
    customerNote: null,
    barberNote: null,
    cancellationReason: null,
    customer: {
      displayName: 'Анна Петрова',
      phoneNumber: null,
      avatarUrl: null,
    },
    service: { name: 'Стрижка' },
    salon: {
      name: 'Салон на Ленина',
      address: 'ул. Ленина, 1',
      city: 'Екатеринбург',
      timeZoneId,
    },
  }
}

function day(
  dayOfWeek: DayOfWeek,
  overrides: Partial<Omit<BarberScheduleDay, 'dayOfWeek'>> = {}
): BarberScheduleDay {
  return {
    dayOfWeek,
    isDayOff: false,
    startTime: '09:00:00',
    endTime: '18:00:00',
    ...overrides,
  }
}

function week(
  build: (dayOfWeek: DayOfWeek) => Partial<Omit<BarberScheduleDay, 'dayOfWeek'>> = () => ({})
): BarberScheduleDay[] {
  return WEEK_ORDER.map((dayOfWeek) => day(dayOfWeek, build(dayOfWeek)))
}

function scheduleSalon(
  overrides: Partial<BarberScheduleSalon> = {}
): BarberScheduleSalon {
  return {
    salonId: 'salon-1',
    name: 'Салон на Ленина',
    city: 'Екатеринбург',
    timeZoneId: 'Asia/Yekaterinburg',
    isPrimary: true,
    kind: 'Salon',
    workingHours: [],
    weekly: week(),
    exceptions: [],
    ...overrides,
  }
}

function schedule(
  options: {
    salon?: Partial<BarberScheduleSalon>
    salons?: BarberScheduleSalon[]
    timeOffs?: BarberScheduleTimeOff[]
  } = {}
): BarberSchedule {
  return {
    barberProfileId: 'barber-1',
    salons: options.salons ?? [scheduleSalon(options.salon)],
    timeOffs: options.timeOffs ?? [],
  }
}

function windowList(windows: readonly UpcomingWindow[]) {
  return windows.map(({ startAt, endAt, minutes, bookingId, placement, date }) => ({
    startAt,
    endAt,
    minutes,
    bookingId,
    placement,
    date,
  }))
}

const LEGACY_AB = [
  {
    startAt: '2026-11-09T07:30:00.000Z',
    endAt: '2026-11-09T09:00:00.000Z',
    minutes: 90,
    bookingId: 'b',
    placement: 'before' as const,
    date: MONDAY,
  },
]

describe('barber-upcoming: краевые окна', () => {
  it('на первой странице показывает ведущее окно и хвост после последней записи дня', () => {
    const items = [
      // 12:00–12:30 по салону.
      booking('a', '2026-11-09T07:00:00.000Z', '2026-11-09T07:30:00.000Z'),
    ]

    expect(
      findUpcomingWindows(items, NOW, { schedule: schedule() })
    ).toStrictEqual([
      {
        startAt: '2026-11-09T04:00:00.000Z',
        endAt: '2026-11-09T07:00:00.000Z',
        minutes: 180,
        bookingId: 'a',
        placement: 'before',
        date: MONDAY,
      },
      {
        startAt: '2026-11-09T07:30:00.000Z',
        endAt: '2026-11-09T13:00:00.000Z',
        minutes: 330,
        bookingId: 'a',
        placement: 'after',
        date: MONDAY,
      },
    ])
  })

  it('на следующей странице не показывает ведущее окно первой записи', () => {
    const items = [
      booking('a', '2026-11-09T07:00:00.000Z', '2026-11-09T07:30:00.000Z'),
      booking('b', '2026-11-09T09:00:00.000Z', '2026-11-09T09:30:00.000Z'),
    ]

    expect(
      findUpcomingWindows(items, NOW, { schedule: schedule(), pageIndex: 1 })
    ).toStrictEqual([
      {
        startAt: '2026-11-09T07:30:00.000Z',
        endAt: '2026-11-09T09:00:00.000Z',
        minutes: 90,
        bookingId: 'b',
        placement: 'before',
        date: MONDAY,
      },
      {
        startAt: '2026-11-09T09:30:00.000Z',
        endAt: '2026-11-09T13:00:00.000Z',
        minutes: 210,
        bookingId: 'b',
        placement: 'after',
        date: MONDAY,
      },
    ])
  })

  it('перед окном берёт самый поздний конец среди всех предыдущих записей', () => {
    const items = [
      // 10:00–12:00, 11:00–11:30 внутри первой и 13:00–13:30 по салону.
      booking('a', '2026-11-09T05:00:00.000Z', '2026-11-09T07:00:00.000Z'),
      booking('b', '2026-11-09T06:00:00.000Z', '2026-11-09T06:30:00.000Z'),
      booking('c', '2026-11-09T08:00:00.000Z', '2026-11-09T08:30:00.000Z'),
    ]

    const windows = findUpcomingWindows(items, NOW, { schedule: schedule() })

    // Окна перед b нет: предыдущая запись a ещё не закончилась. Перед c окно
    // начинается в 12:00 (конец a), а не в 11:30 (конец соседней b).
    expect(windowList(windows)).toStrictEqual([
      {
        startAt: '2026-11-09T04:00:00.000Z',
        endAt: '2026-11-09T05:00:00.000Z',
        minutes: 60,
        bookingId: 'a',
        placement: 'before',
        date: MONDAY,
      },
      {
        startAt: '2026-11-09T07:00:00.000Z',
        endAt: '2026-11-09T08:00:00.000Z',
        minutes: 60,
        bookingId: 'c',
        placement: 'before',
        date: MONDAY,
      },
      {
        startAt: '2026-11-09T08:30:00.000Z',
        endAt: '2026-11-09T13:00:00.000Z',
        minutes: 270,
        bookingId: 'c',
        placement: 'after',
        date: MONDAY,
      },
    ])
  })

  it('отпуск делит ведущее окно на несколько частей', () => {
    const items = [
      // 14:00–14:30 по салону.
      booking('a', '2026-11-09T09:00:00.000Z', '2026-11-09T09:30:00.000Z'),
    ]
    const value = schedule({
      timeOffs: [
        {
          id: 'time-off-1',
          // 10:00–11:00 по салону.
          startAt: '2026-11-09T05:00:00.000Z',
          endAt: '2026-11-09T06:00:00.000Z',
          reason: null,
        },
      ],
    })

    expect(
      findUpcomingWindows(items, NOW, { schedule: value })
    ).toStrictEqual([
      {
        startAt: '2026-11-09T04:00:00.000Z',
        endAt: '2026-11-09T05:00:00.000Z',
        minutes: 60,
        bookingId: 'a',
        placement: 'before',
        date: MONDAY,
      },
      {
        startAt: '2026-11-09T06:00:00.000Z',
        endAt: '2026-11-09T09:00:00.000Z',
        minutes: 180,
        bookingId: 'a',
        placement: 'before',
        date: MONDAY,
      },
      {
        startAt: '2026-11-09T09:30:00.000Z',
        endAt: '2026-11-09T13:00:00.000Z',
        minutes: 210,
        bookingId: 'a',
        placement: 'after',
        date: MONDAY,
      },
    ])
  })

  it('исключение-выходной подавляет и краевые, и внутренние окна', () => {
    const items = [
      booking('a', '2026-11-09T07:00:00.000Z', '2026-11-09T07:30:00.000Z'),
      booking('b', '2026-11-09T09:00:00.000Z', '2026-11-09T09:30:00.000Z'),
    ]
    const value = schedule({
      salon: {
        exceptions: [
          {
            date: MONDAY,
            isDayOff: true,
            startTime: '00:00:00',
            endTime: '00:00:00',
            reason: 'Личные дела',
          },
        ],
      },
    })

    expect(
      findUpcomingWindows(items, NOW, { schedule: value })
    ).toStrictEqual([])
  })

  it('исключение со своими часами ограничивает краевые окна', () => {
    const items = [
      // 11:00–11:30 по салону.
      booking('a', '2026-11-09T06:00:00.000Z', '2026-11-09T06:30:00.000Z'),
    ]
    const value = schedule({
      salon: {
        exceptions: [
          {
            date: MONDAY,
            isDayOff: false,
            startTime: '10:00:00',
            endTime: '12:00:00',
            reason: null,
          },
        ],
      },
    })

    expect(
      findUpcomingWindows(items, NOW, { schedule: value })
    ).toStrictEqual([
      {
        startAt: '2026-11-09T05:00:00.000Z',
        endAt: '2026-11-09T06:00:00.000Z',
        minutes: 60,
        bookingId: 'a',
        placement: 'before',
        date: MONDAY,
      },
      {
        startAt: '2026-11-09T06:30:00.000Z',
        endAt: '2026-11-09T07:00:00.000Z',
        minutes: 30,
        bookingId: 'a',
        placement: 'after',
        date: MONDAY,
      },
    ])
  })

  it('часы салона сужают краевые окна', () => {
    const items = [
      booking('a', '2026-11-09T07:00:00.000Z', '2026-11-09T07:30:00.000Z'),
    ]
    const value = schedule({
      salon: {
        weekly: week(() => ({
          startTime: '08:00:00',
          endTime: '20:00:00',
        })),
        workingHours: week(() => ({
          startTime: '09:00:00',
          endTime: '18:00:00',
        })),
      },
    })

    expect(
      findUpcomingWindows(items, NOW, { schedule: value })
    ).toStrictEqual([
      {
        startAt: '2026-11-09T04:00:00.000Z',
        endAt: '2026-11-09T07:00:00.000Z',
        minutes: 180,
        bookingId: 'a',
        placement: 'before',
        date: MONDAY,
      },
      {
        startAt: '2026-11-09T07:30:00.000Z',
        endAt: '2026-11-09T13:00:00.000Z',
        minutes: 330,
        bookingId: 'a',
        placement: 'after',
        date: MONDAY,
      },
    ])
  })

  it('выходной в часах салона подавляет окна закрытого дня', () => {
    const items = [
      booking('a', '2026-11-09T07:00:00.000Z', '2026-11-09T07:30:00.000Z'),
      booking('b', '2026-11-09T09:00:00.000Z', '2026-11-09T09:30:00.000Z'),
    ]
    const value = schedule({
      salon: {
        workingHours: week((dayOfWeek) =>
          dayOfWeek === 'Monday'
            ? { isDayOff: true, startTime: '00:00:00', endTime: '00:00:00' }
            : {}
        ),
      },
    })

    expect(
      findUpcomingWindows(items, NOW, { schedule: value })
    ).toStrictEqual([])
  })

  it('неполная неделя часов салона игнорируется', () => {
    const items = [
      booking('a', '2026-11-09T07:00:00.000Z', '2026-11-09T07:30:00.000Z'),
    ]
    const value = schedule({
      salon: {
        weekly: week(() => ({
          startTime: '08:00:00',
          endTime: '20:00:00',
        })),
        workingHours: week().slice(0, 6),
      },
    })

    expect(
      findUpcomingWindows(items, NOW, { schedule: value })
    ).toStrictEqual([
      {
        startAt: '2026-11-09T03:00:00.000Z',
        endAt: '2026-11-09T07:00:00.000Z',
        minutes: 240,
        bookingId: 'a',
        placement: 'before',
        date: MONDAY,
      },
      {
        startAt: '2026-11-09T07:30:00.000Z',
        endAt: '2026-11-09T15:00:00.000Z',
        minutes: 450,
        bookingId: 'a',
        placement: 'after',
        date: MONDAY,
      },
    ])
  })

  it('отпуск на весь день подавляет окна закрытого дня', () => {
    const items = [
      booking('a', '2026-11-09T07:00:00.000Z', '2026-11-09T07:30:00.000Z'),
      booking('b', '2026-11-09T09:00:00.000Z', '2026-11-09T09:30:00.000Z'),
    ]
    const value = schedule({
      timeOffs: [
        {
          id: 'time-off-1',
          startAt: '2026-11-08T19:00:00.000Z',
          endAt: '2026-11-09T19:00:00.000Z',
          reason: 'Отпуск',
        },
      ],
    })

    expect(
      findUpcomingWindows(items, NOW, { schedule: value })
    ).toStrictEqual([])
  })

  it('недельный выходной подавляет окна закрытого дня', () => {
    const items = [
      booking('a', '2026-11-09T07:00:00.000Z', '2026-11-09T07:30:00.000Z'),
      booking('b', '2026-11-09T09:00:00.000Z', '2026-11-09T09:30:00.000Z'),
    ]
    const value = schedule({
      salon: {
        weekly: week((dayOfWeek) =>
          dayOfWeek === 'Monday'
            ? { isDayOff: true, startTime: '00:00:00', endTime: '00:00:00' }
            : {}
        ),
      },
    })

    expect(
      findUpcomingWindows(items, NOW, { schedule: value })
    ).toStrictEqual([])
  })

  it('показывает окно ровно 20 минут и скрывает 19 минут', () => {
    const nineteenBefore = findUpcomingWindows(
      [booking('a', '2026-11-09T04:19:00.000Z', '2026-11-09T04:49:00.000Z')],
      NOW,
      { schedule: schedule() }
    )

    expect(
      nineteenBefore.filter((window) => window.placement === 'before')
    ).toStrictEqual([])

    const twentyBefore = findUpcomingWindows(
      [booking('b', '2026-11-09T04:20:00.000Z', '2026-11-09T04:50:00.000Z')],
      NOW,
      { schedule: schedule() }
    )

    expect(
      twentyBefore.find((window) => window.placement === 'before')
    ).toMatchObject({
      startAt: '2026-11-09T04:00:00.000Z',
      endAt: '2026-11-09T04:20:00.000Z',
      minutes: 20,
    })

    const twentyAfter = findUpcomingWindows(
      [booking('c', '2026-11-09T12:10:00.000Z', '2026-11-09T12:40:00.000Z')],
      NOW,
      { schedule: schedule() }
    )

    expect(
      twentyAfter.find((window) => window.placement === 'after')
    ).toMatchObject({
      startAt: '2026-11-09T12:40:00.000Z',
      endAt: '2026-11-09T13:00:00.000Z',
      minutes: 20,
    })

    const nineteenAfter = findUpcomingWindows(
      [booking('d', '2026-11-09T12:11:00.000Z', '2026-11-09T12:41:00.000Z')],
      NOW,
      { schedule: schedule() }
    )

    expect(
      nineteenAfter.filter((window) => window.placement === 'after')
    ).toStrictEqual([])
  })

  it('скрывает окно, у которого конец не позже now, и оставляет более поздние', () => {
    const items = [
      // 10:00–10:30 по салону: ведущее 09:00–10:00, хвост 10:30–18:00.
      booking('a', '2026-11-09T05:00:00.000Z', '2026-11-09T05:30:00.000Z'),
    ]
    const value = schedule()

    expect(
      findUpcomingWindows(items, Date.parse('2026-11-09T05:00:00.000Z'), {
        schedule: value,
      })
    ).toStrictEqual([
      {
        startAt: '2026-11-09T05:30:00.000Z',
        endAt: '2026-11-09T13:00:00.000Z',
        minutes: 450,
        bookingId: 'a',
        placement: 'after',
        date: MONDAY,
      },
    ])
    expect(
      findUpcomingWindows(items, Date.parse('2026-11-09T13:00:00.000Z'), {
        schedule: value,
      })
    ).toStrictEqual([])
    expect(
      findUpcomingWindows(
        items,
        Date.parse('2026-11-09T05:00:00.000Z') - 1,
        { schedule: value }
      )
    ).toHaveLength(2)
  })

  it('сопоставляет салон однозначно, а на дубликат или несовпадение оставляет прежнее окно', () => {
    const items = [
      booking('a', '2026-11-09T07:00:00.000Z', '2026-11-09T07:30:00.000Z'),
      booking('b', '2026-11-09T09:00:00.000Z', '2026-11-09T09:30:00.000Z'),
    ]
    const unique = findUpcomingWindows(items, NOW, {
      schedule: schedule({
        salons: [
          scheduleSalon(),
          scheduleSalon({
            salonId: 'salon-other',
            city: 'Москва',
            timeZoneId: 'Europe/Moscow',
          }),
        ],
      }),
    })

    expect(windowList(unique)).toStrictEqual([
      {
        startAt: '2026-11-09T04:00:00.000Z',
        endAt: '2026-11-09T07:00:00.000Z',
        minutes: 180,
        bookingId: 'a',
        placement: 'before',
        date: MONDAY,
      },
      {
        startAt: '2026-11-09T07:30:00.000Z',
        endAt: '2026-11-09T09:00:00.000Z',
        minutes: 90,
        bookingId: 'b',
        placement: 'before',
        date: MONDAY,
      },
      {
        startAt: '2026-11-09T09:30:00.000Z',
        endAt: '2026-11-09T13:00:00.000Z',
        minutes: 210,
        bookingId: 'b',
        placement: 'after',
        date: MONDAY,
      },
    ])

    const ambiguous = schedule({
      salons: [
        scheduleSalon({ salonId: 'salon-1' }),
        scheduleSalon({ salonId: 'salon-2', isPrimary: false }),
      ],
    })

    expect(
      windowList(
        findUpcomingWindows(items, NOW, { schedule: ambiguous })
      )
    ).toStrictEqual(LEGACY_AB)
    expect(
      windowList(
        findUpcomingWindows(items, NOW, {
          schedule: schedule({ salon: { city: 'Москва' } }),
        })
      )
    ).toStrictEqual(LEGACY_AB)
  })

  it('без расписания, при ошибке или вне диапазона дат оставляет прежнее окно', () => {
    const items = [
      booking('a', '2026-11-09T07:00:00.000Z', '2026-11-09T07:30:00.000Z'),
      booking('b', '2026-11-09T09:00:00.000Z', '2026-11-09T09:30:00.000Z'),
    ]

    expect(windowList(findUpcomingWindows(items, NOW))).toStrictEqual(
      LEGACY_AB
    )
    expect(
      windowList(
        findUpcomingWindows(items, NOW, { schedule: null })
      )
    ).toStrictEqual(LEGACY_AB)
    expect(
      windowList(
        findUpcomingWindows(items, NOW, {
          schedule: schedule(),
          scheduleRange: { from: TUESDAY, to: '2026-11-20' },
        })
      )
    ).toStrictEqual(LEGACY_AB)
  })

  it('в пределах загруженного диапазона дат применяет расписание', () => {
    const items = [
      booking('a', '2026-11-09T07:00:00.000Z', '2026-11-09T07:30:00.000Z'),
      booking('b', '2026-11-09T09:00:00.000Z', '2026-11-09T09:30:00.000Z'),
    ]

    const windows = findUpcomingWindows(items, NOW, {
      schedule: schedule(),
      scheduleRange: { from: MONDAY, to: MONDAY },
    })

    expect(
      windows.map((window) => [window.bookingId, window.placement])
    ).toStrictEqual([
      ['a', 'before'],
      ['b', 'before'],
      ['b', 'after'],
    ])
  })

  it('повторный день после другого пояса считает хвост по последней записи дня', () => {
    const items = [
      // 10:00–10:30 в Екатеринбурге.
      booking('b1', '2026-11-09T05:00:00.000Z', '2026-11-09T05:30:00.000Z'),
      // 09:00–09:30 UTC.
      booking(
        'u1',
        '2026-11-09T09:00:00.000Z',
        '2026-11-09T09:30:00.000Z',
        'UTC'
      ),
      // 15:00–15:30 в Екатеринбурге — тот же день салона после UTC.
      booking('b2', '2026-11-09T10:00:00.000Z', '2026-11-09T10:30:00.000Z'),
    ]
    const value = schedule({
      salons: [
        scheduleSalon(),
        scheduleSalon({ salonId: 'salon-utc', timeZoneId: 'UTC' }),
      ],
    })

    expect(
      windowList(findUpcomingWindows(items, NOW, { schedule: value }))
    ).toStrictEqual([
      {
        startAt: '2026-11-09T04:00:00.000Z',
        endAt: '2026-11-09T05:00:00.000Z',
        minutes: 60,
        bookingId: 'b1',
        placement: 'before',
        date: MONDAY,
      },
      {
        startAt: '2026-11-09T09:30:00.000Z',
        endAt: '2026-11-09T10:00:00.000Z',
        minutes: 30,
        bookingId: 'b2',
        placement: 'before',
        date: MONDAY,
      },
      {
        startAt: '2026-11-09T10:30:00.000Z',
        endAt: '2026-11-09T13:00:00.000Z',
        minutes: 150,
        bookingId: 'b2',
        placement: 'after',
        date: MONDAY,
      },
    ])
  })

  it('подавляет хвост дня, если более поздняя загруженная запись начинается до конца рабочего дня', () => {
    const items = [
      // 12:00–12:30 в Екатеринбурге.
      booking('a', '2026-11-09T07:00:00.000Z', '2026-11-09T07:30:00.000Z'),
      // 12:00–12:30 UTC: позже a, но раньше конца её рабочего дня (18:00 по салону).
      booking(
        'u',
        '2026-11-09T12:00:00.000Z',
        '2026-11-09T12:30:00.000Z',
        'UTC'
      ),
    ]
    const value = schedule({
      salons: [
        scheduleSalon(),
        scheduleSalon({ salonId: 'salon-utc', timeZoneId: 'UTC' }),
      ],
    })

    expect(
      windowList(findUpcomingWindows(items, NOW, { schedule: value }))
    ).toStrictEqual([
      {
        startAt: '2026-11-09T04:00:00.000Z',
        endAt: '2026-11-09T07:00:00.000Z',
        minutes: 180,
        bookingId: 'a',
        placement: 'before',
        date: MONDAY,
      },
      {
        startAt: '2026-11-09T09:00:00.000Z',
        endAt: '2026-11-09T12:00:00.000Z',
        minutes: 180,
        bookingId: 'u',
        placement: 'before',
        date: MONDAY,
      },
      {
        startAt: '2026-11-09T12:30:00.000Z',
        endAt: '2026-11-09T18:00:00.000Z',
        minutes: 330,
        bookingId: 'u',
        placement: 'after',
        date: MONDAY,
      },
    ])
  })

  it('подавляет хвост, который пересекает другая загруженная запись', () => {
    const items = [
      // 10:00–14:00 и 11:00–11:30 по салону: вложенная запись удлиняет занятое время.
      booking('a', '2026-11-09T05:00:00.000Z', '2026-11-09T09:00:00.000Z'),
      booking('b', '2026-11-09T06:00:00.000Z', '2026-11-09T06:30:00.000Z'),
    ]

    expect(
      windowList(
        findUpcomingWindows(items, NOW, { schedule: schedule() })
      )
    ).toStrictEqual([
      {
        startAt: '2026-11-09T04:00:00.000Z',
        endAt: '2026-11-09T05:00:00.000Z',
        minutes: 60,
        bookingId: 'a',
        placement: 'before',
        date: MONDAY,
      },
    ])
  })

  it('не показывает хвост последней записи страницы, когда есть следующая страница', () => {
    const items = [
      // 12:00–12:30 по салону 9 ноября и 10 ноября.
      booking('a', '2026-11-09T07:00:00.000Z', '2026-11-09T07:30:00.000Z'),
      booking(
        'b',
        '2026-11-10T07:00:00.000Z',
        '2026-11-10T07:30:00.000Z'
      ),
    ]

    expect(
      windowList(
        findUpcomingWindows(items, NOW, {
          schedule: schedule(),
          hasNext: true,
        })
      )
    ).toStrictEqual([
      {
        startAt: '2026-11-09T04:00:00.000Z',
        endAt: '2026-11-09T07:00:00.000Z',
        minutes: 180,
        bookingId: 'a',
        placement: 'before',
        date: MONDAY,
      },
      {
        startAt: '2026-11-09T07:30:00.000Z',
        endAt: '2026-11-09T13:00:00.000Z',
        minutes: 330,
        bookingId: 'a',
        placement: 'after',
        date: MONDAY,
      },
      {
        startAt: '2026-11-10T04:00:00.000Z',
        endAt: '2026-11-10T07:00:00.000Z',
        minutes: 180,
        bookingId: 'b',
        placement: 'before',
        date: TUESDAY,
      },
    ])
  })

  it('не дублирует внутреннее окно расписания прежним окном', () => {
    const items = [
      // 09:00–09:30 и 10:00–10:30 по салону.
      booking('a', '2026-11-09T04:00:00.000Z', '2026-11-09T04:30:00.000Z'),
      booking('b', '2026-11-09T05:00:00.000Z', '2026-11-09T05:30:00.000Z'),
    ]

    expect(
      windowList(
        findUpcomingWindows(items, NOW, { schedule: schedule() })
      )
    ).toStrictEqual([
      {
        startAt: '2026-11-09T04:30:00.000Z',
        endAt: '2026-11-09T05:00:00.000Z',
        minutes: 30,
        bookingId: 'b',
        placement: 'before',
        date: MONDAY,
      },
      {
        startAt: '2026-11-09T05:30:00.000Z',
        endAt: '2026-11-09T13:00:00.000Z',
        minutes: 450,
        bookingId: 'b',
        placement: 'after',
        date: MONDAY,
      },
    ])
  })

  it('вычисляет день недели по дате салона, а не по дате UTC', () => {
    const items = [
      // 00:30–01:00 10 ноября в Екатеринбурге, хотя в UTC ещё 9 ноября (понедельник).
      booking('a', '2026-11-09T19:30:00.000Z', '2026-11-09T20:00:00.000Z'),
    ]
    const value = schedule({
      salon: {
        weekly: week((dayOfWeek) =>
          dayOfWeek === 'Monday'
            ? { isDayOff: true, startTime: '00:00:00', endTime: '00:00:00' }
            : {}
        ),
      },
    })

    expect(
      findUpcomingWindows(items, NOW, { schedule: value })
    ).toStrictEqual([
      {
        startAt: '2026-11-10T04:00:00.000Z',
        endAt: '2026-11-10T13:00:00.000Z',
        minutes: 540,
        bookingId: 'a',
        placement: 'after',
        date: TUESDAY,
      },
    ])
  })

  it('не мутирует входные записи и расписание', () => {
    const items = [
      booking('b', '2026-11-09T09:00:00.000Z', '2026-11-09T09:30:00.000Z'),
      booking('a', '2026-11-09T07:00:00.000Z', '2026-11-09T07:30:00.000Z'),
    ]
    const value = schedule({
      timeOffs: [
        {
          id: 'time-off-1',
          startAt: '2026-11-09T06:00:00.000Z',
          endAt: '2026-11-09T08:00:00.000Z',
          reason: null,
        },
      ],
    })
    const beforeItems = items.map((item) => item.id)
    const beforeSchedule = JSON.parse(JSON.stringify(value)) as BarberSchedule

    findUpcomingWindows(items, NOW, { schedule: value })

    expect(items.map((item) => item.id)).toStrictEqual(beforeItems)
    expect(value).toStrictEqual(beforeSchedule)
  })

  it('пустой список даёт пустые окна', () => {
    expect(
      findUpcomingWindows([], NOW, { schedule: schedule() })
    ).toStrictEqual([])
  })
})

describe('barber-upcoming: окна дневной ленты', () => {
  it('показывает окна до первой, между видимыми и после последней, вырезая скрытые визиты', () => {
    const items = [
      // 12:00–12:30 по салону.
      booking('a', '2026-11-09T07:00:00.000Z', '2026-11-09T07:30:00.000Z'),
      // 14:00–14:30 по салону.
      booking('b', '2026-11-09T09:00:00.000Z', '2026-11-09T09:30:00.000Z'),
      // 16:00–16:30 по салону; отменённая запись в ленту не попадает, но время занимает.
      {
        ...booking('hidden', '2026-11-09T11:00:00.000Z', '2026-11-09T11:30:00.000Z'),
        status: 'Cancelled' as const,
      },
    ]
    // 09:00 по салону: все четыре окна дня ещё впереди.
    const now = Date.parse('2026-11-09T04:00:00.000Z')

    expect(
      windowList(
        findDayWindows(items, new Set(['a', 'b']), now, {
          schedule: schedule(),
        })
      )
    ).toStrictEqual([
      {
        startAt: '2026-11-09T04:00:00.000Z',
        endAt: '2026-11-09T07:00:00.000Z',
        minutes: 180,
        bookingId: 'a',
        placement: 'before',
        date: MONDAY,
      },
      {
        startAt: '2026-11-09T07:30:00.000Z',
        endAt: '2026-11-09T09:00:00.000Z',
        minutes: 90,
        bookingId: 'b',
        placement: 'before',
        date: MONDAY,
      },
      {
        startAt: '2026-11-09T09:30:00.000Z',
        endAt: '2026-11-09T11:00:00.000Z',
        minutes: 90,
        bookingId: 'b',
        placement: 'after',
        date: MONDAY,
      },
      {
        startAt: '2026-11-09T11:30:00.000Z',
        endAt: '2026-11-09T13:00:00.000Z',
        minutes: 90,
        bookingId: 'b',
        placement: 'after',
        date: MONDAY,
      },
    ])
  })

  it('без расписания оставляет будущие окна между видимыми записями и скрывает прошедшие', () => {
    const items = [
      // 10:00–10:30 по салону.
      booking('a', '2026-11-09T05:00:00.000Z', '2026-11-09T05:30:00.000Z'),
      // 12:00–12:30 по салону; скрытая запись.
      {
        ...booking('hidden', '2026-11-09T07:00:00.000Z', '2026-11-09T07:30:00.000Z'),
        status: 'Completed' as const,
      },
      // 14:00–14:30 по салону.
      booking('c', '2026-11-09T09:00:00.000Z', '2026-11-09T09:30:00.000Z'),
    ]
    // 12:00 по салону: окно 12:30–14:00 ещё впереди.
    const futureNow = Date.parse('2026-11-09T07:00:00.000Z')

    expect(
      windowList(findDayWindows(items, new Set(['a', 'c']), futureNow))
    ).toStrictEqual([
      {
        startAt: '2026-11-09T07:30:00.000Z',
        endAt: '2026-11-09T09:00:00.000Z',
        minutes: 90,
        bookingId: 'c',
        placement: 'before',
        date: MONDAY,
      },
    ])

    // 15:00 по салону: то же окно уже закончилось и не показывается.
    expect(
      findDayWindows(
        items,
        new Set(['a', 'c']),
        Date.parse('2026-11-09T10:00:00.000Z')
      )
    ).toStrictEqual([])
  })

  it('выходной по расписанию скрывает окна дневной ленты', () => {
    const items = [
      booking('a', '2026-11-09T07:00:00.000Z', '2026-11-09T07:30:00.000Z'),
      booking('b', '2026-11-09T09:00:00.000Z', '2026-11-09T09:30:00.000Z'),
    ]
    const value = schedule({
      salon: {
        exceptions: [
          {
            date: MONDAY,
            isDayOff: true,
            startTime: '00:00:00',
            endTime: '00:00:00',
            reason: 'Личные дела',
          },
        ],
      },
    })

    expect(
      findDayWindows(items, new Set(['a', 'b']), NOW, { schedule: value })
    ).toStrictEqual([])
  })

  it('на неполной странице не угадывает хвост последней видимой записи', () => {
    const items = [
      booking('a', '2026-11-09T07:00:00.000Z', '2026-11-09T07:30:00.000Z'),
      booking('b', '2026-11-09T09:00:00.000Z', '2026-11-09T09:30:00.000Z'),
    ]

    const windows = findDayWindows(items, new Set(['a', 'b']), NOW, {
      schedule: schedule(),
      hasNext: true,
    })

    expect(
      windows.map((window) => [window.bookingId, window.placement])
    ).toStrictEqual([
      ['a', 'before'],
      ['b', 'before'],
    ])
  })

  it('подавляет ведущее окно первой строки, пока у «Истории» есть следующая страница', () => {
    const items = [
      booking('a', '2026-11-09T07:00:00.000Z', '2026-11-09T07:30:00.000Z'),
      booking('b', '2026-11-09T09:00:00.000Z', '2026-11-09T09:30:00.000Z'),
    ]

    const windows = findDayWindows(items, new Set(['a', 'b']), NOW, {
      schedule: schedule(),
      hasPrevious: true,
    })

    expect(windowList(windows)).toStrictEqual([
      {
        startAt: '2026-11-09T07:30:00.000Z',
        endAt: '2026-11-09T09:00:00.000Z',
        minutes: 90,
        bookingId: 'b',
        placement: 'before',
        date: MONDAY,
      },
      {
        startAt: '2026-11-09T09:30:00.000Z',
        endAt: '2026-11-09T13:00:00.000Z',
        minutes: 210,
        bookingId: 'b',
        placement: 'after',
        date: MONDAY,
      },
    ])
  })

  it('всё равно показывает хвост после двадцатой строки, когда следующей страницы нет', () => {
    const ids = Array.from({ length: 20 }, (_, index) => `row-${index}`)
    const items = ids.map((id, index) => {
      const start = Date.UTC(2026, 10, 9, 4, index * 15)
      const end = start + 10 * 60_000

      return booking(
        id,
        new Date(start).toISOString(),
        new Date(end).toISOString()
      )
    })

    const windows = findDayWindows(items, new Set(ids), NOW, {
      schedule: schedule(),
      hasNext: false,
    })

    expect(
      windows.map((window) => [window.bookingId, window.placement])
    ).toStrictEqual([['row-19', 'after']])
  })

  it('считает один хвост по последней видимой записи разных поясов и дней', () => {
    const items = [
      // 10:00–10:30 9 ноября в Екатеринбурге.
      booking('a', '2026-11-09T05:00:00.000Z', '2026-11-09T05:30:00.000Z'),
      // 09:00–09:30 10 ноября в Москве: позже по абсолютному времени.
      booking(
        'b',
        '2026-11-10T06:00:00.000Z',
        '2026-11-10T06:30:00.000Z',
        'Europe/Moscow'
      ),
    ]
    const value = schedule({
      salons: [
        scheduleSalon(),
        scheduleSalon({
          salonId: 'salon-moscow',
          timeZoneId: 'Europe/Moscow',
          isPrimary: false,
        }),
      ],
    })

    const windows = findDayWindows(items, new Set(['a', 'b']), NOW, {
      schedule: value,
    })

    expect(windowList(windows)).toStrictEqual([
      {
        startAt: '2026-11-09T04:00:00.000Z',
        endAt: '2026-11-09T05:00:00.000Z',
        minutes: 60,
        bookingId: 'a',
        placement: 'before',
        date: MONDAY,
      },
      {
        startAt: '2026-11-10T06:30:00.000Z',
        endAt: '2026-11-10T15:00:00.000Z',
        minutes: 510,
        bookingId: 'b',
        placement: 'after',
        date: TUESDAY,
      },
    ])
    expect(windows.filter((window) => window.placement === 'after')).toHaveLength(
      1
    )
  })
})
